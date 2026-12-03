using panialera.Models;

namespace panialera.Services;

// What the screen and the PDF show of an analysis, computed once: the findings by kind, the
// counts for the summary tiles, the chart series of each trend and the "to apply" sentences.
public sealed class AiAnalysisView
{
    public const int MaxFallbackActions = 5;

    // Lines shown when an analysis opens; the others are added from the legend.
    public const int InitialLines = 3;

    public AiAnalysisView(AiAnalysis analysis)
    {
        Analysis = analysis;
        var ordered = analysis.Findings.OrderBy(f => f.Position).ToList();
        Recommendations = ordered.Where(f => f.Kind == AiFindingKind.Recommendation).ToList();
        Trends = ordered.Where(f => f.Kind == AiFindingKind.Trend).ToList();
        Warnings = ordered.Where(f => f.Kind == AiFindingKind.Warning).ToList();

        var actions = ordered.Where(f => f.Kind == AiFindingKind.Action).Select(f => f.Title).ToList();
        ActionsFromAi = actions.Count > 0;
        // Analyses made before the AI wrote them (prompt v1): the actions of the high-priority
        // recommendations.
        Actions = ActionsFromAi
            ? actions
            : Recommendations.Where(r => r.Priority == "Alta" && !string.IsNullOrWhiteSpace(r.Action))
                .Select(r => r.Action).Take(MaxFallbackActions).ToList();

        var data = AiTrendData.Read(analysis.InputJson);
        Series = Trends.Select(t => AiTrendSeries.For(t, data)).ToList();

        // A color per trend with a chart, in order, while there are colors (8): the color stays
        // with its trend whatever lines are shown.
        var colors = new string?[Trends.Count];
        var next = 0;
        for (var i = 0; i < Trends.Count && next < TrendChartSvg.Colors.Length; i++)
            if (Series[i] != null)
                colors[i] = TrendChartSvg.Colors[next++];
        Colors = colors;
        Charted = Enumerable.Range(0, Trends.Count).Where(i => colors[i] != null).ToList();

        Priorities = AiPrompt.Priorities.Select(p => (p, Recommendations.Count(r => r.Priority == p))).ToList();
        Directions = AiPrompt.Directions.Select(d => (d, Trends.Count(t => t.Direction == d))).Where(x => x.Item2 > 0).ToList();
    }

    public AiAnalysis Analysis { get; }
    public IReadOnlyList<AiFinding> Recommendations { get; }
    public IReadOnlyList<AiFinding> Trends { get; }
    public IReadOnlyList<AiFinding> Warnings { get; }

    // Simple sentences to close the analysis; ActionsFromAi is false when they were taken from
    // the high-priority recommendations.
    public IReadOnlyList<string> Actions { get; }
    public bool ActionsFromAi { get; }

    // Aligned with Trends: the series of each one, or null when it has no chart.
    public IReadOnlyList<TrendSeries?> Series { get; }

    public IReadOnlyList<(string Priority, int Count)> Priorities { get; }
    public IReadOnlyList<(string Direction, int Count)> Directions { get; }

    // Aligned with Trends: the color of each one's line, or null when it has no chart (or there
    // was no color left).
    public IReadOnlyList<string?> Colors { get; }

    // The trends that can be drawn, in order.
    public IReadOnlyList<int> Charted { get; }

    public IReadOnlyList<int> InitialShown => Charted.Take(InitialLines).ToList();

    public int FirstTrendWithChart => Series.ToList().FindIndex(s => s != null);

    // The lines of the given trends, in the trends' order, each with its color and short name.
    public IReadOnlyList<ChartLine> Lines(IEnumerable<int> shown) =>
        shown.Distinct().Where(i => i >= 0 && i < Trends.Count && Colors[i] != null).Order()
            .Select(i => new ChartLine(Series[i]!, Colors[i]!, LineName(Trends[i], Series[i]!)))
            .ToList();

    // What the chart shows when there is more than one line: the common metric, the common unit,
    // or the change relative to each line's start when units or sizes differ too much.
    public static string LinesNote(IReadOnlyList<ChartLine> lines)
    {
        if (TrendChartSvg.IsIndexed(lines))
            return "Cambio relativo: cada línea parte de 100 en su primer mes completo. El valor real se ve al pasar el mouse.";
        var metrics = lines.Select(l => l.Series.Metric).Distinct().ToList();
        if (metrics.Count == 1)
            return metrics[0];
        return lines[0].Series.Unit switch
        {
            TrendUnit.Money => "En pesos",
            TrendUnit.Percent => "En porcentaje",
            _ => "En unidades"
        };
    }

    // The name at the end of a line: the trend's subject, or the series' name.
    public static string LineName(AiFinding trend, TrendSeries series) =>
        trend.Subject.Trim().Length > 0 ? trend.Subject.Trim() : series.Name ?? series.Metric;

    // Title of a trend's chart: its subject and what is drawn, without repeating the name when
    // the series is the subject's own ("DUFFY COTTON: Unidades vendidas").
    public static string ChartCaption(AiFinding trend, TrendSeries series)
    {
        var subject = trend.Subject.Trim();
        if (subject.Length == 0)
            return series.Title;
        var own = series.Name == null || AiTrendSeries.NameKey(series.Name) == AiTrendSeries.NameKey(subject);
        return own ? $"{subject}: {series.Metric}" : $"{subject}: {series.Title}";
    }

    public static string Arrow(string? direction) => direction switch
    {
        "Sube" => "▲",
        "Baja" => "▼",
        "Estable" => "■",
        "Nueva" => "★",
        _ => "·"
    };

    // Plural label of a direction for the tiles ("3 suben").
    public static string DirectionCount(string direction, int count) => direction switch
    {
        "Sube" => count == 1 ? "sube" : "suben",
        "Baja" => count == 1 ? "baja" : "bajan",
        "Estable" => count == 1 ? "estable" : "estables",
        "Nueva" => count == 1 ? "nueva" : "nuevas",
        _ => "sin datos"
    };
}
