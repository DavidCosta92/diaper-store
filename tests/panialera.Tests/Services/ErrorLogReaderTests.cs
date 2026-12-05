using panialera.Services;

namespace panialera.Tests.Services;

public class ErrorLogReaderTests
{
    private const string Sample =
        "2026-11-20 10:00:00.000 [INFO] Applying migrations...\r\n" +
        "2026-11-20 10:05:12.345 [ERROR] Error en pantalla\r\n" +
        "System.InvalidOperationException: algo falló\r\n" +
        "   at panialera.Foo.Bar()\r\n" +
        "2026-11-20 10:06:00.000 [INFO] Backup done\r\n" +
        "2026-11-20 11:00:00.000 [ERROR] Could not reach the phone's event log\r\n";

    [Fact]
    public void Parse_KeepsOnlyErrors_WithTheirDetail()
    {
        var entries = ErrorLogReader.Parse(Sample);

        Assert.Equal(2, entries.Count);
        Assert.Equal(new DateTime(2026, 11, 20, 10, 5, 12, 345), entries[0].Time);
        Assert.Equal("Error en pantalla", entries[0].Message);
        Assert.Contains("at panialera.Foo.Bar()", entries[0].Detail);
        Assert.Equal("System.InvalidOperationException: algo falló", entries[0].FirstLine);
        Assert.Equal("", entries[1].Detail);
        Assert.Equal("Could not reach the phone's event log", entries[1].FirstLine);
    }

    [Fact]
    public void Read_TakesTheNewestFilesFirst()
    {
        var dir = Path.Combine(Path.GetTempPath(), "carinitos-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "log-20261119.txt"), "2026-11-19 09:00:00.000 [ERROR] Viejo\n");
            File.WriteAllText(Path.Combine(dir, "log-20261120.txt"), Sample);

            var entries = ErrorLogReader.Read(dir);

            Assert.Equal(new[] { "Could not reach the phone's event log", "Error en pantalla", "Viejo" },
                entries.Select(e => e.Message));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Read_WithoutFolder_IsEmpty() =>
        Assert.Empty(ErrorLogReader.Read(Path.Combine(Path.GetTempPath(), "no-existe-" + Guid.NewGuid())));

    [Fact]
    public void ShareText_HasTheHeaderAndTheNewestErrorsThatFit()
    {
        var entries = ErrorLogReader.Parse(Sample);
        entries.Reverse();

        var text = ErrorLogReader.BuildShareText(entries, "Registro de errores – Pañalera", 3500);

        Assert.StartsWith("Registro de errores – Pañalera", text);
        Assert.True(text.IndexOf("11:00:00", StringComparison.Ordinal) < text.IndexOf("10:05:12", StringComparison.Ordinal));
        Assert.Contains("algo falló", text);
    }

    [Fact]
    public void ShareText_StaysWithinTheLimitAndSaysWhatWasLeftOut()
    {
        var many = Enumerable.Range(0, 100)
            .Select(i => new ErrorLogEntry(new DateTime(2026, 11, 20).AddMinutes(-i), $"Error {i}", new string('x', 80)))
            .ToList();

        var text = ErrorLogReader.BuildShareText(many, "Cabecera", 1000);

        Assert.True(text.Length <= 1100);
        Assert.Contains("error(es) más", text);
    }

    [Fact]
    public void ShareText_WithoutErrors_SaysSo() =>
        Assert.Contains("No hay errores", ErrorLogReader.BuildShareText([], "Cabecera", 3500));
}
