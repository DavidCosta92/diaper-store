using System.Globalization;
using System.Text.RegularExpressions;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.Services;

// The month-by-month numbers of a payload, as stored with an analysis.
internal static class TrendPayload
{
    public static string Json() => AiPayload.Serialize(new InsightsReport
    {
        From = new DateTime(2026, 9, 16),
        To = new DateTime(2026, 11, 10),
        Months =
        [
            new InsightMonthRow { Month = new DateTime(2026, 9, 1), Days = 15, Sales = 8, Units = 10, Revenue = 1000m, Profit = 250m },
            new InsightMonthRow { Month = new DateTime(2026, 10, 1), Days = 31, Sales = 15, Units = 20, Revenue = 2500m, Profit = 600m },
            new InsightMonthRow { Month = new DateTime(2026, 11, 1), Days = 10, Sales = 5, Units = 7, Revenue = 900m, Profit = 200m }
        ],
        FamilyMonths =
        [
            new FamilyMonthRow { Family = "DUFFY COTTON", Type = "Pañal bebé", Month = new DateTime(2026, 9, 1), Units = 3, Revenue = 300m },
            new FamilyMonthRow { Family = "DUFFY COTTON", Type = "Pañal bebé", Month = new DateTime(2026, 11, 1), Units = 5, Revenue = 550m }
        ],
        TypeMonths =
        [
            new TypeMonthRow { Type = "Pañal bebé", Month = new DateTime(2026, 9, 1), Units = 4, Revenue = 400m },
            new TypeMonthRow { Type = "Pañal bebé", Month = new DateTime(2026, 10, 1), Units = 9, Revenue = 950m },
            new TypeMonthRow { Type = "Pañal bebé", Month = new DateTime(2026, 11, 1), Units = 6, Revenue = 610m }
        ]
    }, null, new DateTime(2026, 11, 10));

    public static AiFinding Trend(string? chart, string subject = "", string metric = "Unidades", string direction = "Sube") => new()
    {
        Kind = AiFindingKind.Trend,
        Chart = chart,
        Subject = subject,
        Title = metric,
        Direction = direction,
        Confidence = "Media"
    };
}

public class AiTrendSeriesTests
{
    private static TrendSeries? Series(AiFinding trend) => AiTrendSeries.For(trend, AiTrendData.Read(TrendPayload.Json()));

    [Fact]
    public void Payload_SendsUnitsAndRevenueByTypeAndMonth()
    {
        Assert.Contains("\"typeMonths\":[{\"type\":\"Pañal bebé\",\"month\":\"2026-09\",\"units\":4,\"revenue\":400}", TrendPayload.Json());
    }

    [Fact]
    public void Total_UsesTheMonths_AndMarksPartialOnes()
    {
        var s = Series(TrendPayload.Trend("total||units"))!;

        Assert.Equal(("Unidades vendidas", TrendUnit.Units), (s.Title, s.Unit));
        Assert.Equal([10m, 20m, 7m], s.Points.Select(p => p.Value));
        Assert.Equal([true, false, true], s.Points.Select(p => p.Partial));
        Assert.Equal((15, 30), (s.Points[0].Days, s.Points[0].DaysInMonth));
    }

    [Fact]
    public void Family_MonthWithoutSalesIsZero_AndNamesMatchWithoutCaseOrAccents()
    {
        var s = Series(TrendPayload.Trend("family|duffy cotton|revenue"))!;

        Assert.Equal([300m, 0m, 550m], s.Points.Select(p => p.Value));
        Assert.Equal(("DUFFY COTTON · Facturación", TrendUnit.Money), (s.Title, s.Unit));
        Assert.Equal([4m, 9m, 6m], Series(TrendPayload.Trend("type|PANAL BEBE|units"))!.Points.Select(p => p.Value));
    }

    [Fact]
    public void Group_OnlyUnitsOrRevenue_AndUnknownNamesHaveNoChart()
    {
        Assert.Equal("Pañal bebé · Unidades vendidas", Series(TrendPayload.Trend("type|Pañal bebé|marginPct"))!.Title);
        Assert.Null(Series(TrendPayload.Trend("family|NO EXISTE|units")));
        Assert.Null(Series(TrendPayload.Trend("raro|x|units")));
    }

