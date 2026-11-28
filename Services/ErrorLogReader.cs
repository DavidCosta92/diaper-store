using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace panialera.Services;

// One error from the log files.
public sealed record ErrorLogEntry(DateTime Time, string Message, string Detail)
{
    public string FirstLine => Detail.Length == 0 ? Message : Detail.Split('\n', 2)[0].Trim();
}

// Reads the ERROR lines of the log files (logs\log-yyyyMMdd.txt, written by Logger) so they can be
// seen and sent by WhatsApp. INFO lines are left out.
public static partial class ErrorLogReader
{
    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3}) \[(\w+)\] (.*)$")]
    private static partial Regex EntryStart();

    // Newest first, from the newest files, up to max entries.
    public static List<ErrorLogEntry> Read(string logDir, int max = 200)
    {
        var result = new List<ErrorLogEntry>();
        try
        {
            if (!Directory.Exists(logDir))
                return result;
            foreach (var file in Directory.GetFiles(logDir, "log-*.txt").OrderByDescending(f => f))
            {
                string text;
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    text = reader.ReadToEnd();

                var entries = Parse(text);
                entries.Reverse();
                result.AddRange(entries);
                if (result.Count >= max)
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A locked or missing file: show what could be read.
        }
        return result.Take(max).ToList();
    }

    // ERROR entries of one file, oldest first. An entry runs until the next line with a timestamp.
    public static List<ErrorLogEntry> Parse(string text)
    {
        var entries = new List<ErrorLogEntry>();
        DateTime time = default;
        string? message = null;
        var isError = false;
        var detail = new StringBuilder();

        void Flush()
        {
            if (isError && message != null)
                entries.Add(new ErrorLogEntry(time, message, detail.ToString().Trim()));
            detail.Clear();
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var m = EntryStart().Match(line);
            if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd HH:mm:ss.fff",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                Flush();
                time = parsed;
                isError = m.Groups[2].Value == "ERROR";
                message = m.Groups[3].Value.Trim();
                continue;
            }
            if (message != null)
                detail.AppendLine(line);
        }
        Flush();
        return entries;
    }

    // The text sent by WhatsApp: a header and the newest errors that fit, each with its first lines.
    public static string BuildShareText(IEnumerable<ErrorLogEntry> newestFirst, string header, int maxChars, int detailLines = 5)
    {
        var sb = new StringBuilder(header.Trim()).AppendLine().AppendLine();
        var list = newestFirst.ToList();
        if (list.Count == 0)
            return sb.Append("No hay errores registrados.").ToString();

        var count = 0;
        foreach (var e in list)
        {
            var lines = e.Detail.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).Take(detailLines);
            var block = $"[{e.Time:dd/MM/yyyy HH:mm:ss}] {e.Message}{Environment.NewLine}" +
                        string.Join(Environment.NewLine, lines) + Environment.NewLine + Environment.NewLine;
            if (sb.Length + block.Length > maxChars)
            {
                if (count == 0)
                    sb.Append(block[..Math.Max(0, maxChars - sb.Length)]);
                else
                    sb.Append($"(y {list.Count - count} error(es) más en el archivo de registro)");
                break;
            }
            sb.Append(block);
            count++;
        }
        return sb.ToString().TrimEnd();
    }
}
