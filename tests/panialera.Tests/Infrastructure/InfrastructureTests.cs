using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using panialera.Data;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.Infrastructure;

public class MigrationTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task ModelMatchesMigrations()
    {
        // If this fails, a model changed and the migration is missing.
        await using var db = _t.Context();
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task RenameToEnglish_KeepsTheDataOfAnInstalledDatabase()
    {
        // An installed copy has the Spanish schema (up to AddArqueos) with data in it.
        var path = Path.Combine(_t.Dir, "installed.db");
        await using (var db = new PanialContext(TestDb.Options(path)))
        {
            await db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>().MigrateAsync("20261105014105_AddArqueos");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO Users (Id, Nombre, PasswordHash, Role) VALUES (1, 'ana', 'x.y', 2);
                INSERT INTO Clientes (Id, Nombre, Telefono, Direccion, CreatedAt) VALUES (1, 'Marta', '555', 'Calle 1', '2026-01-01');
                INSERT INTO Products (Id, Codigo, Nombre, Descripcion, Cantidad, PrecioCompra, PrecioVenta, StockMinimo)
                    VALUES (1, 'A1', 'Pañal', 'XG', 7, 100, 150, 2);
                INSERT INTO Sales (Id, Fecha, Anulada, UserId, ClienteId, DescuentoValor, DescuentoEsPorcentaje, DescuentoMonto, DescuentoDescripcion)
                    VALUES (1, '2026-01-02', 0, 1, 1, 10, 0, 10, 'redondeo');
                INSERT INTO SaleItems (Id, SaleId, ProductId, ProductName, ProductDescription, Cantidad, PrecioVenta, PrecioCompra, PaymentType, CreatedAt)
                    VALUES (1, 1, 1, 'Pañal', 'XG', 2, 150, 100, 1, '2026-01-02');
                INSERT INTO Tareas (Id, CreatedAt, Titulo, Prioridad, Completada, ClienteId) VALUES (1, '2026-01-03', 'Llamar', 0, 0, 1);
                INSERT INTO AuditLogs (Id, Fecha, Categoria, Accion, Descripcion, EntityType, EntityId)
                    VALUES (1, '2026-01-02', 'Ventas', 'Registrar', 'venta', 'Venta', 1);
                """);
        }

        await using (var db = new PanialContext(TestDb.Options(path)))
        {
            await db.Database.MigrateAsync();

            var product = await db.Products.SingleAsync();
            Assert.Equal(("A1", "Pañal", 7, 150m, 2), (product.Code, product.Name, product.Stock, product.SalePrice, product.MinStock));
            var sale = await db.Sales.Include(s => s.Items).Include(s => s.Customer).SingleAsync();
            Assert.Equal(("Marta", 10m, "redondeo", 2), (sale.Customer!.Name, sale.DiscountAmount, sale.DiscountReason, sale.Items.Single().Quantity));
            var todo = await db.TodoItems.SingleAsync();
            Assert.Equal(("Llamar", Priority.High, 1), (todo.Title, todo.Priority, todo.CustomerId));
            Assert.Equal(UserRole.Manager, (await db.Users.SingleAsync()).Role);
            var log = await db.AuditLogs.SingleAsync();
            Assert.Equal((AuditCategory.Sales, AuditEntity.Sale), (log.Category, log.EntityType));
        }
    }

    private async Task<List<string>> ForeignKeys(string table)
    {
        await using var db = _t.Context();
        var sql = "SELECT \"table\" AS Value FROM pragma_foreign_key_list('" + table + "')";
        return await db.Database.SqlQueryRaw<string>(sql).ToListAsync();
    }

    [Theory]
    [InlineData("SaleItems")]
    [InlineData("ArqueoItems")]
    public async Task SalesAndCounts_HaveNoForeignKeyToProducts(string table)
    {
        // Business decision: they are snapshots; a product can be deleted without breaking them.
        Assert.DoesNotContain("Products", await ForeignKeys(table));
    }

    [Fact]
    public async Task AuditLog_HasNoForeignKeys()
    {
        Assert.Empty(await ForeignKeys("AuditLogs"));
    }

    [Fact]
    public async Task UserName_IsUnique()
    {
        await _t.NewUser("juana");
        await Assert.ThrowsAsync<DbUpdateException>(() => _t.NewUser("juana"));
    }
}

// appsettings.json lives next to the .exe: in the tests, in the test project output folder.
public class AppConfigTests : IDisposable
{
    private static readonly string ConfigFile = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
    private static readonly string LegacyConfigFile = Path.Combine(AppContext.BaseDirectory, "config.json");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "carinitos-tests", Guid.NewGuid().ToString("N"));

    public AppConfigTests() => Limpiar();

    public void Dispose()
    {
        Limpiar();
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private static void Limpiar()
    {
        File.Delete(ConfigFile);
        File.Delete(LegacyConfigFile);
    }

    [Fact]
    public void FirstRun_CreatesFileWithDefaults()
    {
        var c = AppConfig.Load();

        Assert.True(File.Exists(ConfigFile));
        Assert.EndsWith("panialera.db", c.DatabasePath);
        Assert.Equal(18, c.ResolveBackupHour());
        Assert.Equal(30, c.ResolveBackupKeepCount());
        Assert.True(c.ResolveBackupWeekdaysOnly());
        Assert.Equal(365, c.ResolveAuditRetentionDays());
        var json = File.ReadAllText(ConfigFile);
        Assert.Contains("BackupHour", json);
        Assert.Contains("AuditRetentionDays", json);
    }

    [Fact]
    public void ExistingFile_KeepsSettingsAndFillsMissingOnes()
    {
        File.WriteAllText(ConfigFile, """{ "DatabasePath": "C:\\Datos\\x.db", "BackupHour": 9 }""");

        var c = AppConfig.Load();

        Assert.Equal(@"C:\Datos\x.db", c.DatabasePath);
        Assert.Equal(9, c.BackupHour);
        Assert.Equal(30, c.BackupKeepCount);
        // Leaves every option visible in the file.
        Assert.Contains("BackupKeepCount", File.ReadAllText(ConfigFile));
    }

    [Fact]
    public void OldConfig_IsMigrated()
    {
        File.WriteAllText(LegacyConfigFile, """{ "DatabasePath": "C:\\Old\\x.db" }""");

        var c = AppConfig.Load();

        Assert.Equal(@"C:\Old\x.db", c.DatabasePath);
        Assert.True(File.Exists(ConfigFile));
    }

    [Fact]
    public void AppSettingsWithoutPaths_TakesThemFromOldConfig()
    {
        File.WriteAllText(ConfigFile, """{ "BackupHour": 9 }""");
        File.WriteAllText(LegacyConfigFile, """{ "DatabasePath": "C:\\Old\\x.db", "BackupPath": "C:\\Old\\b" }""");

        var c = AppConfig.Load();

        Assert.Equal(@"C:\Old\x.db", c.DatabasePath);
        Assert.Equal(@"C:\Old\b", c.BackupPath);
        Assert.Equal(9, c.BackupHour);
    }

    [Fact]
    public void AppSettingsWithPaths_OldConfigDoesNotOverwriteThem()
    {
        File.WriteAllText(ConfigFile, """{ "DatabasePath": "C:\\New\\x.db" }""");
        File.WriteAllText(LegacyConfigFile, """{ "DatabasePath": "C:\\Old\\x.db" }""");

        Assert.Equal(@"C:\New\x.db", AppConfig.Load().DatabasePath);
    }

    [Fact]
    public void BrokenFile_IsNotOverwritten()
    {
        const string broken = """{ "DatabasePath": "C:\Datos\x.db" }"""; // unescaped backslashes
        File.WriteAllText(ConfigFile, broken);

        var c = AppConfig.Load();

        Assert.Equal(broken, File.ReadAllText(ConfigFile));
        // Current behavior, pending a decision: with a broken file the app goes on
        // with the default path and opens another (empty) database without telling the user.
        Assert.Null(c.DatabasePath);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(23, 23)]
    [InlineData(24, 18)]
    [InlineData(-1, 18)]
    public void BackupHour_OutOfRangeUsesDefault(int configured, int esperada)
    {
        Assert.Equal(esperada, new AppConfig { BackupHour = configured }.ResolveBackupHour());
    }

    [Fact]
    public void Paths_CreateFoldersAndTrimSpaces()
    {
        var db = Path.Combine(_dir, "a", "x.db");
        var backups = Path.Combine(_dir, "b");

        Assert.Equal(db, new AppConfig { DatabasePath = $"  {db} " }.ResolveDbPath());
        Assert.True(Directory.Exists(Path.GetDirectoryName(db)));
        Assert.Equal(backups, new AppConfig { BackupPath = $" {backups} " }.ResolveBackupPath());
        Assert.True(Directory.Exists(backups));
    }

    [Fact]
    public void Scraper_DefaultsToTheBundledOne()
    {
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "scrapper", "Scrapper.exe"), new AppConfig().ResolveScraperPath());
        Assert.Equal(@"C:\x\s.exe", new AppConfig { ScraperPath = @" C:\x\s.exe " }.ResolveScraperPath());
    }
}

public class AppImagesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "carinitos-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    [Fact]
    public void Init_CreatesFoldersNextToDatabase()
    {
        AppImages.Init(Path.Combine(_dir, "x.db"));

        Assert.Equal(Path.Combine(_dir, "imagenes", "productos"), AppImages.ProductsDir);
        Assert.Equal(Path.Combine(_dir, "distribuidor"), AppImages.DistributorDir);
        Assert.Equal(Path.Combine(_dir, "distribuidor", "imagenes"), AppImages.CatalogDir);
        Assert.True(Directory.Exists(AppImages.ProductsDir));
        Assert.True(Directory.Exists(AppImages.CatalogDir));
    }

    [Fact]
    public void Urls_EscapeTheFileName()
    {
        Assert.Equal("https://fotos.carinitos/a%20b%23.jpg", AppImages.ProductUrl("a b#.jpg"));
        Assert.Equal("https://catalogo.carinitos/a%2Fb.jpg?v=7", AppImages.CatalogUrl("a/b.jpg", 7));
    }
}

public class CsvExporterTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("simple", "simple")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("di \"hola\"", "\"di \"\"hola\"\"\"")]
    [InlineData("a\nb", "\"a\nb\"")]
    [InlineData("a\rb", "\"a\rb\"")]
    public void Field_IsEscapedOnlyWhenNeeded(string? input, string expected)
    {
        Assert.Equal(expected, CsvExporter.Field(input));
    }
}

public class ErrorHubTests : IDisposable
{
    private readonly List<ErrorNotice> _notices = new();
    private readonly Action<ErrorNotice> _handler;

    public ErrorHubTests()
    {
        _handler = _notices.Add;
        ErrorHub.ErrorOccurred += _handler;
    }

    public void Dispose()
    {
        ErrorHub.ErrorOccurred -= _handler;
        AuditService.Current = null;
    }

    [Fact]
    public void Report_NotifiesTheScreen()
    {
        ErrorHub.Report(new InvalidOperationException("se rompió"), "Al guardar");

        var notice = Assert.Single(_notices);
        Assert.Equal(("Al guardar", "se rompió"), (notice.Context, notice.Message));
    }

    [Fact]
    public void Report_SameExceptionTwice_NotifiesOnce()
    {
        var ex = new InvalidOperationException();

        ErrorHub.Report(ex, "a");
        ErrorHub.Report(ex, "b");

        Assert.Single(_notices);
    }

    [Fact]
    public void Report_WithoutException_DoesNotNotify()
    {
        ErrorHub.Report(null, "contexto");
        Assert.Empty(_notices);
    }

    [Fact]
    public void Report_IfListenerFails_DoesNotThrow()
    {
        Action<ErrorNotice> bad = _ => throw new Exception("handler roto");
        ErrorHub.ErrorOccurred += bad;
        try
        {
            ErrorHub.Report(new Exception("x"), "c");
        }
        finally
        {
            ErrorHub.ErrorOccurred -= bad;
        }
    }

    [Fact]
    public async Task Report_IsLoggedAsError()
    {
        using var t = new TestDb();
        AuditService.Current = t.Audit;

        ErrorHub.Report(new InvalidOperationException("se rompió"), "Al guardar");

        for (var i = 0; i < 100 && (await t.AuditLog(AuditCategory.Errors)).Count == 0; i++)
            await Task.Delay(20);
        var log = Assert.Single(await t.AuditLog(AuditCategory.Errors));
        Assert.Equal("InvalidOperationException", log.Action);
        Assert.Equal("Al guardar: se rompió", log.Description);
        Assert.Contains("InvalidOperationException", log.Details);
    }
}

public class LoggerTests
{
    [Fact]
    public void Writes_ToLogFolderWithoutFailing()
    {
        var mark = Guid.NewGuid().ToString();

        Logger.Init();
        Logger.Info(mark);
        Logger.Error("con excepción", new Exception(mark));
        Logger.Error("sin excepción");

        var file = Directory.GetFiles(Logger.LogDir, "log-*.txt").OrderByDescending(File.GetLastWriteTime).First();
        Assert.Contains(mark, File.ReadAllText(file));
    }
}

public class BackupServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly string _backups;

    public BackupServiceTests()
    {
        _backups = Path.Combine(_t.Dir, "backups");
        Directory.CreateDirectory(_backups);
        ResetAttempts();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _t.Dispose();
    }

    // After an attempt the service waits 30 minutes: it is reset between tests.
    private static void ResetAttempts() =>
        typeof(BackupService).GetField("_lastAttempt", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null);

    private string TodaysFile => Path.Combine(_backups, $"panialera-{DateTime.Now:M-d-yy}.db");

    private void Run(int hour = 0, int keep = 30, bool weekdaysOnly = false)
    {
        ResetAttempts();
        BackupService.RunIfDue(_t.DbPath, _backups, hour, keep, weekdaysOnly);
    }

    [Fact]
    public async Task CreatesUsableCopyWithTodaysDate()
    {
        await _t.NewProduct("Respaldado");

        Run();

        Assert.True(File.Exists(TodaysFile));
        await using var db = new PanialContext(TestDb.Options(TodaysFile));
        Assert.Equal("Respaldado", (await db.Products.SingleAsync()).Name);
    }

    [Fact]
    public void DoesNotDuplicateOrOverwriteSameDay()
    {
        Run();
        var typed = File.GetLastWriteTimeUtc(TodaysFile);
        File.SetLastWriteTimeUtc(TodaysFile, typed.AddHours(-1));

        Run();

        Assert.Equal(typed.AddHours(-1), File.GetLastWriteTimeUtc(TodaysFile));
    }

    [Fact]
    public void BeforeConfiguredHour_DoesNothing()
    {
        Run(hour: 24); // no hour of the day reaches 24
        Assert.False(File.Exists(TodaysFile));
    }

    [Fact]
    public void WeekdaysOnly_WhenConfigured()
    {
        Run(weekdaysOnly: true);

        var isWeekend = DateTime.Now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        Assert.Equal(!isWeekend, File.Exists(TodaysFile));
    }

    [Fact]
    public void MissingDatabase_DoesNotFailOrCreateFile()
    {
        BackupService.RunIfDue(Path.Combine(_t.Dir, "no-existe.db"), _backups, 0, 30, false);
        Assert.False(File.Exists(TodaysFile));
    }

    [Fact]
    public void AfterAnAttempt_WaitsBeforeRetrying()
    {
        var missing = Path.Combine(_t.Dir, "no-existe.db");
        BackupService.RunIfDue(missing, _backups, 0, 30, false);

        // The database exists now, but 30 minutes have not passed since the attempt.
        BackupService.RunIfDue(_t.DbPath, _backups, 0, 30, false);

        Assert.False(File.Exists(TodaysFile));
    }

    [Fact]
    public void KeepsOnlyLatestCopies()
    {
        for (var i = 1; i <= 5; i++)
        {
            var old = Path.Combine(_backups, $"panialera-1-{i}-20.db");
            File.WriteAllText(old, "x");
            File.SetLastWriteTime(old, DateTime.Now.AddDays(-10 + i));
        }

        Run(keep: 3);

        var quedan = Directory.GetFiles(_backups, "panialera-*.db").Select(Path.GetFileName).ToList();
        Assert.Equal(3, quedan.Count);
        Assert.Contains(Path.GetFileName(TodaysFile), quedan);
        Assert.Contains("panialera-1-5-20.db", quedan);
        Assert.Contains("panialera-1-4-20.db", quedan);
    }

    [Fact]
    public void KeepZero_DeletesNothing()
    {
        var old = Path.Combine(_backups, "panialera-1-1-20.db");
        File.WriteAllText(old, "x");

        Run(keep: 0);

        Assert.True(File.Exists(old));
    }

    [Fact]
    public void CopyCleanup_DoesNotTouchOtherFiles()
    {
        var other = Path.Combine(_backups, "importante.txt");
        File.WriteAllText(other, "x");

        Run(keep: 1);

        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task BacksUpManualPhotos_OnlyNewOnes()
    {
        var photo = await _t.Products.SaveImageAsync([1, 2], ".jpg");
        var target = Path.Combine(_backups, "fotos-productos", photo);

        Run();

        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(target));

        // Another day: the existing photo is not copied again and the new one is.
        File.WriteAllBytes(target, [9]);
        SqliteConnection.ClearAllPools();
        File.Delete(TodaysFile);
        var newOne = await _t.Products.SaveImageAsync([3], ".jpg");

        Run();

        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(target));
        Assert.True(File.Exists(Path.Combine(_backups, "fotos-productos", newOne)));
    }
}

public class StockCountPdfTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "carinitos-tests", Guid.NewGuid().ToString("N"));

    public StockCountPdfTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private static StockCountItem Item(int i, bool verificado = false, int difference = 0, string? note = null) => new()
    {
        ProductName = $"Producto {i} con ñ y acentos áéí",
        ProductDescription = i % 2 == 0 ? "" : "Talle M",
        Code = i % 3 == 0 ? null : $"C-{i}",
        Category = i % 4 == 0 ? null : "Bebé",
        SystemStock = i,
        PurchasePrice = 10,
        Verified = verificado,
        Difference = difference,
        Note = note
    };

    private byte[] Generate(StockCount a)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.pdf");
        StockCountPdf.Generate(a, path);
        return File.ReadAllBytes(path);
    }

    private static void IsPdf(byte[] bytes) => Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes[..4]));

    [Fact]
    public void BlankList_ToPrintAndFillByHand()
    {
        IsPdf(Generate(new StockCount { Id = 1, StartedBy = "juana", Items = [Item(1), Item(2), Item(3), Item(4)] }));
    }

    [Fact]
    public void FinishedCount_WithDifferencesAndNotes()
    {
        IsPdf(Generate(new StockCount
        {
            Id = 2,
            StartedBy = "juana",
            FinishedAt = DateTime.Now,
            FinishedBy = "ana",
            Items = [Item(1, true, -3, "rotos"), Item(2, true, 2), Item(3, true)]
        }));
    }

    [Fact]
    public void NoItems_DoesNotFail()
    {
        IsPdf(Generate(new StockCount { Id = 3 }));
    }

    [Fact]
    public void ManyProducts_SpansSeveralPages()
    {
        var uno = Generate(new StockCount { Id = 4, Items = [Item(1)] });
        var many = Generate(new StockCount { Id = 4, Items = Enumerable.Range(1, 500).Select(i => Item(i)).ToList() });

        IsPdf(many);
        Assert.True(many.Length > uno.Length);
    }
}
