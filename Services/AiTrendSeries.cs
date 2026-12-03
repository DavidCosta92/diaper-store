using System.Globalization;
using System.Text.Json;
using panialera.Models;

namespace panialera.Services;

public enum TrendUnit
{
    Units,
    Money,
    Percent
}

// One month of a trend's series. Days = days of that month inside the analyzed period, so a
// partial month (the first or the current one) is shown as such instead of as a drop.
public sealed record TrendPoint(DateTime Month, decimal Value, int Days, int DaysInMonth)
{
    public bool Partial => Days < DaysInMonth;
}

// Name: the family or type of the series (null for the shop's totals); Metric: what it measures.
public sealed record TrendSeries(string? Name, string Metric, TrendUnit Unit, IReadOnlyList<TrendPoint> Points)
{
    public string Title => Name == null ? Metric : $"{Name} · {Metric}";

    public string Format(decimal value) => Unit switch
    {
        TrendUnit.Money => "$" + value.ToString("N0", CultureInfo.CurrentCulture),
        TrendUnit.Percent => value.ToString("0.#", CultureInfo.CurrentCulture) + "%",
        _ => value.ToString("N0", CultureInfo.CurrentCulture) + " u"
    };
}

// The month-by-month numbers sent to the AI (months, typeMonths and familyMonths of the
// payload), read back from the stored InputJson. The trend charts draw these numbers: exactly
// what the AI saw, never values written by the AI.
public sealed class AiTrendData
{
    internal readonly List<(DateTime Month, int Days, Dictionary<string, decimal> Values)> Months = new();
    internal readonly Dictionary<string, (string Name, Dictionary<DateTime, (decimal Units, decimal Revenue)> ByMonth)> Families = new();
    internal readonly Dictionary<string, (string Name, Dictionary<DateTime, (decimal Units, decimal Revenue)> ByMonth)> Types = new();

    public bool HasMonths => Months.Count > 0;

    public static AiTrendData Read(string? inputJson)
    {
        var data = new AiTrendData();
        if (string.IsNullOrWhiteSpace(inputJson))
            return data;
        try
        {
            using var doc = JsonDocument.Parse(inputJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("months", out var months) && months.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in months.EnumerateArray())
                {
                    if (Month(m) is not { } month)
                        continue;
                    var values = new Dictionary<string, decimal>();
                    foreach (var metric in AiPrompt.ChartMetrics)
                        if (m.TryGetProperty(metric, out var v) && v.TryGetDecimal(out var d))
                            values[metric] = d;
                    var days = m.TryGetProperty("daysObserved", out var dObs) && dObs.TryGetInt32(out var di)
                        ? di
                        : DateTime.DaysInMonth(month.Year, month.Month);
                    data.Months.Add((month, days, values));
                }
                data.Months.Sort((a, b) => a.Month.CompareTo(b.Month));
            }
            ReadGroups(root, "familyMonths", "family", data.Families);
            ReadGroups(root, "typeMonths", "type", data.Types);
        }
        catch (JsonException)
        {
            // An unreadable payload simply has no charts.
        }
        return data;
    }

    private static void ReadGroups(JsonElement root, string property, string nameProperty,
        Dictionary<string, (string Name, Dictionary<DateTime, (decimal Units, decimal Revenue)> ByMonth)> target)
    {
        if (!root.TryGetProperty(property, out var rows) || rows.ValueKind != JsonValueKind.Array)
            return;
        foreach (var r in rows.EnumerateArray())
        {
            var name = r.TryGetProperty(nameProperty, out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || Month(r) is not { } month)
                continue;
            var key = AiTrendSeries.NameKey(name);
            if (!target.TryGetValue(key, out var group))
                target[key] = group = (name.Trim(), new Dictionary<DateTime, (decimal, decimal)>());
            group.ByMonth[month] = (Number(r, "units"), Number(r, "revenue"));
        }
    }

    private static DateTime? Month(JsonElement e) =>
        e.TryGetProperty("month", out var m) && DateTime.TryParseExact(m.GetString(), "yyyy-MM",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
            ? month
            : null;

    private static decimal Number(JsonElement e, string property) =>
        e.TryGetProperty(property, out var v) && v.TryGetDecimal(out var d) ? d : 0;
}

