using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using panialera.Auth;
using panialera.Data;
using panialera.Models;

namespace panialera.Services;

// AI analysis of the Insights numbers. The app computes the numbers (InsightsService) and the
// AI only interprets them; every run is stored with what was sent, what came back and what it
// cost, including the ones that failed.
//
// It does not know any provider: it gets the configured accounts (AiSettings), opens each one
// through AiProviders (or the factory a test gives), always as an IAiClient, and asks each one
// which models it can use. The Admin picks the model on screen.
//
// Before calling the provider it checks, in this order: that the chosen model is usable, that
// no other analysis is running, the monthly cap (AiMonthlyLimitUsd) and that the period has
// enough sales.
// Those cases are not errors: the run is not stored and the message only goes to the log.
// Anything that fails once the call started is stored as Failed (or Cancelled) and reported
// through ErrorHub: file log, audit log (Errors) and toast.
public class AiAnalysisService
{
    public const int MinSales = 10;
    public const int MaxTokens = 16000;
    private const int MaxErrorDetail = 8000;
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);

    // A list that could not be read entirely is asked again after this long (a complete one is
    // kept until "Actualizar").
    private static readonly TimeSpan RetryModelsAfter = TimeSpan.FromMinutes(2);

    private readonly IDbContextFactory<PanialContext> factory;
    private readonly InsightsService insights;
    private readonly AuditService audit;
    private readonly AppAuthenticationStateProvider auth;
    private readonly Func<AiAccount, IAiClient> clientFactory;
    private readonly Dictionary<string, IAiClient> clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<DateTime> clock;
    private readonly SemaphoreSlim gate = new(1, 1);
    private CancellationTokenSource? running;
    private (AiModelList List, DateTime At)? models;

    public AiAnalysisService(IDbContextFactory<PanialContext> factory, InsightsService insights, AuditService audit,
        AppAuthenticationStateProvider auth, AiSettings settings, Func<AiAccount, IAiClient>? clientFactory = null,
        Func<DateTime>? clock = null)
    {
        this.factory = factory;
        this.insights = insights;
        this.audit = audit;
        this.auth = auth;
        Settings = settings;
        this.clientFactory = clientFactory ?? (account => AiProviders.Create(account, settings.Timeout));
        this.clock = clock ?? (() => DateTime.Now);
    }

    public AiSettings Settings { get; }

    public bool IsConfigured => Settings.IsConfigured;
    public bool IsRunning { get; private set; }
    public event Action? Changed;

    // The connection of an account, created once.
    private IAiClient ClientOf(AiAccount account)
    {
        lock (clients)
        {
            if (!clients.TryGetValue(account.Provider, out var client))
                clients[account.Provider] = client = clientFactory(account);
            return client;
        }
    }

    // The models every account can use, as each provider lists them (newest first), with their
    // prices. Kept until refresh; a list with problems is asked again after a while. A provider
    // that cannot be read is reported (ErrorHub) and named in Problems; the others still count.
    public async Task<AiModelList> ModelsAsync(bool refresh = false)
    {
        var now = clock();
        if (!refresh && models is { } cached && (cached.List.Problems.Count == 0 || now - cached.At < RetryModelsAfter))
            return cached.List;

        var list = new List<AiProfile>();
        var problems = new List<string>();
        foreach (var account in Settings.Usable)
        {
            try
            {
                using var cts = new CancellationTokenSource(CheckTimeout);
                var listed = await ClientOf(account).ListModelsAsync(cts.Token);
                list.AddRange(listed.Select(m => Settings.Profile(account, m)));
                Logger.Info($"AI models listed by {account.Provider}: {string.Join(", ", listed.Select(m => m.Id))}");
            }
            catch (Exception ex)
            {
                var error = ex as AiException ?? new AiException(AiErrorCode.Unknown, "Error inesperado al pedir la lista de modelos.", ex);
                ErrorHub.Report(error, $"No se pudo leer la lista de modelos de {account.Provider} ({error.Code})");
                problems.Add($"{account.Provider}: {error.Message}");
            }
        }

        var result = new AiModelList(list, problems);
        models = (result, now);
        return result;
    }

    // The model proposed on screen: the one of the last analysis, the one in AiDefaultModel or
    // the newest listed. Null when nothing can be proposed.
    public async Task<string?> DefaultModelKeyAsync(AiModelList list)
    {
        await using var db = factory.CreateDbContext();
        var last = await db.AiAnalyses.AsNoTracking()
            .OrderByDescending(a => a.StartedAt).ThenByDescending(a => a.Id)
            .Select(a => new { a.Provider, a.Model })
            .FirstOrDefaultAsync();
        var lastKey = last == null ? null : AiProfile.KeyOf(last.Provider, last.Model);

        return list.Models.FirstOrDefault(m => string.Equals(m.Key, lastKey, StringComparison.OrdinalIgnoreCase))?.Key
               ?? list.Models.FirstOrDefault(m => string.Equals(m.Model, Settings.DefaultModel, StringComparison.OrdinalIgnoreCase))?.Key
               ?? list.Models.FirstOrDefault()?.Key
               // The list could not be read: the last model, or the default one with the first account.
               ?? (last != null && Settings.AccountOf(last.Provider) != null ? lastKey : null)
               ?? (Settings.DefaultModel != null && Settings.Usable.Count > 0
                   ? AiProfile.KeyOf(Settings.Usable[0].Provider, Settings.DefaultModel)
                   : null);
    }

    // The chosen model (or the proposed one) and its connection. A model that is not in the list
    // (the list could not be read) is used as it is, with the configured effort.
    private async Task<(AiProfile Profile, IAiClient Client)> OpenAsync(string? modelKey)
    {
        if (!IsConfigured)
            throw NotRun(AiErrorCode.NotConfigured,
                "El análisis con IA no está configurado: falta la clave (ApiKey) de un proveedor en AiProviders, en appsettings.json.");

        var list = await ModelsAsync();
        var key = string.IsNullOrWhiteSpace(modelKey) ? await DefaultModelKeyAsync(list) : modelKey.Trim();
        var profile = list.Models.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));
        if (profile == null && AiProfile.SplitKey(key) is { } split && Settings.AccountOf(split.Provider) is { } account)
            profile = Settings.Profile(account, new AiModelInfo(split.Model, split.Model, null, SupportsEffort: true));
        if (profile == null)
            throw NotRun(AiErrorCode.NotConfigured, key == null
                ? "No hay ningún modelo para elegir: no se pudo leer la lista de modelos del proveedor. Probá con \"Actualizar\"."
                : $"El modelo \"{key}\" no es de un proveedor configurado con su clave en appsettings.json.");

        return (profile, ClientOf(profile.Account));
    }

    // Estimated spend of the calendar month, failed runs included.
    public async Task<decimal> MonthSpendAsync()
    {
        var now = clock();
        var monthStart = new DateTime(now.Year, now.Month, 1);
        await using var db = factory.CreateDbContext();
        var costs = await db.AiAnalyses.AsNoTracking()
            .Where(a => a.StartedAt >= monthStart)
            .Select(a => a.CostUsd)
            .ToListAsync();
        return costs.Sum(); // decimals are stored as text: summed in memory
    }

    // Exactly what would be sent for the period, without calling the AI.
    public async Task<string> PreviewAsync(DateTime? from, DateTime? to)
    {
        var now = clock();
        var report = await insights.BuildAsync(from, to, now: now);
        var previous = await LastSucceededAsync();
        return AiPayload.Pretty(AiPayload.Serialize(report, previous, now, await FollowUpAsync(previous?.Id)));
    }

    // Runs the analysis with the chosen model ("provider|model", see AiProfile.Key) or the
    // proposed one.
    public async Task<AiAnalysis> RunAsync(DateTime? from, DateTime? to, string? modelKey = null)
    {
        var (profile, client) = await OpenOrLogAsync(modelKey);
        if (!await gate.WaitAsync(0))
            throw NotRun(AiErrorCode.Busy, "Ya hay un análisis con IA en curso. Esperá a que termine.");

        using var cts = new CancellationTokenSource();
        running = cts;
        IsRunning = true;
        Notify();

        AiAnalysis? analysis = null;
        try
        {
            var now = clock();
            if (Settings.MonthlyLimitUsd > 0)
            {
                var spent = await MonthSpendAsync();
                if (spent >= Settings.MonthlyLimitUsd)
                    throw NotRun(AiErrorCode.MonthlyLimit,
                        $"Este mes ya se gastaron US$ {Usd(spent)} en análisis con IA y el tope es US$ {Usd(Settings.MonthlyLimitUsd)} " +
                        "(AiMonthlyLimitUsd en appsettings.json).");
            }

            var report = await insights.BuildAsync(from, to, now: now);
            if (report.Summary.Sales < MinSales)
                throw NotRun(AiErrorCode.NotEnoughData,
                    $"En el período hay {report.Summary.Sales} ventas. Hacen falta al menos {MinSales} para que el análisis sirva.");

            var previous = await LastSucceededAsync();
            var input = AiPayload.Serialize(report, previous, now, await FollowUpAsync(previous?.Id));
            analysis = new AiAnalysis
            {
                StartedAt = now,
                UserId = auth.CurrentUserId,
                UserName = auth.CurrentUserName,
                PeriodFrom = report.From,
                PeriodTo = report.To,
                Status = AiAnalysisStatus.Running,
                Provider = profile.Provider,
                Model = profile.Model,
                PromptVersion = AiPrompt.Version,
                InputJson = input
            };
            await using (var db = factory.CreateDbContext())
            {
                db.AiAnalyses.Add(analysis);
                await db.SaveChangesAsync();
            }
            Logger.Info($"AI analysis #{analysis.Id} started: {Period(analysis)}, {report.Summary.Sales} sales, " +
                        $"{input.Length} chars sent, model {profile}");

            var watch = Stopwatch.StartNew();
            AiResponse response;
            try
            {
                response = await client.CompleteAsync(
                    new AiRequest(profile.Model, profile.Effort, AiPrompt.System, AiPrompt.User(input), AiPrompt.Schema, MaxTokens),
                    cts.Token);
            }
            finally
            {
                analysis.DurationMs = watch.ElapsedMilliseconds;
            }

            analysis.AnsweredBy = response.Model;
            analysis.ResponseId = response.ResponseId;
            analysis.StopReason = response.StopReason;
            analysis.InputTokens = response.InputTokens;
            analysis.OutputTokens = response.OutputTokens;
            analysis.CostUsd = profile.Estimate(response.InputTokens, response.OutputTokens);
            analysis.OutputJson = response.Text;

            if (response.Stop == AiStop.Refused)
                throw new AiException(AiErrorCode.Refused,
                    "La IA no quiso analizar estos datos" +
                    (string.IsNullOrWhiteSpace(response.RefusalCategory) ? "." : $" (motivo: {response.RefusalCategory}).") +
                    " Probá con otro período.");
            if (response.Stop == AiStop.Truncated)
                throw new AiException(AiErrorCode.Truncated,
                    "La respuesta de la IA quedó cortada. Probá con un período más corto.");

            var result = AiResult.Parse(response.Text);
            analysis.Summary = result.Summary;
            analysis.Findings = result.Findings;
            analysis.Status = AiAnalysisStatus.Succeeded;
            analysis.FinishedAt = clock();
            await SaveAsync(analysis);
            // The phone shows the analyses: it gets them with panialera.db, without waiting.
            await DatabaseFile.FlushAsync(factory, $"AI analysis #{analysis.Id}");

            var recommendations = result.Findings.Count(f => f.Kind == AiFindingKind.Recommendation);
            Logger.Info($"AI analysis #{analysis.Id} finished in {analysis.DurationMs} ms: {recommendations} recommendations, " +
                        $"{analysis.InputTokens} input + {analysis.OutputTokens} output tokens, US$ {Usd(analysis.CostUsd)}, " +
                        $"answered by {analysis.AnsweredBy}, response {analysis.ResponseId}");
            await audit.LogAsync(AuditCategory.Insights, "Análisis con IA",
                $"Análisis con IA del {Period(analysis)}: {recommendations} recomendaciones (US$ {Usd(analysis.CostUsd)})",
                $"Modelo: {profile.Name} ({profile.Provider}, {analysis.AnsweredBy ?? analysis.Model})\nTokens: {analysis.InputTokens} de entrada, " +
                $"{analysis.OutputTokens} de salida\nDuración: {analysis.DurationMs / 1000.0:0.#} s",
                AuditEntity.AiAnalysis, analysis.Id);
            return analysis;
        }
        catch (AiException ex) when (ex.IsExpected && analysis == null)
        {
            Logger.Info($"AI analysis not run ({ex.Code}): {ex.Message}");
            throw;
        }
        catch (Exception ex)
        {
            var error = ex as AiException ?? new AiException(AiErrorCode.Unknown, "Error inesperado en el análisis con IA.", ex);
            if (analysis != null)
            {
                analysis.Status = error.Code == AiErrorCode.Cancelled ? AiAnalysisStatus.Cancelled : AiAnalysisStatus.Failed;
                analysis.ErrorCode = error.Code.ToString();
                analysis.ErrorMessage = error.Message;
                analysis.ErrorDetail = Truncate((error.InnerException ?? error).ToString(), MaxErrorDetail);
                analysis.FinishedAt = clock();
                analysis.Findings.Clear();
                await TrySaveAsync(analysis);
            }

            if (error.Code == AiErrorCode.Cancelled)
            {
                Logger.Info($"AI analysis #{analysis?.Id} cancelled by the user");
                await audit.LogAsync(AuditCategory.Insights, "Análisis cancelado",
                    $"Se canceló el análisis con IA del {Period(analysis)}", entityType: AuditEntity.AiAnalysis, entityId: analysis?.Id);
            }
            else
            {
                ErrorHub.Report(error, $"No se pudo completar el análisis con IA (#{analysis?.Id}, {error.Code})");
            }
            throw error;
        }
        finally
        {
            running = null;
            IsRunning = false;
            gate.Release();
            Notify();
        }
    }

    public void Cancel() => running?.Cancel();

    // Checks the key and the chosen model (or the proposed one), without spending tokens when
    // the provider allows it.
    public async Task CheckConnectionAsync(string? modelKey = null)
    {
        var (profile, client) = await OpenOrLogAsync(modelKey);
        using var cts = new CancellationTokenSource(CheckTimeout);
        try
        {
            await client.CheckAsync(profile.Model, cts.Token);
            Logger.Info($"AI connection checked: {profile}");
        }
        catch (Exception ex)
        {
            var error = ex as AiException ?? new AiException(AiErrorCode.Unknown, "Error inesperado al probar la conexión con la IA.", ex);
            ErrorHub.Report(error, $"Falló la prueba de conexión con la IA ({error.Code})");
            throw error;
        }
    }

    public async Task<List<AiAnalysisListItem>> HistoryAsync(int max = 50)
    {
        await using var db = factory.CreateDbContext();
        var rows = await db.AiAnalyses.AsNoTracking()
            .OrderByDescending(a => a.StartedAt).ThenByDescending(a => a.Id)
            .Take(max)
            .Select(a => new
            {
                a.Id, a.StartedAt, a.PeriodFrom, a.PeriodTo, a.Status, a.Model, a.AnsweredBy, a.CostUsd, a.UserName,
                a.ErrorMessage,
                Recommendations = a.Findings.Count(f => f.Kind == AiFindingKind.Recommendation)
            })
            .ToListAsync();
        return rows.Select(a => new AiAnalysisListItem(a.Id, a.StartedAt, a.PeriodFrom, a.PeriodTo, a.Status,
            a.AnsweredBy ?? a.Model, a.CostUsd, a.UserName, a.ErrorMessage, a.Recommendations)).ToList();
    }

    public async Task<AiAnalysis?> GetAsync(int id)
    {
        await using var db = factory.CreateDbContext();
        var analysis = await db.AiAnalyses.AsNoTracking()
            .Include(a => a.Findings).ThenInclude(f => f.Notes)
            .FirstOrDefaultAsync(a => a.Id == id);
        if (analysis == null)
            return null;
        analysis.Findings.Sort((x, y) => x.Position.CompareTo(y.Position));
        foreach (var f in analysis.Findings)
            SortNotes(f);
        return analysis;
    }

    public async Task<AiAnalysis?> LastSucceededAsync()
    {
        await using var db = factory.CreateDbContext();
        var id = await db.AiAnalyses.AsNoTracking()
            .Where(a => a.Status == AiAnalysisStatus.Succeeded)
            .OrderByDescending(a => a.StartedAt).ThenByDescending(a => a.Id)
            .Select(a => (int?)a.Id)
            .FirstOrDefaultAsync();
        return id == null ? null : await GetAsync(id.Value);
    }

    // The owner's opinion of a recommendation. Choosing the same one again clears it.
    public async Task<AiFinding> SetFeedbackAsync(int findingId, AiFindingFeedback feedback)
    {
        await using var db = factory.CreateDbContext();
        var finding = await db.AiFindings.FirstOrDefaultAsync(f => f.Id == findingId)
                      ?? throw new InvalidOperationException("La recomendación ya no existe.");
        var before = finding.Feedback;
        finding.Feedback = before == feedback ? AiFindingFeedback.None : feedback;
        finding.FeedbackAt = clock();
        finding.FeedbackBy = auth.CurrentUserName;
        await db.SaveChangesAsync();

        await audit.LogAsync(AuditCategory.Insights, "Opinión sobre recomendación",
            $"Recomendación \"{finding.Title}\": {finding.Feedback.DisplayName()}",
            $"Antes: {before.DisplayName()}", AuditEntity.AiAnalysis, finding.AiAnalysisId);
        await DatabaseFile.FlushAsync(factory, $"opinion on AI finding #{finding.Id}");
        return finding;
    }

    // A follow-up note on a recommendation: what was done and what happened. Dated and signed;
    // it is shown on the recommendation, in the follow-up list and goes to the next analyses.
    public async Task<AiFindingNote> AddNoteAsync(int findingId, string text)
    {
        var clean = (text ?? string.Empty).Trim();
        if (clean.Length == 0)
            throw new ArgumentException("Escribí qué pasó con la recomendación.");
        if (clean.Length > AiFindingNote.MaxLength)
            throw new ArgumentException($"La nota es muy larga: puede tener hasta {AiFindingNote.MaxLength} caracteres.");

        await using var db = factory.CreateDbContext();
        var finding = await db.AiFindings.FirstOrDefaultAsync(f => f.Id == findingId)
                      ?? throw new InvalidOperationException("La recomendación ya no existe.");
        var note = new AiFindingNote
        {
            AiFindingId = finding.Id,
            CreatedAt = clock(),
            UserName = auth.CurrentUserName,
            Text = clean
        };
        db.AiFindingNotes.Add(note);
        await db.SaveChangesAsync();

        await audit.LogAsync(AuditCategory.Insights, "Nota sobre recomendación",
            $"Recomendación \"{finding.Title}\": nota agregada", clean, AuditEntity.AiAnalysis, finding.AiAnalysisId);
        await DatabaseFile.FlushAsync(factory, $"note on AI finding #{finding.Id}");
        return note;
    }

    // Deletes a note written by mistake. Its text stays in the audit log.
    public async Task DeleteNoteAsync(int noteId)
    {
        await using var db = factory.CreateDbContext();
        var note = await db.AiFindingNotes.Include(n => n.Finding).FirstOrDefaultAsync(n => n.Id == noteId)
                   ?? throw new InvalidOperationException("La nota ya no existe.");
        db.AiFindingNotes.Remove(note);
        await db.SaveChangesAsync();

        await audit.LogAsync(AuditCategory.Insights, "Nota borrada",
            $"Recomendación \"{note.Finding?.Title}\": se borró la nota del {note.CreatedAt:dd/MM/yyyy}", note.Text,
            AuditEntity.AiAnalysis, note.Finding?.AiAnalysisId);
        await DatabaseFile.FlushAsync(factory, $"note #{note.Id} deleted");
    }

    // The recommendations of every analysis that the owner marked or commented on, the latest
    // news first: the follow-up list, and what the AI gets of the older analyses. The one given
    // (the previous analysis, which travels whole) is left out.
    public async Task<List<AiFollowUpItem>> FollowUpAsync(int? exceptAnalysisId = null)
    {
        await using var db = factory.CreateDbContext();
        var rows = await db.AiFindings.AsNoTracking()
            .Where(f => f.Kind == AiFindingKind.Recommendation
                        && (f.Feedback != AiFindingFeedback.None || f.Notes.Any())
                        && f.AiAnalysisId != exceptAnalysisId)
            .Select(f => new { Finding = f, Notes = f.Notes.ToList(), f.Analysis!.StartedAt })
            .ToListAsync();
        return rows
            .Select(r =>
            {
                r.Finding.Notes = r.Notes;
                SortNotes(r.Finding);
                return new AiFollowUpItem(r.Finding, r.StartedAt);
            })
            .OrderByDescending(i => i.LastNews).ThenByDescending(i => i.AnalysisAt).ThenBy(i => i.Finding.Position)
            .ToList();
    }

    private static void SortNotes(AiFinding f) =>
        f.Notes.Sort((x, y) => x.CreatedAt != y.CreatedAt ? x.CreatedAt.CompareTo(y.CreatedAt) : x.Id.CompareTo(y.Id));

    // An analysis left Running means the app closed while waiting for the answer.
    public async Task<int> RecoverInterruptedAsync()
    {
        await using var db = factory.CreateDbContext();
        var stuck = await db.AiAnalyses.Where(a => a.Status == AiAnalysisStatus.Running).ToListAsync();
        foreach (var a in stuck)
        {
            a.Status = AiAnalysisStatus.Failed;
            a.ErrorCode = AiErrorCode.Interrupted.ToString();
            a.ErrorMessage = "La aplicación se cerró antes de que terminara el análisis.";
            a.FinishedAt ??= clock();
        }
        await db.SaveChangesAsync();
        if (stuck.Count > 0)
            Logger.Info($"AI analyses left running and marked as failed: {string.Join(", ", stuck.Select(a => a.Id))}");
        return stuck.Count;
    }

    private async Task SaveAsync(AiAnalysis analysis)
    {
        await using var db = factory.CreateDbContext();
        db.AiAnalyses.Update(analysis);
        await db.SaveChangesAsync();
    }

    // Storing the failure must not hide the original error.
    private async Task TrySaveAsync(AiAnalysis analysis)
    {
        try
        {
            await SaveAsync(analysis);
        }
        catch (Exception ex)
        {
            Logger.Error($"Could not store the failed AI analysis #{analysis.Id}", ex);
        }
    }

    private void Notify()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Logger.Error("AI analysis change notification failed", ex);
        }
    }

    private static AiException NotRun(AiErrorCode code, string message) => new(code, message);

    // Open, logging why a model cannot be used (it is an expected situation, not an error).
    private async Task<(AiProfile Profile, IAiClient Client)> OpenOrLogAsync(string? modelKey)
    {
        try
        {
            return await OpenAsync(modelKey);
        }
        catch (AiException ex) when (ex.IsExpected)
        {
            Logger.Info($"AI analysis not run ({ex.Code}): {ex.Message}");
            throw;
        }
    }

    private static string Period(AiAnalysis? a) =>
        a == null ? "período sin datos" : $"{a.PeriodFrom:dd/MM/yyyy} al {a.PeriodTo:dd/MM/yyyy}";

    public static string Usd(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}

// The models offered on screen and, per provider that could not be read, why (Spanish).
public sealed record AiModelList(IReadOnlyList<AiProfile> Models, IReadOnlyList<string> Problems);

// A recommendation of the follow-up list, with the date of its analysis. Its latest news is the
// newest of its opinion and its notes.
public sealed record AiFollowUpItem(AiFinding Finding, DateTime AnalysisAt)
{
    public DateTime LastNews { get; } = new[]
        {
            Finding.Feedback != AiFindingFeedback.None ? Finding.FeedbackAt : null,
            Finding.Notes.Count > 0 ? Finding.Notes.Max(n => n.CreatedAt) : (DateTime?)null
        }
        .Max() ?? AnalysisAt;
}
