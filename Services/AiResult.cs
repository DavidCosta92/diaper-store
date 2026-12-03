using System.Text.Json;
using panialera.Models;

namespace panialera.Services;

// Reads the AI answer (the JSON of AiPrompt.Schema) into findings ready to store. The provider
// enforces the schema, but the answer is still checked: a value outside the lists becomes the
// neutral one, empty items are dropped and the lists are capped.
public sealed record AiResult(string Summary, List<AiFinding> Findings)
{
    public const int MaxRecommendations = 20;
    public const int MaxTrends = 20;
    public const int MaxWarnings = 10;
    public const int MaxActions = 8;

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static AiResult Parse(string text)
    {
        Answer? answer;
        try
        {
            answer = JsonSerializer.Deserialize<Answer>(text, Options);
        }
        catch (JsonException ex)
        {
            throw new AiException(AiErrorCode.InvalidResponse,
                "La IA devolvió una respuesta que no se pudo leer. Quedó guardada en el historial.", ex);
        }

        var summary = Clean(answer?.Summary);
        if (answer == null || summary.Length == 0)
            throw new AiException(AiErrorCode.InvalidResponse,
                "La IA devolvió una respuesta sin resumen. Quedó guardada en el historial.");

        var findings = new List<AiFinding>();

        foreach (var r in (answer.Recommendations ?? []).OfType<Recommendation>().Where(r => Clean(r.Title).Length > 0).Take(MaxRecommendations))
        {
            findings.Add(new AiFinding
            {
                Kind = AiFindingKind.Recommendation,
                Position = findings.Count,
                Category = OneOf(r.Category, AiPrompt.Categories, "Otro"),
                Priority = OneOf(r.Priority, AiPrompt.Priorities, "Media"),
                Title = Clean(r.Title),
                Detail = Clean(r.Detail),
                Evidence = Clean(r.Evidence),
                Action = Clean(r.Action),
                Subject = Clean(r.Subject)
            });
        }

        foreach (var t in (answer.Trends ?? []).OfType<Trend>().Where(t => Clean(t.Metric).Length > 0).Take(MaxTrends))
        {
            findings.Add(new AiFinding
            {
                Kind = AiFindingKind.Trend,
                Position = findings.Count,
                Title = Clean(t.Metric),
                Subject = Clean(t.Subject),
                Direction = OneOf(t.Direction, AiPrompt.Directions, "Sin datos suficientes"),
                Confidence = OneOf(t.Confidence, AiPrompt.Confidences, "Baja"),
                Evidence = Clean(t.Evidence),
                Chart = ChartOf(t.Chart)
            });
        }

        foreach (var w in (answer.DataWarnings ?? []).Select(Clean).Where(w => w.Length > 0).Take(MaxWarnings))
        {
            findings.Add(new AiFinding
            {
                Kind = AiFindingKind.Warning,
                Position = findings.Count,
                Category = "Calidad de datos",
                Title = w
            });
        }

        foreach (var a in (answer.ToApply ?? []).Select(Clean).Where(a => a.Length > 0).Take(MaxActions))
        {
            findings.Add(new AiFinding
            {
                Kind = AiFindingKind.Action,
                Position = findings.Count,
                Title = a
            });
        }

        return new AiResult(summary, findings);
    }

    // "scope|name|metric", or "none" when the AI said no series shows it (or named an invalid one).
    // Null is left for analyses made before the AI chose a series.
    private static string ChartOf(Chart? chart)
    {
        if (chart == null)
            return AiTrendSeries.NoChart;
        var scope = OneOf(chart.Scope, AiPrompt.ChartScopes, "none");
        var name = Clean(chart.Name).Replace("|", "/");
        if (scope == "none" || (scope != "total" && name.Length == 0))
            return AiTrendSeries.NoChart;
        return AiTrendSeries.Key(scope, scope == "total" ? "" : name, OneOf(chart.Metric, AiPrompt.ChartMetrics, "units"));
    }

    private static string Clean(string? s) => (s ?? string.Empty).Trim();

    private static string OneOf(string? value, string[] allowed, string fallback)
    {
        var v = Clean(value);
        return allowed.FirstOrDefault(a => string.Equals(a, v, StringComparison.OrdinalIgnoreCase)) ?? fallback;
    }

    private sealed record Answer(string? Summary, List<Recommendation?>? Recommendations, List<Trend?>? Trends,
        List<string?>? DataWarnings, List<string?>? ToApply);

    private sealed record Recommendation(string? Category, string? Priority, string? Title, string? Detail,
        string? Evidence, string? Action, string? Subject);

    private sealed record Trend(string? Subject, string? Metric, string? Direction, string? Confidence, string? Evidence,
        Chart? Chart);

    private sealed record Chart(string? Scope, string? Name, string? Metric);
}
