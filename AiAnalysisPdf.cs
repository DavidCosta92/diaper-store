using panialera.Models;
using panialera.Services;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Color = QuestPDF.Infrastructure.Color;

namespace panialera;

// PDF of an AI analysis, to print or share: summary, tiles, recommendations, trends with
// their charts, data to improve and, at the end, what to apply. Saved to Documents\Cariñitos
// and opened, like the stock count PDF and the CSV files.
public static class AiAnalysisPdf
{
    private static readonly Color Border = Color.FromHex("#d1d5db");
    private static readonly Color Soft = Color.FromHex("#f3f4f6");
    private static readonly Color Muted = Color.FromHex("#6b7280");
    private static readonly Color Purple = Color.FromHex("#875fb4");
    private static readonly Color ApplyBackground = Color.FromHex("#f3edf9");

    public static string Export(AiAnalysis analysis)
    {
        var path = CsvExporter.NewFilePath($"analisis-ia-{analysis.Id}", "pdf");
        Generate(analysis, path);
        CsvExporter.Open(path);
        return path;
    }

    // Writes the PDF to the given path without opening it.
    public static void Generate(AiAnalysis analysis, string path) => Build(analysis).GeneratePdf(path);

    // The document, without writing it anywhere (the tests also render it as images).
    public static IDocument Build(AiAnalysis analysis)
    {
        var view = new AiAnalysisView(analysis);
        var a = analysis;

        // The text comes from the AI and may bring characters the PDF fonts do not have (an
        // emoji, an arrow): they are drawn blank instead of failing the whole PDF.
        QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;

        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(1.4f, Unit.Centimetre);
            page.DefaultTextStyle(t => t.FontSize(9.5f));

            page.Header().PaddingBottom(8).Column(col =>
            {
                col.Item().Text("Cariñitos — Análisis con IA").FontSize(16).Bold();
                col.Item().Text($"Análisis del {a.StartedAt:dd/MM/yyyy HH:mm} · Período {a.PeriodFrom:dd/MM/yyyy} al {a.PeriodTo:dd/MM/yyyy}")
                    .FontColor(Muted);
                col.Item().Text($"Modelo: {a.AnsweredBy ?? a.Model} ({a.Provider}) · Costo estimado US$ {AiAnalysisService.Usd(a.CostUsd)}" +
                                (string.IsNullOrWhiteSpace(a.UserName) ? "" : $" · Pedido por {a.UserName}"))
                    .FontColor(Muted);
            });

            page.Content().Column(col =>
            {
                col.Spacing(10);

                if (a.Status != AiAnalysisStatus.Succeeded)
                {
                    col.Item().Text($"Este análisis no terminó: {a.ErrorMessage}").Bold();
                    return;
                }

                col.Item().Text(a.Summary ?? string.Empty).FontSize(11);

                // Tiles: recommendations by priority, trends by direction, things to apply.
                col.Item().Row(row =>
                {
                    row.Spacing(8);
                    Tile(row.RelativeItem(), "Recomendaciones", view.Recommendations.Count.ToString(),
                        string.Join(" · ", view.Priorities.Select(p => $"{p.Count} {p.Priority.ToLowerInvariant()}")));
                    Tile(row.RelativeItem(), "Tendencias", view.Trends.Count.ToString(),
                        string.Join(" · ", view.Directions.Select(d => $"{d.Count} {AiAnalysisView.DirectionCount(d.Direction, d.Count)}")));
                    Tile(row.RelativeItem(), "Para aplicar", view.Actions.Count.ToString(), "al final del informe");
                });

                if (view.Recommendations.Count > 0)
                {
                    col.Item().PaddingTop(4).Text("Recomendaciones").FontSize(13).Bold();
                    foreach (var r in view.Recommendations)
                    {
                        col.Item().BorderLeft(3).BorderColor(PriorityColor(r.Priority)).PaddingLeft(8).Column(c =>
                        {
                            c.Item().Text(t =>
                            {
                                t.Span($"Prioridad {r.Priority}").Bold();
                                t.Span($" · {r.Category}").FontColor(Muted);
                                if (!string.IsNullOrWhiteSpace(r.Subject))
                                    t.Span($" · {r.Subject}").FontColor(Muted);
                                if (r.Feedback != AiFindingFeedback.None)
                                    t.Span($" · Opinión: {r.Feedback.DisplayName()}").FontColor(Muted);
                            });
                            c.Item().Text(r.Title).FontSize(11).Bold();
                            if (!string.IsNullOrWhiteSpace(r.Detail))
                                c.Item().Text(r.Detail);
                            if (!string.IsNullOrWhiteSpace(r.Evidence))
                                c.Item().Text(t => { t.Span("Evidencia: ").Bold(); t.Span(r.Evidence); });
                            if (!string.IsNullOrWhiteSpace(r.Action))
                                c.Item().Text(t => { t.Span("Qué hacer: ").Bold(); t.Span(r.Action); });
                            // The owner's follow-up notes, oldest first.
                            foreach (var n in r.Notes)
                                c.Item().Text(t =>
                                {
                                    t.Span($"Seguimiento del {n.CreatedAt:dd/MM/yyyy}: ").Bold().FontColor(Muted);
                                    t.Span(n.Text);
                                });
                        });
                    }
                }

                if (view.Trends.Count > 0)
                {
                    col.Item().PaddingTop(4).Text("Tendencias").FontSize(13).Bold();
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(2.2f);
                            c.RelativeColumn(2.2f);
                            c.RelativeColumn(1.3f);
                            c.RelativeColumn(1);
                            c.RelativeColumn(4);
                        });
                        table.Header(h =>
                        {
                            foreach (var title in new[] { "Qué", "Métrica", "Dirección", "Confianza", "Evidencia" })
                                h.Cell().Background(Soft).BorderBottom(1).BorderColor(Border).Padding(3).Text(title).Bold();
                        });
                        foreach (var t in view.Trends)
                        {
                            table.Cell().BorderBottom(0.5f).BorderColor(Border).Padding(3).Text(t.Subject);
                            table.Cell().BorderBottom(0.5f).BorderColor(Border).Padding(3).Text(t.Title);
                            table.Cell().BorderBottom(0.5f).BorderColor(Border).Padding(3).Text(t.Direction ?? "");
                            table.Cell().BorderBottom(0.5f).BorderColor(Border).Padding(3).Text(t.Confidence ?? "");
                            table.Cell().BorderBottom(0.5f).BorderColor(Border).Padding(3).Text(t.Evidence).FontSize(8.5f);
                        }
                    });

