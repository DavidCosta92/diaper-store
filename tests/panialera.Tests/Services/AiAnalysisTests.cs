using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.Services;

public class AiAnalysisServiceTests : IDisposable
{
    private readonly TestDb T = new();
    private readonly List<ErrorNotice> _errors = new();
    private readonly Action<ErrorNotice> _handler;

    public AiAnalysisServiceTests()
    {
        _handler = _errors.Add;
        ErrorHub.ErrorOccurred += _handler;
    }

    public void Dispose()
    {
        ErrorHub.ErrorOccurred -= _handler;
        T.Dispose();
    }

    private async Task SellMany(int count, int? customerId = null)
    {
        var p = await T.NewProduct("PAÑAL MARCA", description: "XXG x 50", stock: 100, cost: 80, price: 100);
        for (var i = 0; i < count; i++)
            await T.Sell(p, 1, customerId: customerId, date: DateTime.Now.AddDays(-i));
    }

    private async Task<List<AiAnalysis>> Stored()
    {
        await using var db = T.Context();
        return await db.AiAnalyses.AsNoTracking().Include(a => a.Findings).OrderBy(a => a.Id).ToListAsync();
    }

    [Fact]
    public async Task Run_StoresWhatWasSentTheAnswerAndTheCost_AndAudits()
    {
        await LogInAs("dueño");
        await SellMany(AiAnalysisService.MinSales);

        var analysis = await T.Ai.RunAsync(null, null);

        var stored = Assert.Single(await Stored());
        Assert.Equal(analysis.Id, stored.Id);
        Assert.Equal(AiAnalysisStatus.Succeeded, stored.Status);
        Assert.Equal("Se venden sobre todo pañales de bebé talle XXG.", stored.Summary);
        Assert.Equal(AiPrompt.Version, stored.PromptVersion);
        Assert.Equal("dueño", stored.UserName);
        Assert.Equal(0.08m, stored.CostUsd); // 10,000 x 4 + 2,000 x 20 per million
        Assert.Equal((10_000, 2_000), (stored.InputTokens, stored.OutputTokens));
        Assert.Contains("\"sales\":10", stored.InputJson);
        Assert.Equal(FakeAiClient.ValidAnswer, stored.OutputJson);
        Assert.Equal(
            [AiFindingKind.Recommendation, AiFindingKind.Recommendation, AiFindingKind.Trend, AiFindingKind.Trend,
             AiFindingKind.Warning, AiFindingKind.Action, AiFindingKind.Action],
            stored.Findings.OrderBy(f => f.Position).Select(f => f.Kind));

        var request = Assert.Single(T.AiClient.Requests);
        Assert.Equal(("modelo-1", "high"), (request.Model, request.Effort));
        Assert.Equal(AiPrompt.System, request.System);
        Assert.Equal(AiPrompt.Schema, request.SchemaJson);
        Assert.EndsWith(stored.InputJson, request.User);

        var log = Assert.Single(await T.AuditLog(AuditCategory.Insights));
        Assert.Equal("Análisis con IA", log.Action);
        Assert.Contains("2 recomendaciones", log.Description);
        Assert.Equal((AuditEntity.AiAnalysis, analysis.Id), (log.EntityType, log.EntityId));
        Assert.Empty(_errors);
    }

    private async Task LogInAs(string name) => T.Auth.SignIn(await T.NewUser(name, UserRole.Admin));

    [Fact]
    public async Task Run_NeverSendsCustomerNamesOrPhones()
    {
        var marta = (await T.Customers.AddAsync(new Customer { Name = "Marta Gómez", Phone = "264 555-1234" })).customer!;
        await SellMany(AiAnalysisService.MinSales, marta.Id);

        await T.Ai.RunAsync(null, null);

        var sent = Assert.Single(T.AiClient.Requests).User;
        Assert.DoesNotContain("Marta", sent);
        Assert.DoesNotContain("555", sent);
        Assert.DoesNotContain($"\"customerId\"", sent);
        Assert.Contains("\"customer\":\"C1\"", sent);
    }