// Which series shows a trend and its points. The AI names the series ("scope|name|metric", see
// AiPrompt); analyses made before it did (prompt v1) get one guessed from the trend's subject
// and metric, or none.
public static class AiTrendSeries
{
    private static readonly string[] GroupMetrics = ["units", "revenue"];

    // Stored when the AI said that no month-by-month series shows the trend.
    public const string NoChart = "none";

    public static string Key(string scope, string name, string metric) => $"{scope}|{name}|{metric}";

    public static string NameKey(string name) => ProductClassifier.Normalize(name);

    public static TrendSeries? For(AiFinding trend, AiTrendData data)
    {
        if (trend.Kind != AiFindingKind.Trend || !data.HasMonths || trend.Chart == NoChart)
            return null;
        var spec = Parse(trend.Chart) ?? Guess(trend, data);
        return spec is { } s ? Build(s.Scope, s.Name, s.Metric, data) : null;
    }

    private static (string Scope, string Name, string Metric)? Parse(string? key)
    {
        var parts = key?.Split('|');
        return parts is { Length: 3 } ? (parts[0], parts[1], parts[2]) : null;
    }

    private static (string Scope, string Name, string Metric)? Guess(AiFinding trend, AiTrendData data)
    {
        var metricText = ProductClassifier.Normalize(trend.Title);
        var metric =
            metricText.Contains("MARGEN") ? "marginPct" :
            metricText.Contains("MERCADO PAGO") || metricText.Contains(" MP") || metricText.StartsWith("MP") ? "mercadoPagoPct" :
            metricText.Contains("CLIENTE") ? "salesWithCustomerPct" :
            metricText.Contains("GANANCIA") ? "profit" :
            metricText.Contains("FACTURA") || metricText.Contains("INGRESO") || metricText.Contains("MONTO") || metricText.Contains("PESOS") ? "revenue" :
            "units";

        var subject = NameKey(trend.Subject);
        if (subject.Length > 0 && data.Families.ContainsKey(subject))
            return ("family", subject, GroupMetrics.Contains(metric) ? metric : "units");
        if (subject.Length > 0 && data.Types.ContainsKey(subject))
            return ("type", subject, GroupMetrics.Contains(metric) ? metric : "units");
        if (subject.Length == 0 || metric is "marginPct" or "mercadoPagoPct" or "salesWithCustomerPct"
            || new[] { "TOTAL", "GENERAL", "NEGOCIO", "LOCAL", "VENTAS" }.Any(subject.Contains))
            return ("total", "", metric);
        return null;
    }

    private static TrendSeries? Build(string scope, string name, string metric, AiTrendData data)
    {
        string? seriesName;
        Func<DateTime, decimal> value;
        switch (scope)
        {
            case "total":
                seriesName = null;
                value = month => data.Months.First(m => m.Month == month).Values.GetValueOrDefault(metric);
                break;
            case "family" or "type":
                var groups = scope == "family" ? data.Families : data.Types;
                if (!groups.TryGetValue(NameKey(name), out var group))
                    return null;
                if (!GroupMetrics.Contains(metric))
                    metric = "units";
                seriesName = group.Name;
                value = month => group.ByMonth.TryGetValue(month, out var v) ? (metric == "revenue" ? v.Revenue : v.Units) : 0;
                break;
            default:
                return null;
        }

        var points = data.Months
            .Select(m => new TrendPoint(m.Month, value(m.Month), m.Days, DateTime.DaysInMonth(m.Month.Year, m.Month.Month)))
            .ToList();
        return points.Count < 2 ? null : new TrendSeries(seriesName, MetricTitle(metric), UnitOf(metric), points);
    }

    private static string MetricTitle(string metric) => metric switch
    {
        "revenue" => "Facturación",
        "profit" => "Ganancia",
        "marginPct" => "Margen",
        "mercadoPagoPct" => "% Mercado Pago",
        "salesWithCustomerPct" => "% de ventas con cliente",
        "babyDiaperUnits" => "Pañales de bebé (unidades)",
        "sales" => "Cantidad de ventas",
        _ => "Unidades vendidas"
    };

    private static TrendUnit UnitOf(string metric) => metric switch
    {
        "revenue" or "profit" => TrendUnit.Money,
        "marginPct" or "mercadoPagoPct" or "salesWithCustomerPct" => TrendUnit.Percent,
        _ => TrendUnit.Units
    };
}
