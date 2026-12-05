using panialera.Models;
using panialera.Services;

namespace panialera.Tests.Services;

// The text a recommendation is shared with. The phone app has a copy with the same expected text.
public class AiRecommendationShareTests
{
    private static readonly AiAnalysis Analysis = new()
    {
        StartedAt = new DateTime(2026, 11, 23, 18, 40, 0),
        PeriodFrom = new DateTime(2026, 8, 1),
        PeriodTo = new DateTime(2026, 11, 22)
    };

    [Fact]
    public void Text_HasTheWholeRecommendation_AndWhichAnalysisItComesFrom()
    {
        var f = new AiFinding
        {
            Kind = AiFindingKind.Recommendation,
            Priority = "Alta",
            Title = "Reponer PAÑAL MARCA",
            Category = "Faltantes",
            Subject = "PAÑAL MARCA",
            Detail = "Se vende todos los días y queda poco.",
            Evidence = "12 unidades en 60 días, stock 1",
            Action = "Pedir 10 unidades esta semana."
        };

        Assert.Equal(
            "Recomendación del análisis con IA – prioridad alta\n" +
            "Reponer PAÑAL MARCA\n" +
            "Faltantes · PAÑAL MARCA\n" +
            "\n" +
            "Se vende todos los días y queda poco.\n" +
            "\n" +
            "Evidencia: 12 unidades en 60 días, stock 1\n" +
            "\n" +
            "Qué hacer: Pedir 10 unidades esta semana.\n" +
            "\n" +
            "Análisis del 23/11/2026, con las ventas del 01/08/2026 al 22/11/2026.",
            AiRecommendationShare.Text(Analysis, f));
    }

    [Fact]
    public void Text_LeavesOutWhatTheRecommendationDoesNotHave()
    {
        var f = new AiFinding
        {
            Kind = AiFindingKind.Recommendation,
            Priority = "",
            Title = " Revisar precios ",
            Category = "Precios y márgenes",
            Subject = "  ",
            Detail = "Margen bajo.",
            Evidence = "",
            Action = "   "
        };

        Assert.Equal(
            "Recomendación del análisis con IA\n" +
            "Revisar precios\n" +
            "Precios y márgenes\n" +
            "\n" +
            "Margen bajo.\n" +
            "\n" +
            "Análisis del 23/11/2026, con las ventas del 01/08/2026 al 22/11/2026.",
            AiRecommendationShare.Text(Analysis, f));
    }
}
