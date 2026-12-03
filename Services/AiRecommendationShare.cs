using System.Globalization;
using panialera.Models;

namespace panialera.Services;

// A whole recommendation of an AI analysis as a message, so the owner can send it to someone and
// talk it over: priority, title, subject, detail, evidence, what to do and which analysis it comes
// from. Plain lines ("\n" on every system), so it reads the same in WhatsApp, a mail or a note.
// The phone app has a copy that must give the same text.
public static class AiRecommendationShare
{
    public static string Text(AiAnalysis analysis, AiFinding f)
    {
        var lines = new List<string>();
        var priority = string.IsNullOrWhiteSpace(f.Priority) ? "" : $" – prioridad {f.Priority.Trim().ToLowerInvariant()}";
        lines.Add("Recomendación del análisis con IA" + priority);
        lines.Add(f.Title.Trim());

        var about = string.Join(" · ", new[] { f.Category, f.Subject }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim()));
        if (about.Length > 0)
            lines.Add(about);

        Paragraph(lines, null, f.Detail);
        Paragraph(lines, "Evidencia", f.Evidence);
        Paragraph(lines, "Qué hacer", f.Action);

        lines.Add("");
        lines.Add($"Análisis del {Date(analysis.StartedAt)}, con las ventas del {Date(analysis.PeriodFrom)} al {Date(analysis.PeriodTo)}.");
        return string.Join("\n", lines);
    }

    // A blank line and the text, when there is text.
    private static void Paragraph(List<string> lines, string? label, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;
        lines.Add("");
        lines.Add(label == null ? text.Trim() : $"{label}: {text.Trim()}");
    }

    private static string Date(DateTime d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
}
