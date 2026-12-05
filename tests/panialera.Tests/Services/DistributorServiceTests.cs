using System.Text.Json;
using panialera.Models;
using panialera.Services;
using ScraperProduct = Scrapper.Models.Product;

namespace panialera.Tests.Services;

public class DistributorServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    private static string CatalogPath => Path.Combine(AppImages.DistributorDir, "catalogo.json");

    // The catalog file keeps Spanish keys: it is the contract with the scraper (see JsonExporter).
    private static void WriteCatalog(params object[] products) =>
        File.WriteAllText(CatalogPath, JsonSerializer.Serialize(new { generado = new DateTime(2026, 3, 10, 8, 0, 0), productos = products }));

    private static object Item(string code, string name = "Prod", string? image = null) =>
        new { itemId = "id-" + code, codigo = code, nombre = name, imagenArchivo = image, conStock = true, precioWeb = 94.0m };

    [Fact]
    public async Task Import_LoadsCatalogCleaningData()
    {
        File.WriteAllText(CatalogPath, """
        {
          "generado": "2026-03-10T08:00:00",
          "productos": [
            {
              "itemId": "77", "codigo": "  A1 ", "nombre": " Pañal ", "categoria": "  ", "descripcion": " Suave ",
              "precioWeb": 94.5, "conStock": true, "alerta": "", "imagenArchivo": "imagenes/A1.jpg"
            }
          ]
        }
        """);
        var d = _t.Distributor();

        Assert.True(await d.ReimportAsync());

        var p = Assert.Single(await d.GetAllAsync());
        Assert.Equal(("77", "A1", "Pañal", "Suave"), (p.ItemId, p.Code, p.Name, p.Description));
        Assert.Equal(94.5m, p.WebPrice);
        Assert.True(p.InStock);
        Assert.Null(p.Category);
        Assert.Null(p.Alert);
        Assert.Equal("A1.jpg", p.ImageFile);
        Assert.Equal(p.Id, (await d.GetByIdAsync(p.Id))!.Id);
    }

    [Fact]
    public async Task Import_ReadsWhatTheScraperWrites()
    {
        // Contract between both programs: the JSON the scraper writes is the one the app reads.
        var product = new ScraperProduct("77", "A1", "Pañal", "Bebé", "Suave", 100m, 94m, true, "f1", "url", "Oferta", "txt", "c", @"imagenes\A1.jpg");
        Scrapper.JsonExporter.Export(AppImages.DistributorDir, [product], new DateTime(2026, 3, 10, 8, 0, 0));
        var d = _t.Distributor();

        Assert.True(await d.ReimportAsync());

        var p = Assert.Single(await d.GetAllAsync());
        Assert.Equal(("77", "A1", "Pañal", "Bebé", "Suave", "Oferta"), (p.ItemId, p.Code, p.Name, p.Category, p.Description, p.Alert));
        Assert.Equal(94m, p.WebPrice);
        Assert.True(p.InStock);
        Assert.Equal("A1.jpg", p.ImageFile);
        Assert.Equal(new DateTime(2026, 3, 10, 8, 0, 0), (await d.GetLastSyncAsync())!.GeneratedAt);
    }

    [Fact]
    public async Task Import_ReplacesPreviousCatalog()
    {
        var d = _t.Distributor();
        WriteCatalog(Item("A"), Item("B"));
        await d.ReimportAsync();

        WriteCatalog(Item("C"));
        await d.ReimportAsync();

        Assert.Equal("C", Assert.Single(await d.GetAllAsync()).Code);
    }

    [Fact]
    public async Task Import_SkipsRowsWithoutCodeOrName()
    {
        WriteCatalog(Item("A"), new { itemId = "x", codigo = "  ", nombre = "" }, new { itemId = "y", codigo = "", nombre = "Solo nombre" });
        var d = _t.Distributor();

        await d.ReimportAsync();

        Assert.Equal(2, (await d.GetAllAsync()).Count);
    }

    [Fact]
    public async Task Import_RecordsSyncResultAndAuditLog()
    {
        _t.Auth.SignIn(new User { Id = 1, Name = "juana" });
        WriteCatalog(Item("A", image: "imagenes/A.jpg"), Item("B"));
        var d = _t.Distributor();

        await d.ReimportAsync();

        var sync = await d.GetLastSyncAsync();
        Assert.Equal((2, "juana"), (sync!.Count, sync.UserName));
        Assert.True(d.LastOk);
        Assert.Contains("2 productos (1 con imagen)", d.LastMessage);
        Assert.Equal(100, d.Progress);
        Assert.False(d.IsRunning);
        var log = Assert.Single(await _t.AuditLog(AuditCategory.Distributor));
        Assert.Contains("Con imagen: 1", log.Details);
        Assert.Contains("Con stock: 2", log.Details);
    }

    [Fact]
    public async Task Import_BrokenJson_KeepsPreviousCatalogAndWarns()
    {
        var d = _t.Distributor();
        WriteCatalog(Item("A"));
        await d.ReimportAsync();

        File.WriteAllText(CatalogPath, "{ esto no es json");
        var ok = await d.ReimportAsync();

        Assert.False(ok);
        Assert.False(d.LastOk);
        Assert.Contains("Falló la importación", d.LastMessage);
        Assert.Equal("A", Assert.Single(await d.GetAllAsync()).Code);
        Assert.False(d.IsRunning);
    }

    [Fact]
    public async Task Import_WithoutProductList_Fails()
    {
        File.WriteAllText(CatalogPath, "{}");
        var d = _t.Distributor();

        Assert.False(await d.ReimportAsync());
        Assert.Contains("no tiene productos", d.LastMessage);
    }

    [Fact]
    public async Task Import_WithoutFile_Fails()
    {
        var d = _t.Distributor();

        Assert.False(d.HasCatalogFile);
        Assert.False(await d.ReimportAsync());
        Assert.Contains("No se encontró el archivo", d.LastMessage);
    }

    [Fact]
    public async Task DismissResult_ClearsMessageAndNotifies()
    {
        WriteCatalog(Item("A"));
        var d = _t.Distributor();
        await d.ReimportAsync();
        var notices = 0;
        d.Changed += () => notices++;

        d.DismissResult();

        Assert.Null(d.LastOk);
        Assert.Null(d.LastMessage);
        Assert.Equal(1, notices);
    }

    [Fact]
    public async Task Codes_IgnoreCaseAndSkipEmpty()
    {
        WriteCatalog(Item("Abc"), new { itemId = "x", codigo = "", nombre = "Sin código" });
        var d = _t.Distributor();
        await d.ReimportAsync();

        var codes = await d.GetCodesAsync();

        Assert.Contains("ABC", codes);
        Assert.Single(codes);
    }

    [Fact]
    public async Task Categories_DistinctSortedAndNonEmpty()
    {
        WriteCatalog(
            new { codigo = "1", categoria = "Zeta" },
            new { codigo = "2", categoria = "Alfa" },
            new { codigo = "3", categoria = "Alfa" },
            new { codigo = "4", categoria = "" });
        var d = _t.Distributor();
        await d.ReimportAsync();

        Assert.Equal(["Alfa", "Zeta"], await d.GetCategoriesAsync());
    }

    [Fact]
    public async Task ProductImage_ManualWinsOverCatalog()
    {
        WriteCatalog(Item("A1", image: "imagenes/A1.jpg"));
        var d = _t.Distributor();
        await d.ReimportAsync();
        var url = await d.GetProductUrlResolverAsync();

        var manual = url(new Product { Code = "A1", ImageFile = "propia.png" });
        var catalog = url(new Product { Code = " a1 " });
        var noImage = url(new Product { Code = "otro" });
        var noCode = url(new Product());

        Assert.Equal(AppImages.ProductUrl("propia.png"), manual);
        Assert.StartsWith($"https://{AppImages.CatalogHost}/A1.jpg?v=", catalog);
        Assert.Null(noImage);
        Assert.Null(noCode);
    }

    [Fact]
    public async Task CatalogImage_VersionChangesOnSync_SoOldPhotosAreNotShown()
    {
        WriteCatalog(Item("A1", image: "imagenes/A1.jpg"));
        var d = _t.Distributor();
        await d.ReimportAsync();
        var product = Assert.Single(await d.GetAllAsync());
        var before = (await d.GetCatalogUrlResolverAsync())(product);

        await Task.Delay(5);
        await d.ReimportAsync();

        var after = (await d.GetCatalogUrlResolverAsync())(Assert.Single(await d.GetAllAsync()));
        Assert.NotEqual(before, after);
        Assert.Null((await d.GetCatalogUrlResolverAsync())(new DistributorProduct()));
    }

    [Fact]
    public async Task Sync_WithoutScraper_Warns()
    {
        var d = _t.Distributor();

        Assert.False(d.ScraperAvailable);
        Assert.False(await d.SyncAsync());
        Assert.Contains("No se encontró el scraper", d.LastMessage);
    }

    // Fake scraper: a .cmd that behaves like Scrapper.exe.
    private string FakeScraper(string body)
    {
        var path = Path.Combine(_t.Dir, "scraper-falso.cmd");
        File.WriteAllText(path, "@echo off\r\n" + body + "\r\n");
        return path;
    }

    [Fact]
    public async Task Sync_RunsScraperShowsProgressAndImports()
    {
        var source = Path.Combine(_t.Dir, "origen.json");
        File.WriteAllText(source, JsonSerializer.Serialize(new { productos = new[] { Item("A") } }));
        var d = _t.Distributor(FakeScraper($"""
            echo Fetching details...
            echo   5/10
            copy /y "{source}" "%~1\catalogo.json" >nul
            exit /b 0
            """));
        var progress = new List<int>();
        d.Changed += () => { lock (progress) progress.Add(d.Progress); };

        Assert.True(d.ScraperAvailable);
        Assert.True(await d.SyncAsync(), d.LastMessage);

        Assert.Equal("A", Assert.Single(await d.GetAllAsync()).Code);
        Assert.Contains(35, progress); // stage 10-60%, halfway
        Assert.Contains(d.GetLog(), l => l.Contains("5/10"));
        Assert.Equal(100, d.Progress);
    }

    [Fact]
    public async Task Sync_ScraperFails_ShowsErrorAndKeepsCatalog()
    {
        WriteCatalog(Item("Viejo"));
        var d = _t.Distributor(FakeScraper("echo Se cayo el sitio 1>&2\r\nexit /b 3"));
        await d.ReimportAsync();

        Assert.False(await d.SyncAsync());

        Assert.False(d.LastOk);
        Assert.Contains("código 3", d.LastMessage);
        Assert.Contains("Se cayo el sitio", d.LastMessage);
        Assert.Equal("Viejo", Assert.Single(await d.GetAllAsync()).Code);
    }

    [Fact]
    public async Task Sync_WhileAnotherRuns_DoesNotStartAnother()
    {
        var d = _t.Distributor(FakeScraper("ping -n 2 127.0.0.1 >nul\r\nexit /b 1"));

        var first = d.SyncAsync();
        var second = await d.SyncAsync();

        Assert.False(second);
        Assert.True(d.IsRunning);
        await first;
        Assert.False(d.IsRunning);
    }
}