    [Fact]
    public void BeforeTheAiChose_TheSeriesIsGuessedFromSubjectAndMetric()
    {
        Assert.Equal([3m, 0m, 5m], Series(TrendPayload.Trend(null, "Duffy Cotton", "Unidades por mes"))!.Points.Select(p => p.Value));
        var margin = Series(TrendPayload.Trend(null, "", "Margen bruto"))!;
        Assert.Equal((TrendUnit.Percent, 25m), (margin.Unit, margin.Points[0].Value));
        Assert.Null(Series(TrendPayload.Trend(null, "Juguetes raros", "Unidades")));
    }

    [Fact]
    public void TheAiSaidNone_NoGuessing()
    {
        Assert.Null(Series(TrendPayload.Trend(AiTrendSeries.NoChart, "", "Margen")));
    }

    [Fact]
    public void OneMonthOrNoMonths_NoChart()
    {
        var oneMonth = AiPayload.Serialize(new InsightsReport
        {
            Months = [new InsightMonthRow { Month = new DateTime(2026, 11, 1), Days = 10, Units = 3 }]
        }, null, DateTime.Now);

        Assert.Null(AiTrendSeries.For(TrendPayload.Trend("total||units"), AiTrendData.Read(oneMonth)));
        Assert.Null(AiTrendSeries.For(TrendPayload.Trend("total||units"), AiTrendData.Read("no es json")));
    }
}

public class TrendChartSvgTests
{
    private static TrendSeries Series(params decimal[] values) => new(null, "Unidades vendidas", TrendUnit.Units,
        values.Select((v, i) => new TrendPoint(new DateTime(2026, 9, 1).AddMonths(i), v, i == values.Length - 1 ? 10 : 30, 30)).ToList());

    [Fact]
    public void Render_OnePointPerMonth_PartialMonthMarked_LastValueLabeled()
    {
        var svg = TrendChartSvg.Render(Series(10, 20, 7));

        Assert.StartsWith("<svg", svg);
        Assert.Equal(3, Regex.Matches(svg, "class=\"trend-point\"").Count);
        Assert.Contains(">parcial<", svg);
        Assert.Contains("stroke-dasharray", svg);
        Assert.Contains(">7 u<", svg);
        Assert.Contains(">20 u<", svg); // the highest
        Assert.Contains("noviembre 2026: 7 u (mes parcial: 10 de 30 días)", svg);
    }

    private static TrendSeries Percent(params decimal[] values) => new(null, "Margen", TrendUnit.Percent,
        values.Select((v, i) => new TrendPoint(new DateTime(2026, 9, 1).AddMonths(i), v, i == 0 ? 15 : 30, 30)).ToList());

    [Fact]
    public void Render_SeveralLinesSameUnit_RealValuesOneAxis_NameAtTheEndOfEach()
    {
        var svg = TrendChartSvg.Render([
            new ChartLine(Series(10, 20, 7), TrendChartSvg.Colors[0], "Pañal bebé"),
            new ChartLine(Series(3, 4, 5), TrendChartSvg.Colors[1], "UNA FAMILIA CON NOMBRE LARGO")
        ]);

        Assert.False(TrendChartSvg.IsIndexed([new ChartLine(Series(1), "#000", "a"), new ChartLine(Series(2), "#000", "b")]));
        Assert.Equal(6, Regex.Matches(svg, "class=\"trend-point\"").Count);
        Assert.Contains($"stroke=\"{TrendChartSvg.Colors[1]}\"", svg);
        Assert.Contains(">Pañal bebé<", svg);
        Assert.Contains(">UNA FAMILIA CON…<", svg); // short name at the line's end
        Assert.Contains("UNA FAMILIA CON NOMBRE LARGO · octubre 2026: 4 u", svg);
        Assert.DoesNotContain("fill-opacity", svg); // no wash with several lines
        Assert.DoesNotContain("índice", svg);
    }