    [Fact]
    public async Task Run_WithoutKey_IsNotRunNorStored()
    {
        await SellMany(AiAnalysisService.MinSales);
        var ai = T.NewAi(TestDb.AiTestSettings(TestDb.AiTestAccount with { ApiKey = null }));

        var ex = await Assert.ThrowsAsync<AiException>(() => ai.RunAsync(null, null));

        Assert.Equal(AiErrorCode.NotConfigured, ex.Code);
        Assert.True(ex.IsExpected);
        Assert.False(ai.IsConfigured);
        Assert.Empty(T.AiClient.Requests);
        Assert.Empty(await Stored());
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Run_WithFewSales_IsNotRun()
    {
        await SellMany(AiAnalysisService.MinSales - 1);

        var ex = await Assert.ThrowsAsync<AiException>(() => T.Ai.RunAsync(null, null));

        Assert.Equal(AiErrorCode.NotEnoughData, ex.Code);
        Assert.Contains($"hay {AiAnalysisService.MinSales - 1} ventas", ex.Message);
        Assert.Empty(T.AiClient.Requests);
        Assert.Empty(await Stored());
        Assert.False(T.Ai.IsRunning);
    }

    [Fact]
    public async Task Run_MonthlyCapReached_IsNotRun_AndLastMonthDoesNotCount()
    {
        await SellMany(AiAnalysisService.MinSales);
        await using (var db = T.Context())
        {
            db.AiAnalyses.Add(new AiAnalysis { StartedAt = DateTime.Now.AddMonths(-1), CostUsd = 50m, Status = AiAnalysisStatus.Succeeded });
            await db.SaveChangesAsync();
        }

        await T.Ai.RunAsync(null, null); // last month's 50 do not count

        await using (var db = T.Context())
        {
            db.AiAnalyses.Add(new AiAnalysis { StartedAt = DateTime.Now, CostUsd = 9.95m, Status = AiAnalysisStatus.Succeeded });
            await db.SaveChangesAsync();
        }
        Assert.Equal(10.03m, await T.Ai.MonthSpendAsync());

        var ex = await Assert.ThrowsAsync<AiException>(() => T.Ai.RunAsync(null, null));

        Assert.Equal(AiErrorCode.MonthlyLimit, ex.Code);
        Assert.Contains("US$ 10.03", ex.Message);
        Assert.Single(T.AiClient.Requests);
    }

    [Fact]
    public async Task Run_NoCap_WhenTheLimitIsZero()
    {
        await SellMany(AiAnalysisService.MinSales);
        await using (var db = T.Context())
        {
            db.AiAnalyses.Add(new AiAnalysis { StartedAt = DateTime.Now, CostUsd = 500m, Status = AiAnalysisStatus.Succeeded });
            await db.SaveChangesAsync();
        }

        await T.NewAi(TestDb.AiTestSettings() with { MonthlyLimitUsd = 0 }).RunAsync(null, null);

        Assert.Single(T.AiClient.Requests);
    }

    [Fact]
    public async Task Run_ProviderError_IsStoredAndReported()
    {
        await SellMany(AiAnalysisService.MinSales);
        T.AiClient.Throw = new AiException(AiErrorCode.InvalidKey, "La clave no sirve.", new HttpRequestException("401 detalle técnico"));

        var ex = await Assert.ThrowsAsync<AiException>(() => T.Ai.RunAsync(null, null));

        Assert.Equal(AiErrorCode.InvalidKey, ex.Code);
        var stored = Assert.Single(await Stored());
        Assert.Equal(AiAnalysisStatus.Failed, stored.Status);
        Assert.Equal(("InvalidKey", "La clave no sirve."), (stored.ErrorCode, stored.ErrorMessage));
        Assert.Contains("401 detalle técnico", stored.ErrorDetail);
        Assert.NotNull(stored.FinishedAt);
        Assert.Empty(stored.Findings);

        var notice = Assert.Single(_errors);
        Assert.Contains("análisis con IA", notice.Context);
        Assert.Equal("La clave no sirve.", notice.Message);
        Assert.False(T.Ai.IsRunning);
    }

    [Fact]
    public async Task Run_UnexpectedException_IsStoredAsUnknown()
    {
        await SellMany(AiAnalysisService.MinSales);
        T.AiClient.Throw = new InvalidOperationException("algo raro");

        var ex = await Assert.ThrowsAsync<AiException>(() => T.Ai.RunAsync(null, null));

        Assert.Equal(AiErrorCode.Unknown, ex.Code);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Equal("Unknown", Assert.Single(await Stored()).ErrorCode);
        Assert.Single(_errors);
    }

    [Fact]
    public async Task Run_Refused_KeepsTheTokensSpent()
    {
        await SellMany(AiAnalysisService.MinSales);
        T.AiClient.Response = FakeAiClient.Answer("", AiStop.Refused, "refusal", "cyber");

        var ex = await Assert.ThrowsAsync<AiException>(() => T.Ai.RunAsync(null, null));

        Assert.Equal(AiErrorCode.Refused, ex.Code);
        Assert.Contains("cyber", ex.Message);
        var stored = Assert.Single(await Stored());
        Assert.Equal((AiAnalysisStatus.Failed, "refusal"), (stored.Status, stored.StopReason));
        Assert.Equal(0.08m, stored.CostUsd);
    }

    [Fact]
    public async Task Run_TruncatedAnswer_Fails()
    {
        await SellMany(AiAnalysisService.MinSales);
        T.AiClient.Response = FakeAiClient.Answer("{\"summary\": \"cort", AiStop.Truncated, "max_tokens");

        var ex = await Assert.ThrowsAsync<AiException>(() => T.Ai.RunAsync(null, null));

        Assert.Equal(AiErrorCode.Truncated, ex.Code);
        Assert.Equal("Truncated", Assert.Single(await Stored()).ErrorCode);
    }

    [Fact]
    public async Task Run_UnreadableAnswer_KeepsTheRawText()
    {
        await SellMany(AiAnalysisService.MinSales);
        T.AiClient.Response = FakeAiClient.Answer("esto no es JSON");

        var ex = await Assert.ThrowsAsync<AiException>(() => T.Ai.RunAsync(null, null));

        Assert.Equal(AiErrorCode.InvalidResponse, ex.Code);
        var stored = Assert.Single(await Stored());
        Assert.Equal("esto no es JSON", stored.OutputJson);
        Assert.Equal(AiAnalysisStatus.Failed, stored.Status);
    }

    [Fact]
    public async Task Cancel_StoresCancelled_WithoutReportingAnError()
    {
        await SellMany(AiAnalysisService.MinSales);
        T.AiClient.Hold = new TaskCompletionSource();

        var run = T.Ai.RunAsync(null, null);
        await WaitUntil(() => T.AiClient.Requests.Count == 1);
        Assert.True(T.Ai.IsRunning);
        T.Ai.Cancel();

        var ex = await Assert.ThrowsAsync<AiException>(() => run);

        Assert.Equal(AiErrorCode.Cancelled, ex.Code);
        Assert.Equal(AiAnalysisStatus.Cancelled, Assert.Single(await Stored()).Status);
        Assert.Empty(_errors);
        Assert.Contains(await T.AuditLog(AuditCategory.Insights), l => l.Action == "Análisis cancelado");
        Assert.False(T.Ai.IsRunning);
    }

    [Fact]
    public async Task Run_WhileAnotherRuns_IsBusy()
    {
        await SellMany(AiAnalysisService.MinSales);
        T.AiClient.Hold = new TaskCompletionSource();
        var first = T.Ai.RunAsync(null, null);
        await WaitUntil(() => T.AiClient.Requests.Count == 1);

        var ex = await Assert.ThrowsAsync<AiException>(() => T.Ai.RunAsync(null, null));

        Assert.Equal(AiErrorCode.Busy, ex.Code);
        T.AiClient.Hold.SetResult();
        await first;
        Assert.Single(await Stored());
    }

    [Fact]
    public async Task Run_SendsThePreviousAnalysisWithTheOwnersOpinion()
    {
        await SellMany(AiAnalysisService.MinSales);
        var first = await T.Ai.RunAsync(null, null);
        var rec = first.Findings.First(f => f.Kind == AiFindingKind.Recommendation);
        await T.Ai.SetFeedbackAsync(rec.Id, AiFindingFeedback.Done);

        await T.Ai.RunAsync(null, null);

        Assert.DoesNotContain("previousAnalysis", T.AiClient.Requests[0].User);
        var second = T.AiClient.Requests[1].User;
        Assert.Contains("\"previousAnalysis\"", second);
        Assert.Contains("\"title\":\"Reponer PAÑAL MARCA\",\"subject\":\"PAÑAL MARCA\",\"ownerOpinion\":\"Hecha\"", second);
    }

    [Fact]
    public async Task Feedback_SameOptionTwiceClearsIt_AndIsAudited()
    {
        await LogInAs("dueño");
        await SellMany(AiAnalysisService.MinSales);
        var analysis = await T.Ai.RunAsync(null, null);
        var rec = analysis.Findings.First(f => f.Kind == AiFindingKind.Recommendation);

        Assert.Equal(AiFindingFeedback.Useful, (await T.Ai.SetFeedbackAsync(rec.Id, AiFindingFeedback.Useful)).Feedback);
        var cleared = await T.Ai.SetFeedbackAsync(rec.Id, AiFindingFeedback.Useful);

        Assert.Equal(AiFindingFeedback.None, cleared.Feedback);
        Assert.Equal("dueño", cleared.FeedbackBy);
        var logs = (await T.AuditLog(AuditCategory.Insights)).Where(l => l.Action == "Opinión sobre recomendación").ToList();
        Assert.Equal(2, logs.Count);
        Assert.Contains("Reponer PAÑAL MARCA", logs[0].Description);
        Assert.Contains("Útil", logs[0].Description);
    }

    [Fact]
    public async Task Notes_AreDatedAndSigned_OldestFirst_AuditedAndCanBeDeleted()
    {
        await LogInAs("dueño");
        var offset = TimeSpan.Zero;
        var ai = T.NewAi(clock: () => DateTime.Now + offset);
        await SellMany(AiAnalysisService.MinSales);
        var analysis = await ai.RunAsync(null, null);
        var rec = analysis.Findings.First(f => f.Kind == AiFindingKind.Recommendation);

        var first = await ai.AddNoteAsync(rec.Id, "  Pedí 4 paquetes.  ");
        offset = TimeSpan.FromDays(14);
        var second = await ai.AddNoteAsync(rec.Id, "Se vendieron en dos semanas: funcionó.");

        var notes = (await ai.GetAsync(analysis.Id))!.Findings.First(f => f.Id == rec.Id).Notes;
        Assert.Equal(["Pedí 4 paquetes.", "Se vendieron en dos semanas: funcionó."], notes.Select(n => n.Text));
        Assert.Equal(14, Math.Round((second.CreatedAt - first.CreatedAt).TotalDays));
        Assert.Equal("dueño", notes[0].UserName);
        await Assert.ThrowsAsync<ArgumentException>(() => ai.AddNoteAsync(rec.Id, "   "));
        await Assert.ThrowsAsync<ArgumentException>(() => ai.AddNoteAsync(rec.Id, new string('x', AiFindingNote.MaxLength + 1)));

        await ai.DeleteNoteAsync(first.Id);

        var left = (await ai.GetAsync(analysis.Id))!.Findings.First(f => f.Id == rec.Id).Notes;
        Assert.Equal(second.Id, Assert.Single(left).Id);
        var logs = await T.AuditLog(AuditCategory.Insights);
        Assert.Equal(2, logs.Count(l => l.Action == "Nota sobre recomendación"));
        Assert.Contains(logs, l => l.Action == "Nota sobre recomendación" && l.Details == "Pedí 4 paquetes.");
        var deleted = Assert.Single(logs, l => l.Action == "Nota borrada");
        Assert.Contains("Reponer PAÑAL MARCA", deleted.Description);
        Assert.Equal("Pedí 4 paquetes.", deleted.Details);
    }

    // The text after the instruction line of the user message: the JSON that was sent.
    private string Sent(int request)
    {
        var user = T.AiClient.Requests[request].User;
        return user[(user.IndexOf('{'))..];
    }

    [Fact]
    public async Task Run_SendsTheOwnersNotes_AndWhatHappenedWithOlderAnalyses()
    {
        await SellMany(AiAnalysisService.MinSales);
        var first = await T.Ai.RunAsync(null, null);
        var rec = first.Findings.First(f => f.Kind == AiFindingKind.Recommendation);
        await T.Ai.SetFeedbackAsync(rec.Id, AiFindingFeedback.Done);
        await T.Ai.AddNoteAsync(rec.Id, "Pedí 4 paquetes; se vendieron en dos semanas.");

        await T.Ai.RunAsync(null, null); // its previous analysis is the first one
        await T.Ai.RunAsync(null, null); // now the first one is older: it goes in the follow-up

        using var second = JsonDocument.Parse(Sent(1));
        var previous = second.RootElement.GetProperty("previousAnalysis").GetProperty("recommendations")[0];
        Assert.Equal("Hecha", previous.GetProperty("ownerOpinion").GetString());
        Assert.Equal("Pedí 4 paquetes; se vendieron en dos semanas.", previous.GetProperty("ownerNotes")[0].GetProperty("text").GetString());
        Assert.False(second.RootElement.TryGetProperty("ownerFollowUp", out _));

        using var third = JsonDocument.Parse(Sent(2));
        Assert.False(third.RootElement.GetProperty("previousAnalysis").GetProperty("recommendations")[0]
            .TryGetProperty("ownerNotes", out _));
        var item = Assert.Single(third.RootElement.GetProperty("ownerFollowUp").GetProperty("recommendations").EnumerateArray());
        Assert.Equal("Reponer PAÑAL MARCA", item.GetProperty("title").GetString());
        Assert.Equal("Hecha", item.GetProperty("ownerOpinion").GetString());
        Assert.Equal(first.StartedAt.ToString("yyyy-MM-dd"), item.GetProperty("analysisDate").GetString());
        Assert.Equal("Pedí 4 paquetes; se vendieron en dos semanas.", item.GetProperty("ownerNotes")[0].GetProperty("text").GetString());
        Assert.Equal(0, third.RootElement.GetProperty("ownerFollowUp").GetProperty("recommendationsNotShown").GetInt32());
    }

    [Fact]
    public async Task FollowUp_IsWhatWasMarkedOrCommented_LatestNewsFirst()
    {
        var offset = TimeSpan.Zero;
        var ai = T.NewAi(clock: () => DateTime.Now + offset);
        await SellMany(AiAnalysisService.MinSales);
        var analysis = await ai.RunAsync(null, null);
        var recs = analysis.Findings.Where(f => f.Kind == AiFindingKind.Recommendation).OrderBy(f => f.Position).ToList();
        Assert.Empty(await ai.FollowUpAsync());

        await ai.AddNoteAsync(recs[0].Id, "Pedí 4 paquetes.");
        offset = TimeSpan.FromDays(1);
        await ai.SetFeedbackAsync(recs[1].Id, AiFindingFeedback.NotUseful);

        var list = await ai.FollowUpAsync();
        Assert.Equal([recs[1].Id, recs[0].Id], list.Select(i => i.Finding.Id));
        Assert.Equal("Pedí 4 paquetes.", Assert.Single(list[1].Finding.Notes).Text);
        Assert.Equal(analysis.StartedAt.Date, list[0].AnalysisAt.Date);

        offset = TimeSpan.FromDays(2);
        await ai.AddNoteAsync(recs[0].Id, "Se vendieron: funcionó.");
        Assert.Equal(recs[0].Id, (await ai.FollowUpAsync())[0].Finding.Id);

        await ai.SetFeedbackAsync(recs[1].Id, AiFindingFeedback.NotUseful); // cleared: out of the list
        Assert.Equal([recs[0].Id], (await ai.FollowUpAsync()).Select(i => i.Finding.Id));
        Assert.Empty(await ai.FollowUpAsync(exceptAnalysisId: analysis.Id));
    }

    [Fact]
    public async Task RecoverInterrupted_MarksRunningAsFailed()
    {
        await using (var db = T.Context())
        {
            db.AiAnalyses.Add(new AiAnalysis { StartedAt = DateTime.Now, Status = AiAnalysisStatus.Running });
            db.AiAnalyses.Add(new AiAnalysis { StartedAt = DateTime.Now, Status = AiAnalysisStatus.Succeeded });
            await db.SaveChangesAsync();
        }

        Assert.Equal(1, await T.Ai.RecoverInterruptedAsync());

        var stored = await Stored();
        Assert.Equal((AiAnalysisStatus.Failed, "Interrupted"), (stored[0].Status, stored[0].ErrorCode));
        Assert.Equal(AiAnalysisStatus.Succeeded, stored[1].Status);
    }

    [Fact]
    public async Task History_NewestFirst_WithRecommendationsAndErrors()
    {
        await SellMany(AiAnalysisService.MinSales);
        await T.Ai.RunAsync(null, null);
        T.AiClient.Throw = new AiException(AiErrorCode.Overloaded, "Saturado.");
        await Assert.ThrowsAsync<AiException>(() => T.Ai.RunAsync(null, null));

        var history = await T.Ai.HistoryAsync();

        Assert.Equal([AiAnalysisStatus.Failed, AiAnalysisStatus.Succeeded], history.Select(h => h.Status));
        Assert.Equal("Saturado.", history[0].ErrorMessage);
        Assert.Equal(2, history[1].Recommendations);
        Assert.Equal(AiAnalysisStatus.Succeeded, (await T.Ai.LastSucceededAsync())!.Status);
    }

    [Fact]
    public async Task CheckConnection_Ok_AndErrorsAreReported()
    {
        await T.Ai.CheckConnectionAsync();
        Assert.Equal(1, T.AiClient.Checks);

        T.AiClient.CheckThrows = new AiException(AiErrorCode.ModelNotFound, "No existe el modelo.");
        var ex = await Assert.ThrowsAsync<AiException>(() => T.Ai.CheckConnectionAsync());

        Assert.Equal(AiErrorCode.ModelNotFound, ex.Code);
        Assert.Single(_errors);
    }

    [Fact]
    public async Task Preview_IsWhatWouldBeSent_WithoutCallingTheAi()
    {
        await SellMany(3);

        var json = await T.Ai.PreviewAsync(null, null);

        Assert.Contains("\"sales\": 3", json);
        Assert.Empty(T.AiClient.Requests);
    }

    // The phone downloads only panialera.db. In the app another connection stays open (the pool),
    // so without moving the WAL into the main file the analysis would not be in the copy.
    [Fact]
    public async Task Run_LeavesTheAnalysisInTheMainFile_ForThePhone()
    {
        await SellMany(AiAnalysisService.MinSales);
        await using var open = new SqliteConnection($"Data Source={T.DbPath};Pooling=False");
        await open.OpenAsync();
        Assert.Equal("wal", await Scalar(open, "PRAGMA journal_mode;"));

        var analysis = await T.Ai.RunAsync(null, null);
        await T.Ai.SetFeedbackAsync(analysis.Findings.First().Id, AiFindingFeedback.Useful);
        await T.Ai.AddNoteAsync(analysis.Findings.First().Id, "Pedí 4 paquetes.");

        var copy = Path.Combine(T.Dir, "phone-copy.db");
        File.Copy(T.DbPath, copy);
        await using var phone = new SqliteConnection($"Data Source={copy};Mode=ReadOnly;Pooling=False");
        await phone.OpenAsync();
        Assert.Equal("1", await Scalar(phone, "SELECT COUNT(*) FROM AiAnalyses WHERE Status = 'Succeeded';"));
        Assert.Equal("Useful", await Scalar(phone, $"SELECT Feedback FROM AiFindings WHERE Id = {analysis.Findings.First().Id};"));
        Assert.Equal("Pedí 4 paquetes.", await Scalar(phone, "SELECT Text FROM AiFindingNotes;"));
    }

    private static async Task<string?> Scalar(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    [Fact]
    public async Task Run_WithAChosenModel_UsesItsModelEffortAndPrices()
    {
        await SellMany(AiAnalysisService.MinSales);

        var analysis = await T.Ai.RunAsync(null, null, "Claude|modelo-barato");

        // The provider lists it without effort support: none is sent.
        var request = Assert.Single(T.AiClient.Requests);
        Assert.Equal(("modelo-barato", (string?)null), (request.Model, request.Effort));
        Assert.Equal(("Claude", "modelo-barato", 0.002m), (analysis.Provider, analysis.Model, analysis.CostUsd));
        Assert.Equal(["Claude"], T.AiOpened);
        Assert.Contains("Modelo barato", (await T.AuditLog(AuditCategory.Insights)).Single().Details);
    }

    [Fact]
    public async Task Run_SameAccountTwice_OpensItsConnectionAndListsItsModelsOnce()
    {
        await SellMany(AiAnalysisService.MinSales);

        await T.Ai.RunAsync(null, null);
        await T.Ai.RunAsync(null, null, "Claude|modelo-barato");

        Assert.Equal(["Claude"], T.AiOpened);
        Assert.Equal(1, T.AiClient.Lists);
    }

    [Fact]
    public async Task Run_ModelOfAnotherProvider_IsNotRun()
    {
        await SellMany(AiAnalysisService.MinSales);

        var ex = await Assert.ThrowsAsync<AiException>(() => T.Ai.RunAsync(null, null, "DeepSeek|deepseek-chat"));

        Assert.Equal(AiErrorCode.NotConfigured, ex.Code);
        Assert.Contains("\"DeepSeek|deepseek-chat\"", ex.Message);
        Assert.Empty(T.AiClient.Requests);
        Assert.Empty(await Stored());
    }

    [Fact]
    public async Task Run_ModelNotListed_IsUsedAsItIs_WithTheEffortAndAHighEstimate()
    {
        await SellMany(AiAnalysisService.MinSales);

        var analysis = await T.Ai.RunAsync(null, null, "Claude|otro-modelo");

        var request = Assert.Single(T.AiClient.Requests);
        Assert.Equal(("otro-modelo", "high"), (request.Model, request.Effort));
        Assert.Equal(0.2m, analysis.CostUsd); // no price: 10 / 50 per million
    }

    [Fact]
    public async Task AccountOfAnUnknownProvider_IsNotUsable()
    {
        var ai = T.NewAi(TestDb.AiTestSettings(TestDb.AiTestAccount with { Provider = "DeepSeek" }));

        Assert.False(ai.IsConfigured);
        var ex = await Assert.ThrowsAsync<AiException>(() => ai.RunAsync(null, null));
        Assert.Equal(AiErrorCode.NotConfigured, ex.Code);
        Assert.Contains("AiProviders", ex.Message);
        Assert.Empty(T.AiOpened);
    }

    [Fact]
    public async Task Models_AreTheProvidersList_WithTheirPricesAndEffort()
    {
        var list = await T.Ai.ModelsAsync();

        Assert.Empty(list.Problems);
        Assert.Equal(["Claude|modelo-1", "Claude|modelo-barato", "Claude|modelo-nuevo"], list.Models.Select(m => m.Key));
        Assert.Equal(("Modelo de prueba", "high", 4m, 20m),
            (list.Models[0].Name, list.Models[0].Effort, list.Models[0].InputUsdPerMTok, list.Models[0].OutputUsdPerMTok));
        Assert.Equal(((string?)null, 0.1m), (list.Models[1].Effort, list.Models[1].InputUsdPerMTok));
        Assert.False(list.Models[2].HasPrices);
    }

    [Fact]
    public async Task Models_AreKeptUntilRefreshed()
    {
        await T.Ai.ModelsAsync();
        await T.Ai.ModelsAsync();
        Assert.Equal(1, T.AiClient.Lists);

        T.AiClient.Models.RemoveAt(2);
        var list = await T.Ai.ModelsAsync(refresh: true);

        Assert.Equal(2, T.AiClient.Lists);
        Assert.Equal(2, list.Models.Count);
    }

    [Fact]
    public async Task Models_ProviderFails_IsReportedOnce_AndAskedAgainAfterAWhile()
    {
        var now = new DateTime(2026, 11, 24, 10, 0, 0);
        var ai = T.NewAi(clock: () => now);
        T.AiClient.ListThrows = new AiException(AiErrorCode.Network, "No se pudo conectar con el servicio de IA.");

        var list = await ai.ModelsAsync();
        await ai.ModelsAsync();

        Assert.Empty(list.Models);
        Assert.Equal(["Claude: No se pudo conectar con el servicio de IA."], list.Problems);
        Assert.Single(_errors);
        Assert.Equal(1, T.AiClient.Lists);

        T.AiClient.ListThrows = null;
        now = now.AddMinutes(3);
        list = await ai.ModelsAsync();

        Assert.Equal(2, T.AiClient.Lists);
        Assert.Empty(list.Problems);
        Assert.Equal(3, list.Models.Count);
    }

    [Fact]
    public async Task ProposedModel_IsTheLastOneUsed_ThenAiDefaultModel_ThenTheNewest()
    {
        await SellMany(AiAnalysisService.MinSales);
        var withDefault = T.NewAi(TestDb.AiTestSettings() with { DefaultModel = "MODELO-NUEVO" });

        Assert.Equal("Claude|modelo-1", await T.Ai.DefaultModelKeyAsync(await T.Ai.ModelsAsync()));
        Assert.Equal("Claude|modelo-nuevo", await withDefault.DefaultModelKeyAsync(await withDefault.ModelsAsync()));

        await T.Ai.RunAsync(null, null, "Claude|modelo-barato");

        Assert.Equal("Claude|modelo-barato", await withDefault.DefaultModelKeyAsync(await withDefault.ModelsAsync()));
    }

    [Fact]
    public async Task Run_WithoutTheList_UsesTheProposedModelAsItIs()
    {
        await SellMany(AiAnalysisService.MinSales);
        var ai = T.NewAi(TestDb.AiTestSettings() with { DefaultModel = "modelo-1" });
        T.AiClient.ListThrows = new AiException(AiErrorCode.Network, "Sin conexión.");

        await ai.RunAsync(null, null);

        Assert.Equal("modelo-1", Assert.Single(T.AiClient.Requests).Model);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition());
    }
}

public class AiPayloadTests
{
    [Fact]
    public void Payload_HasMonthsFamiliesAndAnonymousCustomers()
    {
        var report = new InsightsReport
        {
            From = new DateTime(2026, 10, 15),
            To = new DateTime(2026, 11, 20),
            Months =
            [
                new InsightMonthRow { Month = new DateTime(2026, 10, 1), Days = 17, Sales = 4, Units = 6, Revenue = 1234.4m },
                new InsightMonthRow { Month = new DateTime(2026, 11, 1), Days = 20, Sales = 8, Units = 9, Revenue = 2000m }
            ],
            Families = [new InsightGroupRow { Key = "DUFFY COTTON", Detail = "Pañal bebé", Units = 5, Revenue = 500m, Profit = 100m }],
            Customers =
            [
                new CustomerInsightRow { CustomerId = 77, Name = "Marta Gómez", Purchases = 3, FirstPurchase = new DateTime(2026, 10, 16), LastPurchase = new DateTime(2026, 11, 10) },
                new CustomerInsightRow { CustomerId = 12, Name = "Juan", Purchases = 1, FirstPurchase = new DateTime(2026, 11, 1), LastPurchase = new DateTime(2026, 11, 1) }
            ]
        };

        var json = AiPayload.Serialize(report, null, new DateTime(2026, 11, 23));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal(37, root.GetProperty("period").GetProperty("days").GetInt32());
        Assert.Equal("2026-10", root.GetProperty("months")[0].GetProperty("month").GetString());
        Assert.Equal(17, root.GetProperty("months")[0].GetProperty("daysObserved").GetInt32());
        Assert.Equal(1234m, root.GetProperty("months")[0].GetProperty("revenue").GetDecimal());
        Assert.Equal(20m, root.GetProperty("families")[0].GetProperty("marginPct").GetDecimal());
        var customers = root.GetProperty("customers").GetProperty("list");
        Assert.Equal(["C1", "C2"], customers.EnumerateArray().Select(c => c.GetProperty("customer").GetString()));
        Assert.Equal(10, customers[0].GetProperty("daysSinceLastPurchase").GetInt32());
        Assert.DoesNotContain("Marta", json);
        Assert.DoesNotContain("Juan", json);
        Assert.DoesNotContain("77", json);
        Assert.False(root.TryGetProperty("previousAnalysis", out _));
    }

