using System.Globalization;
using System.Security;
using System.Text;

namespace panialera.Services;

// One line of the trends chart: a trend's series, its color and the short name written at its end.
public sealed record ChartLine(TrendSeries Series, string Color, string Name);

// The trends chart as an SVG, the same for the screen and the PDF: one or more lines over the
// same months, a few gridlines and recessive axes. A partial month (first or current) is drawn
// hollow, with a dashed segment and "parcial" under its name, so it does not read as a drop.
// Each point has a tooltip with its real value.
//
// - One line: its real values, a light wash under it and the value of the last month (and of
//   the highest, if it is another one).
// - Several lines with the same unit (all units, all pesos or all %) and similar sizes: real
//   values on one axis, each line's name at its end.
// - Several lines with different units, or one more than 4 times bigger than another (the shop's
//   total next to a family): never two axes, and no line flattened at the bottom. Each line
//   becomes an index where its first complete month is 100, so rises and drops compare; the
//   tooltip keeps the real value.
public static class TrendChartSvg
{
    // Line colors in a fixed order, Cariñitos violet first; a trend keeps its color while lines
    // are added or removed. Checked with the dataviz palette validator on white: neighbours stay
    // apart for color blindness (ΔE ≥ 9) and for normal vision (ΔE ≥ 19). Aqua, yellow and pink
    // are below 3:1 on white, so every line also carries its name, the tooltips and the table.
    public static readonly string[] Colors =
        ["#875fb4", "#eb6834", "#1baf7a", "#eda100", "#e87ba4", "#008300", "#2a78d6", "#e34948"];

    private const string Grid = "#e5e7eb";
    private const string Reference = "#9ca3af";
    private const string Muted = "#6b7280";
    private const string Ink = "#1f2937";
    private const string Surface = "#ffffff";
    private const int MaxNameLength = 16;

    private static readonly string[] Months = ["ene", "feb", "mar", "abr", "may", "jun", "jul", "ago", "sep", "oct", "nov", "dic"];
    private static readonly string[] MonthNames =
        ["enero", "febrero", "marzo", "abril", "mayo", "junio", "julio", "agosto", "septiembre", "octubre", "noviembre", "diciembre"];

    public static string Render(TrendSeries series, int width = 640, int height = 230) =>
        Render([new ChartLine(series, Colors[0], series.Title)], width, height);

    // A line this many times bigger than another one would flatten it: they go as an index.
    public const decimal MaxScaleRatio = 4;

    // Lines with different units or very different sizes are drawn as an index (first complete
    // month = 100).
    public static bool IsIndexed(IReadOnlyList<ChartLine> lines)
    {
        if (lines.Count < 2)
            return false;
        if (lines.Select(l => l.Series.Unit).Distinct().Count() > 1)
            return true;
        var sizes = lines.Select(l => l.Series.Points.Count == 0 ? 0 : l.Series.Points.Max(p => Math.Abs(p.Value))).ToList();
        return sizes.Min() == 0 ? sizes.Max() > 0 : sizes.Max() / sizes.Min() > MaxScaleRatio;
    }

    public static string Render(IReadOnlyList<ChartLine> lines, int width = 640, int height = 230)
    {
        if (lines.Count == 0)
            return string.Empty;

        var single = lines.Count == 1;
        var indexed = IsIndexed(lines);
        var unit = lines[0].Series.Unit;
        double left = 64, right = single ? 28 : 120, top = 26, bottom = 44;
        var plotW = width - left - right;
        var plotH = height - top - bottom;
        var months = lines[0].Series.Points;
        var n = months.Count;
        var values = lines.Select(l => Plotted(l.Series, indexed)).ToList();

        var all = values.SelectMany(v => v).ToList();
        var max = Math.Max(0, all.Max());
        var min = Math.Min(0, all.Min());
        // Units are whole: their gridlines go in whole steps (1, 2, 5, 10...), never 2.5.
        var step = !indexed && unit == TrendUnit.Units
            ? Math.Max(1, WholeStep((double)(max - min) / 3))
            : NiceStep((double)(max - min) / 3);
        var yTop = step * Math.Ceiling((double)max / step);
        var yBottom = step * Math.Floor((double)min / step);
        if (yTop <= yBottom)
            yTop = yBottom + step;

        double X(int i) => left + plotW * (i + 0.5) / n;
        double Y(decimal v) => top + plotH * (1 - ((double)v - yBottom) / (yTop - yBottom));

        var svg = new StringBuilder();
        svg.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 {width} {height}\" width=\"{width}\" height=\"{height}\" ")
            .Append("role=\"img\" font-family=\"Segoe UI, Arial, sans-serif\" ")
            .Append($"aria-label=\"{Esc(AriaLabel(lines))}\">");
        svg.Append($"<rect width=\"{width}\" height=\"{height}\" fill=\"{Surface}\"/>");