    [Fact]
    public void Render_DifferentUnits_EachLineAsAnIndexOfItsFirstCompleteMonth()
    {
        var units = Series(10, 20, 7);
        var margin = Percent(50, 40, 60); // first month partial: the base is October (40)

        Assert.Equal([100m, 200m, 70m], TrendChartSvg.Plotted(units, indexed: true));
        Assert.Equal([125m, 100m, 150m], TrendChartSvg.Plotted(margin, indexed: true));
        Assert.Equal([0m, 0m], TrendChartSvg.Plotted(Series(0, 0), indexed: true));

        var svg = TrendChartSvg.Render([new ChartLine(units, TrendChartSvg.Colors[0], "Unidades"), new ChartLine(margin, TrendChartSvg.Colors[1], "Margen")]);

        Assert.Contains("Margen · noviembre 2026: 60% (índice 150)", svg);
        Assert.Contains("stroke-dasharray=\"2 3\"", svg); // the line at 100
        Assert.DoesNotContain(">$", svg);
        Assert.DoesNotContain("%<", svg); // the axis is an index, not a percentage
    }

    [Fact]
    public void Render_SameUnitButVeryDifferentSizes_AlsoAnIndex_SoNoLineIsFlat()
    {
        var total = new ChartLine(Series(60, 70, 80), TrendChartSvg.Colors[0], "Total");
        var family = new ChartLine(Series(5, 6, 7), TrendChartSvg.Colors[1], "Familia");
        var empty = new ChartLine(Series(0, 0, 0), TrendChartSvg.Colors[2], "Sin ventas");

        Assert.True(TrendChartSvg.IsIndexed([total, family]));       // 80 / 7 > 4
        Assert.False(TrendChartSvg.IsIndexed([family, family]));
        Assert.True(TrendChartSvg.IsIndexed([family, empty]));
        Assert.False(TrendChartSvg.IsIndexed([total]));
        Assert.Contains("(índice", TrendChartSvg.Render([total, family]));
        Assert.StartsWith("Cambio relativo", AiAnalysisView.LinesNote([total, family]));
    }

    [Fact]
    public void View_ColorsFollowTheTrend_AndTheFirstThreeStartShown()
    {
        var trends = Enumerable.Range(0, 11)
            .Select(i => TrendPayload.Trend(i == 1 ? "none" : "type|Pañal bebé|units", $"T{i}"))
            .ToList();
        for (var i = 0; i < trends.Count; i++)
            trends[i].Position = i;
        var view = new AiAnalysisView(new AiAnalysis { InputJson = TrendPayload.Json(), Findings = trends });

        Assert.Null(view.Colors[1]);
        Assert.Equal(TrendChartSvg.Colors[0], view.Colors[0]);
        Assert.Equal(TrendChartSvg.Colors[1], view.Colors[2]);
        Assert.Equal(8, view.Charted.Count); // 10 with a series, colors for 8
        Assert.Null(view.Colors[10]);
        Assert.Equal([0, 2, 3], view.InitialShown);
        var lines = view.Lines([3, 0, 1, 3]);
        Assert.Equal(["T0", "T3"], lines.Select(l => l.Name));
        Assert.Equal(TrendChartSvg.Colors[2], lines[1].Color);
    }

    [Fact]
    public void LinesNote_SaysWhatIsCompared()
    {
        var units = new ChartLine(Series(1, 2), "#000", "a");
        var revenue = new ChartLine(new TrendSeries(null, "Facturación", TrendUnit.Money, Series(1, 2).Points), "#000", "b");
        var otherRevenue = new ChartLine(new TrendSeries(null, "Ganancia", TrendUnit.Money, Series(1, 2).Points), "#000", "c");

        Assert.Equal("Unidades vendidas", AiAnalysisView.LinesNote([units, units]));
        Assert.Equal("En pesos", AiAnalysisView.LinesNote([revenue, otherRevenue]));
        Assert.StartsWith("Cambio relativo", AiAnalysisView.LinesNote([units, revenue]));
    }