    [Fact]
    public void Payload_CapsLongLists_AndSaysHowManyWereLeftOut()
    {
        var report = new InsightsReport
        {
            Families = Enumerable.Range(1, AiPayload.MaxFamilies + 5)
                .Select(i => new InsightGroupRow { Key = $"FAMILIA {i}" }).ToList()
        };

        using var doc = JsonDocument.Parse(AiPayload.Serialize(report, null, DateTime.Now));

        Assert.Equal(AiPayload.MaxFamilies, doc.RootElement.GetProperty("families").GetArrayLength());
        Assert.Equal(5, doc.RootElement.GetProperty("familiesNotShown").GetInt32());
    }

    [Fact]
    public void Payload_CapsTheOwnersFollowUp_AndSaysHowManyWereLeftOut()
    {
        var items = Enumerable.Range(1, AiPayload.MaxFollowUp + 3)
            .Select(i => new AiFollowUpItem(
                new AiFinding
                {
                    Kind = AiFindingKind.Recommendation,
                    Title = $"R{i}",
                    Feedback = AiFindingFeedback.Useful,
                    FeedbackAt = new DateTime(2026, 11, 1)
                },
                new DateTime(2026, 10, 1)))
            .ToList();

        using var doc = JsonDocument.Parse(AiPayload.Serialize(new InsightsReport(), null, DateTime.Now, items));

        var followUp = doc.RootElement.GetProperty("ownerFollowUp");
        Assert.Equal(AiPayload.MaxFollowUp, followUp.GetProperty("recommendations").GetArrayLength());
        Assert.Equal(3, followUp.GetProperty("recommendationsNotShown").GetInt32());
        var first = followUp.GetProperty("recommendations")[0];
        Assert.Equal("R1", first.GetProperty("title").GetString());
        Assert.Equal("2026-10-01", first.GetProperty("analysisDate").GetString());
        Assert.Equal("Útil", first.GetProperty("ownerOpinion").GetString());
        Assert.Equal("2026-11-01", first.GetProperty("opinionDate").GetString());
        Assert.False(first.TryGetProperty("ownerNotes", out _));
    }