        // Gridlines and Y labels; with an index, a dotted line marks 100 (the starting point).
        for (var v = yBottom; v <= yTop + step / 2; v += step)
        {
            var y = Y((decimal)v);
            svg.Append($"<line x1=\"{F(left)}\" x2=\"{F(width - right)}\" y1=\"{F(y)}\" y2=\"{F(y)}\" stroke=\"{Grid}\" stroke-width=\"1\"/>");
            svg.Append($"<text x=\"{F(left - 8)}\" y=\"{F(y + 4)}\" text-anchor=\"end\" font-size=\"11\" fill=\"{Muted}\">{Esc(Tick((decimal)v, indexed ? null : unit))}</text>");
        }
        if (indexed && yBottom < 100 && 100 < yTop)
            svg.Append($"<line x1=\"{F(left)}\" x2=\"{F(width - right)}\" y1=\"{F(Y(100))}\" y2=\"{F(Y(100))}\" stroke=\"{Reference}\" stroke-width=\"1\" stroke-dasharray=\"2 3\"/>");

        // A single line gets a light wash under it (with several, washes would muddy each other).
        if (single)
        {
            var baseY = Y(Math.Max(0, (decimal)yBottom));
            var area = new StringBuilder($"M{F(X(0))},{F(baseY)}");
            for (var i = 0; i < n; i++)
                area.Append($" L{F(X(i))},{F(Y(values[0][i]))}");
            area.Append($" L{F(X(n - 1))},{F(baseY)} Z");
            svg.Append($"<path d=\"{area}\" fill=\"{lines[0].Color}\" fill-opacity=\"0.10\" stroke=\"none\"/>");
        }

        // The lines (dashed where they reach a partial month), then their points on top.
        for (var l = 0; l < lines.Count; l++)
        {
            var pts = lines[l].Series.Points;
            for (var i = 0; i < n - 1; i++)
            {
                var dashed = pts[i].Partial || pts[i + 1].Partial ? " stroke-dasharray=\"5 4\"" : "";
                svg.Append($"<line x1=\"{F(X(i))}\" y1=\"{F(Y(values[l][i]))}\" x2=\"{F(X(i + 1))}\" y2=\"{F(Y(values[l][i + 1]))}\" " +
                           $"stroke=\"{lines[l].Color}\" stroke-width=\"2\" stroke-linecap=\"round\"{dashed}/>");
            }
        }
        for (var l = 0; l < lines.Count; l++)
        {
            var line = lines[l];
            var pts = line.Series.Points;
            for (var i = 0; i < n; i++)
            {
                var p = pts[i];
                var x = X(i);
                var y = Y(values[l][i]);
                var tip = (single ? "" : line.Name + " · ") +
                          $"{MonthNames[p.Month.Month - 1]} {p.Month.Year}: {line.Series.Format(p.Value)}" +
                          (indexed ? $" (índice {values[l][i].ToString("N0", CultureInfo.CurrentCulture)})" : "") +
                          (p.Partial ? $" (mes parcial: {p.Days} de {p.DaysInMonth} días)" : "");
                svg.Append($"<g class=\"trend-point\"><title>{Esc(tip)}</title>")
                    .Append($"<circle cx=\"{F(x)}\" cy=\"{F(y)}\" r=\"12\" fill=\"transparent\"/>")
                    .Append(p.Partial
                        ? $"<circle cx=\"{F(x)}\" cy=\"{F(y)}\" r=\"4.5\" fill=\"{Surface}\" stroke=\"{line.Color}\" stroke-width=\"2\"/>"
                        : $"<circle cx=\"{F(x)}\" cy=\"{F(y)}\" r=\"4.5\" fill=\"{line.Color}\" stroke=\"{Surface}\" stroke-width=\"2\"/>")
                    .Append("</g>");
            }
        }

        // Month names under the axis.
        for (var i = 0; i < n; i++)
        {
            var p = months[i];
            var label = Months[p.Month.Month - 1] + (i == 0 || p.Month.Month == 1 ? $" {p.Month:yy}" : "");
            svg.Append($"<text x=\"{F(X(i))}\" y=\"{F(height - bottom + 18)}\" text-anchor=\"middle\" font-size=\"11\" fill=\"{Muted}\">{Esc(label)}</text>");
            if (p.Partial)
                svg.Append($"<text x=\"{F(X(i))}\" y=\"{F(height - bottom + 32)}\" text-anchor=\"middle\" font-size=\"10\" fill=\"{Muted}\">parcial</text>");
        }