    [Fact]
    public void Render_SmallUnits_WholeGridSteps()
    {
        var svg = TrendChartSvg.Render(Series(0, 7, 6, 4, 2));

        Assert.Contains(">5<", svg);
        Assert.DoesNotContain(">3<", svg); // 2.5 rounded would read as 3
    }

    [Fact]
    public void Caption_DoesNotRepeatTheSubject()
    {
        var family = new TrendSeries("DUFFY COTTON", "Unidades vendidas", TrendUnit.Units, []);

        Assert.Equal("Duffy Cotton: Unidades vendidas", AiAnalysisView.ChartCaption(TrendPayload.Trend(null, "Duffy Cotton"), family));
        Assert.Equal("Pañales: DUFFY COTTON · Unidades vendidas", AiAnalysisView.ChartCaption(TrendPayload.Trend(null, "Pañales"), family));
        Assert.Equal("Margen", AiAnalysisView.ChartCaption(TrendPayload.Trend(null, ""), new TrendSeries(null, "Margen", TrendUnit.Percent, [])));
    }

    [Fact]
    public void Render_AllZeros_NoBrokenNumbers()
    {
        var svg = TrendChartSvg.Render(Series(0, 0, 0));

        Assert.DoesNotContain("NaN", svg);
        Assert.DoesNotContain("Infinity", svg);
    }

    [Fact]
    public void Render_CoordinatesWithADot_InAnyLanguage()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("es-AR");
            var svg = TrendChartSvg.Render(new TrendSeries(null, "Margen", TrendUnit.Percent,
            [
                new TrendPoint(new DateTime(2026, 9, 1), 25.5m, 30, 30),
                new TrendPoint(new DateTime(2026, 10, 1), 24.25m, 31, 31)
            ]));

            Assert.DoesNotMatch("(cx|cy|x1|y1|x|y)=\"\\d+,\\d", svg);
            Assert.Contains(">24,3%<", svg); // the labels do follow the language
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void Render_EscapesNames()
    {
        var svg = TrendChartSvg.Render(new TrendSeries("A & B <x>", "Unidades", TrendUnit.Units,
            [new TrendPoint(new DateTime(2026, 9, 1), 1, 30, 30), new TrendPoint(new DateTime(2026, 10, 1), 2, 31, 31)]));

        Assert.Contains("A &amp; B &lt;x&gt;", svg);
    }
}

public class AiAnalysisViewAndPdfTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "carinitos-tests", Guid.NewGuid().ToString("N"));

    public AiAnalysisViewAndPdfTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private static AiAnalysis Analysis(bool withActions = true)
    {
        var findings = new List<AiFinding>
        {
            new() { Kind = AiFindingKind.Recommendation, Priority = "Alta", Category = "Faltantes", Title = "Reponer", Action = "Pedí 10 pañales.", Subject = "DUFFY COTTON" },
            new() { Kind = AiFindingKind.Recommendation, Priority = "Media", Category = "Precios y márgenes", Title = "Subir precio", Action = "Subí 5%.", Feedback = AiFindingFeedback.Done },
            TrendPayload.Trend("type|Pañal bebé|units", "Pañal bebé"),
            TrendPayload.Trend("none", "Clientes", "% con cliente", "Estable"),
            new() { Kind = AiFindingKind.Warning, Title = "Costo $0 en juguetes." }
        };
        if (withActions)
            findings.Add(new AiFinding { Kind = AiFindingKind.Action, Title = "Pedí 10 DUFFY COTTON esta semana." });
        for (var i = 0; i < findings.Count; i++)
            findings[i].Position = i;

        return new AiAnalysis
        {
            Id = 7,
            StartedAt = new DateTime(2026, 11, 23, 20, 0, 0),
            PeriodFrom = new DateTime(2026, 9, 16),
            PeriodTo = new DateTime(2026, 11, 10),
            Status = AiAnalysisStatus.Succeeded,
            Provider = "Claude",
            Model = "modelo-1",
            CostUsd = 0.21m,
            Summary = "Se venden sobre todo pañales de bebé, con ñ y acentos.",
            InputJson = TrendPayload.Json(),
            Findings = findings
        };
    }

    [Fact]
    public void View_CountsAndChartsAndActionsFromTheAi()
    {
        var view = new AiAnalysisView(Analysis());

        Assert.Equal([("Alta", 1), ("Media", 1), ("Baja", 0)], view.Priorities);
        Assert.Equal([("Sube", 1), ("Estable", 1)], view.Directions);
        Assert.NotNull(view.Series[0]);
        Assert.Null(view.Series[1]);
        Assert.Equal(0, view.FirstTrendWithChart);
        Assert.True(view.ActionsFromAi);
        Assert.Equal(["Pedí 10 DUFFY COTTON esta semana."], view.Actions);
    }

    [Fact]
    public void View_OlderAnalysis_ActionsOfTheHighPriorityRecommendations()
    {
        var view = new AiAnalysisView(Analysis(withActions: false));

        Assert.False(view.ActionsFromAi);
        Assert.Equal(["Pedí 10 pañales."], view.Actions);
    }

    private byte[] Pdf(AiAnalysis a)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.pdf");
        AiAnalysisPdf.Generate(a, path);
        return File.ReadAllBytes(path);
    }

    private static void IsPdf(byte[] bytes) => Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes[..4]));

    [Fact]
    public void Pdf_WithChartsAndToApply()
    {
        IsPdf(Pdf(Analysis()));
    }

    [Fact]
    public void Pdf_OlderAnalysis_AndAFailedOne()
    {
        IsPdf(Pdf(Analysis(withActions: false)));
        IsPdf(Pdf(new AiAnalysis { Id = 8, Status = AiAnalysisStatus.Failed, ErrorMessage = "Sin conexión.", Provider = "Claude", Model = "m" }));
    }

    // The AI may write characters the PDF fonts lack (arrows, emoji): they are drawn blank
    // instead of failing the whole export.
    [Fact]
    public void Pdf_TextWithCharactersTheFontsLack()
    {
        var a = Analysis();
        a.Summary = "Ventas ▲ ■ ★ → 📈 en noviembre.";
        a.Findings[0].Title = "Reponer ▲ ya";

        IsPdf(Pdf(a));
    }
}

public class AiResultChartTests
{
    private static AiFinding Trend(string chartJson) => AiResult.Parse($$"""
        {"summary":"s","recommendations":[],"dataWarnings":[],"toApply":[],
         "trends":[{"subject":"x","metric":"m","direction":"Sube","confidence":"Alta","evidence":"","chart":{{chartJson}}}]}
        """).Findings.Single();

    [Fact]
    public void Chart_IsStoredAsScopeNameMetric_AndInvalidOnesAreDropped()
    {
        Assert.Equal("total||revenue", Trend("""{"scope":"total","name":"ignorado","metric":"revenue"}""").Chart);
        Assert.Equal("family|DUFFY/COTTON|units", Trend("""{"scope":"family","name":" DUFFY|COTTON ","metric":"raro"}""").Chart);
        Assert.Equal("none", Trend("""{"scope":"family","name":"","metric":"units"}""").Chart);
        Assert.Equal("none", Trend("""{"scope":"otro","name":"x","metric":"units"}""").Chart);
        Assert.Equal("none", Trend("null").Chart);
    }

    [Fact]
    public void ToApply_TrimmedCappedAndWithoutEmptyOnes()
    {
        var items = string.Join(",", Enumerable.Range(1, 12).Select(i => $"\" Acción {i} \""));

        var result = AiResult.Parse($$"""{"summary":"s","recommendations":[],"trends":[],"dataWarnings":[],"toApply":["", {{items}}]}""");

        var actions = result.Findings.Where(f => f.Kind == AiFindingKind.Action).Select(f => f.Title).ToList();
        Assert.Equal(AiResult.MaxActions, actions.Count);
        Assert.Equal("Acción 1", actions[0]);
    }
}