    [Fact]
    public void Pretty_IndentsJson_AndLeavesOtherTextAlone()
    {
        Assert.Contains("\n", AiPayload.Pretty("{\"a\":1}"));
        Assert.Equal("no es json", AiPayload.Pretty("no es json"));
    }
}

public class AiResultTests
{
    [Fact]
    public void Parse_ReadsRecommendationsTrendsAndWarningsInOrder()
    {
        var result = AiResult.Parse(FakeAiClient.ValidAnswer);

        Assert.Equal("Se venden sobre todo pañales de bebé talle XXG.", result.Summary);
        Assert.Equal([0, 1, 2, 3, 4, 5, 6], result.Findings.Select(f => f.Position));
        var first = result.Findings[0];
        Assert.Equal(("Faltantes", "Alta", "Reponer PAÑAL MARCA", "PAÑAL MARCA"), (first.Category, first.Priority, first.Title, first.Subject));
        Assert.Equal("Pedir 10 unidades esta semana.", first.Action);
        var trend = result.Findings[2];
        Assert.Equal((AiFindingKind.Trend, "Unidades por mes", "Sube", "Baja"), (trend.Kind, trend.Title, trend.Direction, trend.Confidence));
        Assert.Equal("type|Pañal bebé|units", trend.Chart);
        Assert.Equal(AiTrendSeries.NoChart, result.Findings[3].Chart);
        Assert.Equal((AiFindingKind.Warning, "Hay productos vendidos con costo $0."), (result.Findings[4].Kind, result.Findings[4].Title));
        Assert.Equal(["Pedí 10 PAÑAL MARCA esta semana.", "Revisá el precio de las toallitas."],
            result.Findings.Where(f => f.Kind == AiFindingKind.Action).Select(f => f.Title));
    }