                    for (var i = 0; i < view.Trends.Count; i++)
                    {
                        if (view.Series[i] is not { } series)
                            continue;
                        var trend = view.Trends[i];
                        col.Item().ShowEntire().Column(c =>
                        {
                            c.Item().Text($"{AiAnalysisView.ChartCaption(trend, series)} ({trend.Direction?.ToLowerInvariant()})").Bold();
                            c.Item().Height(150).Svg(TrendChartSvg.Render(series, 640, 230));
                        });
                    }
                }

                if (view.Warnings.Count > 0)
                {
                    col.Item().PaddingTop(4).Text("Datos para mejorar").FontSize(13).Bold();
                    foreach (var w in view.Warnings)
                        col.Item().Text($"• {w.Title}");
                }

                if (view.Actions.Count > 0)
                {
                    col.Item().PaddingTop(6).ShowEntire().Background(ApplyBackground).Border(1).BorderColor(Purple).Padding(10).Column(c =>
                    {
                        c.Spacing(4);
                        c.Item().Text("Lo más importante para aplicar").FontSize(13).Bold();
                        for (var i = 0; i < view.Actions.Count; i++)
                            c.Item().Text($"{i + 1}. {view.Actions[i]}").FontSize(10.5f);
                        if (!view.ActionsFromAi)
                            c.Item().Text("Armado con las recomendaciones de prioridad Alta.").FontSize(8).FontColor(Muted);
                    });
                }
            });

            page.Footer().Row(row =>
            {
                row.RelativeItem().Text("La IA interpreta los números que calcula la app y puede equivocarse: revisá la evidencia antes de actuar.")
                    .FontSize(7.5f).FontColor(Muted);
                row.ConstantItem(60).AlignRight().Text(t =>
                {
                    t.DefaultTextStyle(s => s.FontSize(7.5f).FontColor(Muted));
                    t.CurrentPageNumber();
                    t.Span(" / ");
                    t.TotalPages();
                });
            });
        }));
    }

    private static void Tile(IContainer container, string label, string value, string note) =>
        container.Background(Soft).Padding(8).Column(c =>
        {
            c.Item().Text(label).FontSize(8.5f).FontColor(Muted);
            c.Item().Text(value).FontSize(18).Bold();
            c.Item().Text(note).FontSize(8.5f).FontColor(Muted);
        });

    private static Color PriorityColor(string priority) => priority switch
    {
        "Alta" => Color.FromHex("#c85a52"),
        "Baja" => Color.FromHex("#26938d"),
        _ => Color.FromHex("#c78f1c")
    };
}