        if (single)
        {
            // Values: the last month and the highest one, nothing else (the tooltip and the table carry the rest).
            var pts = lines[0].Series.Points;
            var highest = Enumerable.Range(0, n).MaxBy(i => pts[i].Value);
            foreach (var i in new[] { n - 1, highest }.Distinct())
                svg.Append($"<text x=\"{F(X(i))}\" y=\"{F(Y(pts[i].Value) - 10)}\" text-anchor=\"middle\" font-size=\"12\" font-weight=\"600\" fill=\"{Ink}\">{Esc(lines[0].Series.Format(pts[i].Value))}</text>");
        }
        else
        {
            // Each line's name at its end, in ink, pushed apart so they do not overlap.
            var ends = Enumerable.Range(0, lines.Count)
                .Select(l => (Line: l, Y: Y(values[l][n - 1])))
                .OrderBy(e => e.Y)
                .ToList();
            const double gap = 13;
            var placed = new double[ends.Count];
            for (var k = 0; k < ends.Count; k++)
                placed[k] = Math.Max(ends[k].Y, k == 0 ? top : placed[k - 1] + gap);
            var overflow = placed[^1] - (height - bottom);
            if (overflow > 0)
                for (var k = ends.Count - 1; k >= 0; k--)
                    placed[k] = Math.Min(placed[k] - overflow, k == ends.Count - 1 ? height - bottom : placed[k + 1] - gap);
            for (var k = 0; k < ends.Count; k++)
                svg.Append($"<text x=\"{F(X(n - 1) + 10)}\" y=\"{F(placed[k] + 4)}\" font-size=\"11\" fill=\"{Ink}\">{Esc(Short(lines[ends[k].Line].Name))}</text>");
        }

        svg.Append("</svg>");
        return svg.ToString();
    }

    // The value of each point as drawn: real, or as an index where the first complete month
    // that is not zero is 100 (the first non-zero one if every month is partial).
    public static decimal[] Plotted(TrendSeries series, bool indexed)
    {
        var pts = series.Points;
        if (!indexed)
            return pts.Select(p => p.Value).ToArray();
        var basePoint = pts.FirstOrDefault(p => !p.Partial && p.Value != 0) ?? pts.FirstOrDefault(p => p.Value != 0);
        var b = basePoint == null ? 0 : Math.Abs(basePoint.Value);
        return pts.Select(p => b == 0 ? 0 : Math.Round(p.Value / b * 100, 1)).ToArray();
    }

    private static string AriaLabel(IReadOnlyList<ChartLine> lines) =>
        string.Join("; ", lines.Select(l => $"{l.Series.Title}: " +
            string.Join(", ", l.Series.Points.Select(p => $"{MonthNames[p.Month.Month - 1]} {l.Series.Format(p.Value)}"))));

    private static string Short(string name)
    {
        var s = name.Trim();
        return s.Length <= MaxNameLength ? s : s[..(MaxNameLength - 1)].TrimEnd() + "…";
    }

    private static double NiceStep(double raw)
    {
        if (raw <= 0 || double.IsNaN(raw))
            return 1;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var normalized = raw / magnitude;
        var nice = normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 2.5 ? 2.5 : normalized <= 5 ? 5 : 10;
        return Math.Max(nice * magnitude, 1e-9);
    }

    private static double WholeStep(double raw)
    {
        var step = NiceStep(raw);
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(step)));
        return Math.Abs(step / magnitude - 2.5) < 1e-9 ? 5 * magnitude : step;
    }

    // An index (unit null) is a plain number.
    private static string Tick(decimal v, TrendUnit? unit)
    {
        var abs = Math.Abs(v);
        var compact = abs >= 1_000_000 ? (v / 1_000_000m).ToString("0.#", CultureInfo.CurrentCulture) + "M"
            : abs >= 10_000 ? (v / 1_000m).ToString("0.#", CultureInfo.CurrentCulture) + "K"
            : v.ToString("N0", CultureInfo.CurrentCulture);
        return unit switch
        {
            TrendUnit.Money => "$" + compact,
            TrendUnit.Percent => v.ToString("0.#", CultureInfo.CurrentCulture) + "%",
            _ => compact
        };
    }

    // Coordinates always with a dot, whatever the machine's language.
    private static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    private static string Esc(string s) => SecurityElement.Escape(s) ?? string.Empty;
}