    [Fact]
    public void Parse_ValuesOutsideTheLists_BecomeNeutral_AndEmptyItemsAreDropped()
    {
        var result = AiResult.Parse("""
            {"summary":" ok ","recommendations":[
              {"category":"cosa rara","priority":"urgentísima","title":"  A  ","detail":"","evidence":"","action":"","subject":""},
              {"category":"faltantes","priority":"alta","title":"   ","detail":"","evidence":"","action":"","subject":""}],
             "trends":[{"subject":"x","metric":"m","direction":"de costado","confidence":"total","evidence":""}],
             "dataWarnings":["", "  "]}
            """);

        Assert.Equal("ok", result.Summary);
        var rec = Assert.Single(result.Findings, f => f.Kind == AiFindingKind.Recommendation);
        Assert.Equal(("Otro", "Media", "A"), (rec.Category, rec.Priority, rec.Title));
        var trend = Assert.Single(result.Findings, f => f.Kind == AiFindingKind.Trend);
        Assert.Equal(("Sin datos suficientes", "Baja"), (trend.Direction, trend.Confidence));
        Assert.DoesNotContain(result.Findings, f => f.Kind == AiFindingKind.Warning);
    }

    [Theory]
    [InlineData("no es json")]
    [InlineData("{\"summary\":\"\"}")]
    [InlineData("null")]
    public void Parse_Unreadable_IsInvalidResponse(string text)
    {
        var ex = Assert.Throws<AiException>(() => AiResult.Parse(text));

        Assert.Equal(AiErrorCode.InvalidResponse, ex.Code);
    }