public class ScrapperTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "carinitos-tests", Guid.NewGuid().ToString("N"));

    public ScrapperTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private static ScraperProduct P(decimal? price = 100m, string name = "Pañal", string image = "") =>
        new("1", "A1", name, "Cat", "Desc", price, ScraperProduct.WebPriceFor(price, 0.94m), true, "f", "u", "", "", "c", image);

    [Theory]
    [InlineData(100, 94)]
    [InlineData(99.99, 93.99)]
    [InlineData(1234.56, 1160.49)]
    public void WebPrice_IsListPriceWithWholesaleDiscount(decimal list, decimal web)
    {
        Assert.Equal(web, P(list).WebPrice);
    }

    [Fact]
    public void WebPrice_WithoutPrice_IsNull()
    {
        Assert.Null(P(null).WebPrice);
    }

    [Fact]
    public void Json_FixedFileExpectedFieldsAndForwardSlashPaths()
    {
        var path = Scrapper.JsonExporter.Export(_dir, [P(image: @"imagenes\A1.jpg")], new DateTime(2026, 3, 10));

        Assert.Equal("catalogo.json", Path.GetFileName(path));
        Assert.False(File.Exists(path + ".tmp"));
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(new DateTime(2026, 3, 10), doc.RootElement.GetProperty("generado").GetDateTime());
        var item = doc.RootElement.GetProperty("productos")[0];
        Assert.Equal("A1", item.GetProperty("codigo").GetString());
        Assert.Equal(94m, item.GetProperty("precioWeb").GetDecimal());
        Assert.Equal("imagenes/A1.jpg", item.GetProperty("imagenArchivo").GetString());
    }

    [Fact]
    public void Json_ReplacesPreviousFile()
    {
        Scrapper.JsonExporter.Export(_dir, [P(name: "Viejo")], DateTime.Now);
        var path = Scrapper.JsonExporter.Export(_dir, [P(name: "Nuevo")], DateTime.Now);

        var text = File.ReadAllText(path);
        Assert.Contains("Nuevo", text);
        Assert.DoesNotContain("Viejo", text);
    }

    [Fact]
    public void Csv_WithHeaderBomAndEscapedFields()
    {
        var path = Path.Combine(_dir, "p.csv");

        Scrapper.CsvExporter.Export(path, [P(name: "Con \"comillas\", y coma")]);

        var bytes = File.ReadAllBytes(path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var lines = File.ReadAllLines(path);
        Assert.StartsWith("ItemId", lines[0]);
        Assert.Contains("\"Con \"\"comillas\"\", y coma\"", lines[1]);
    }
}