    [Fact]
    public void Parse_CapsTheLists()
    {
        var recs = string.Join(",", Enumerable.Range(1, 30).Select(i =>
            $"{{\"category\":\"Otro\",\"priority\":\"Baja\",\"title\":\"R{i}\",\"detail\":\"\",\"evidence\":\"\",\"action\":\"\",\"subject\":\"\"}}"));

        var result = AiResult.Parse($"{{\"summary\":\"s\",\"recommendations\":[{recs}],\"trends\":[],\"dataWarnings\":[]}}");

        Assert.Equal(AiResult.MaxRecommendations, result.Findings.Count);
    }
}

public class AiPromptAndSettingsTests
{
    [Fact]
    public void Schema_IsValidJson_WithTheListsTheParserAccepts()
    {
        using var doc = JsonDocument.Parse(AiPrompt.Schema);
        var rec = doc.RootElement.GetProperty("properties").GetProperty("recommendations").GetProperty("items");

        Assert.Equal(AiPrompt.Categories,
            rec.GetProperty("properties").GetProperty("category").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.False(doc.RootElement.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["summary", "recommendations", "trends", "dataWarnings", "toApply"],
            doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void Cost_UsesTheModelsPrices_OrHighOnesWhenItHasNone()
    {
        Assert.Equal(0.08m, TestDb.AiTestProfile.Estimate(10_000, 2_000)); // 10,000 x 4 + 2,000 x 20 per million
        Assert.Equal(0.002m, (TestDb.AiTestProfile with { InputUsdPerMTok = 0.1m, OutputUsdPerMTok = 0.5m }).Estimate(10_000, 2_000));
        var withoutPrices = TestDb.AiTestProfile with { InputUsdPerMTok = 0, OutputUsdPerMTok = 0 };
        Assert.False(withoutPrices.HasPrices);
        Assert.Equal(0.2m, withoutPrices.Estimate(10_000, 2_000));
    }

    [Fact]
    public void Settings_AndProfiles_NeverShowTheKey()
    {
        var account = TestDb.AiTestAccount with { ApiKey = "sk-secreta-123" };
        var settings = TestDb.AiTestSettings(account);
        var profile = TestDb.AiTestProfile with { Account = account };

        Assert.DoesNotContain("sk-secreta-123", settings.ToString());
        Assert.DoesNotContain("sk-secreta-123", profile.ToString());
        Assert.Contains("key set", settings.ToString());
    }

    [Fact]
    public void Providers_AreChosenByName_AndAnUnknownOneIsNotUsable()
    {
        Assert.True(AiProviders.IsSupported("claude"));
        Assert.False(AiProviders.IsSupported("DeepSeek"));
        Assert.IsType<ClaudeAiClient>(AiProviders.Create(TestDb.AiTestAccount, TimeSpan.FromSeconds(30)));

        var other = TestDb.AiTestAccount with { Provider = "DeepSeek" };
        Assert.False(other.IsUsable);
        var ex = Assert.Throws<AiException>(() => AiProviders.Create(other, TimeSpan.FromSeconds(30)));
        Assert.Equal(AiErrorCode.NotConfigured, ex.Code);
        Assert.Contains("DeepSeek", ex.Message);
        Assert.Empty(TestDb.AiTestSettings(other).Usable);
    }

    [Fact]
    public void Settings_OneAccountPerProvider_TheFirstWithAKey()
    {
        var a = TestDb.AiTestAccount with { ApiKey = null };
        var b = TestDb.AiTestAccount with { ApiKey = "b" };
        var c = TestDb.AiTestAccount with { ApiKey = "c" };

        var settings = TestDb.AiTestSettings(a, b, c);

        Assert.Equal("b", Assert.Single(settings.Usable).ApiKey);
        Assert.Equal("b", settings.AccountOf("CLAUDE")!.ApiKey);
        Assert.False(TestDb.AiTestSettings(a).IsConfigured);
    }

    [Fact]
    public void Settings_Profile_TakesThePrice_AndTheEffortOnlyIfTheModelTakesOne()
    {
        var settings = TestDb.AiTestSettings();

        var known = settings.Profile(TestDb.AiTestAccount, new AiModelInfo("MODELO-1", "Uno", null, true));
        var unknown = settings.Profile(TestDb.AiTestAccount, new AiModelInfo("otro", "Otro", null, false));

        Assert.Equal(("Claude|MODELO-1", "high", 4m, 20m), (known.Key, known.Effort, known.InputUsdPerMTok, known.OutputUsdPerMTok));
        Assert.Equal(((string?)null, false), (unknown.Effort, unknown.HasPrices));
        Assert.Equal(("Claude", "x"), AiProfile.SplitKey(" Claude | x "));
        Assert.Null(AiProfile.SplitKey("sin-proveedor"));
    }

    [Fact]
    public void ResolveAi_Defaults_TheInitialProviderWithoutKey()
    {
        var ai = new AppConfig().ResolveAi();

        var account = Assert.Single(ai.Accounts);
        Assert.Equal(ClaudeAiClient.ProviderName, account.Provider);
        Assert.False(account.HasKey);
        Assert.False(ai.IsConfigured);
        Assert.Equal(("high", 300d, 10m), (ai.Effort, ai.Timeout.TotalSeconds, ai.MonthlyLimitUsd));
    }

    [Fact]
    public void ResolveAi_Trimmed_KnownEffortOnly_PricesNotNegative_AndMinimumTimeout()
    {
        var ai = new AppConfig
        {
            AiProviders = [new AiProviderConfig { Provider = " Claude ", ApiKey = "  clave  ", BaseUrl = " https://otro.example.com " }],
            AiPrices =
            [
                new AiPriceConfig { Model = " m-1 ", InputUsdPerMTok = 4, OutputUsdPerMTok = 20 },
                new AiPriceConfig { Model = "m-2", InputUsdPerMTok = -1, OutputUsdPerMTok = 5 },
                new AiPriceConfig { Model = " " }
            ],
            AiDefaultModel = " m-1 ",
            AiEffort = "MAX",
            AiTimeoutSeconds = 5
        }.ResolveAi();

        Assert.Equal(("Claude", "clave", "https://otro.example.com"), (ai.Accounts[0].Provider, ai.Accounts[0].ApiKey, ai.Accounts[0].BaseUrl));
        Assert.Equal([("m-1", 4m, 20m), ("m-2", 0m, 5m)], ai.Prices.Select(p => (p.Model, p.InputUsdPerMTok, p.OutputUsdPerMTok)));
        Assert.Equal(("m-1", "max", 30d), (ai.DefaultModel, ai.Effort, ai.Timeout.TotalSeconds));
        Assert.Null(new AppConfig { AiEffort = "muchísimo" }.ResolveAi().Effort);
    }
}

// The settings file is next to the test .exe: these tests write it and always delete it.
public class AiSettingsFileTests : IDisposable
{
    private static readonly string ConfigFile = Path.Combine(AppContext.BaseDirectory, "appsettings.json");

    public AiSettingsFileTests() => File.Delete(ConfigFile);

    public void Dispose() => File.Delete(ConfigFile);

    [Fact]
    public void FirstRun_WritesTheProvider_WithoutKey_AndTheListPrices()
    {
        var c = AppConfig.Load();

        var json = File.ReadAllText(ConfigFile);
        Assert.Contains("\"AiProviders\"", json);
        Assert.Contains("\"AiPrices\"", json);
        Assert.Contains("\"claude-opus-5-5\"", json);
        Assert.Contains("\"AiEffort\": \"high\"", json);
        Assert.DoesNotContain("\"AiModels\"", json);
        Assert.DoesNotContain("\"AiApiKey\"", json);
        Assert.False(Assert.Single(c.AiProviders!).ApiKey is { Length: > 0 });
        Assert.Equal((4m, 20m), c.ResolveAi().PriceOf("claude-opus-5-5") is { } p ? (p.InputUsdPerMTok, p.OutputUsdPerMTok) : default);
    }

    [Fact]
    public void KeyOfTheFirstFormat_MovesToTheFirstAccount()
    {
        File.WriteAllText(ConfigFile, """{ "AiApiKey": " clave-vieja " }""");

        var c = AppConfig.Load();

        Assert.Equal("clave-vieja", Assert.Single(c.AiProviders!).ApiKey);
        Assert.True(c.ResolveAi().IsConfigured);
        Assert.DoesNotContain("\"AiApiKey\"", File.ReadAllText(ConfigFile));
    }

    // What versions 1.16 and 1.17 wrote: the models with their keys and prices.
    [Fact]
    public void ModelsOfTheEarlierFormat_MoveToTheProviderAndItsPrices()
    {
        File.WriteAllText(ConfigFile, """
            {
              "AiModels": [
                { "Name": "Claude Opus 5.5", "Provider": "Claude", "Model": "claude-opus-5-5", "ApiKey": "k1", "Effort": "medium", "InputUsdPerMTok": 4, "OutputUsdPerMTok": 20 },
                { "Name": "Barato", "Provider": "Claude", "Model": "mi-modelo", "ApiKey": "k2", "InputUsdPerMTok": 1, "OutputUsdPerMTok": 2 }
              ],
              "AiDefaultModel": "Claude Opus 5.5"
            }
            """);

        var c = AppConfig.Load();

        var account = Assert.Single(c.AiProviders!);
        Assert.Equal(("Claude", "k1"), (account.Provider, account.ApiKey));
        Assert.Equal(("claude-opus-5-5", "medium"), (c.AiDefaultModel, c.AiEffort));
        var ai = c.ResolveAi();
        Assert.Equal(1m, ai.PriceOf("mi-modelo")!.InputUsdPerMTok);
        Assert.NotNull(ai.PriceOf("claude-sonnet-5-5"));
        Assert.Single(ai.Prices, p => p.Model == "claude-opus-5-5");
        Assert.DoesNotContain("\"AiModels\"", File.ReadAllText(ConfigFile));
    }
}

public class InsightsMonthsTests : IDisposable
{
    private readonly TestDb T = new();

    public void Dispose() => T.Dispose();

    [Fact]
    public async Task Months_CoverTheRange_WithPartialMonthsMarked()
    {
        var p = await T.NewProduct("PAÑAL MARCA", description: "XXG x 50", stock: 50, cost: 80, price: 100);
        await T.Sell(p, 2, PaymentType.MercadoPago, date: new DateTime(2026, 9, 20, 10, 0, 0));
        await T.Sell(p, 1, date: new DateTime(2026, 11, 5, 10, 0, 0));

        var r = await T.Insights.BuildAsync(new DateTime(2026, 9, 16), new DateTime(2026, 11, 10));

        Assert.Equal([new DateTime(2026, 9, 1), new DateTime(2026, 10, 1), new DateTime(2026, 11, 1)], r.Months.Select(m => m.Month));
        Assert.Equal([15, 31, 10], r.Months.Select(m => m.Days));
        Assert.Equal([2, 0, 1], r.Months.Select(m => m.Units));
        Assert.Equal(1m, r.Months[0].MercadoPagoShare);
        Assert.Equal(0.2m, r.Months[2].Margin);
        var family = Assert.Single(r.FamilyMonths.Select(f => f.Family).Distinct());
        Assert.Equal("PANAL MARCA", family);
        Assert.Equal([2, 1], r.FamilyMonths.Select(f => f.Units));
    }
}
