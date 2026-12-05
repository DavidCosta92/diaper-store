using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using panialera.Auth;
using panialera.Data;
using panialera.Models;
using panialera.Services;

// The tests touch the app's statics (AppImages, AuditService.Current, ErrorHub):
// they cannot run in parallel.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace panialera.Tests;

internal static class TestSetup
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        // Amounts with a decimal point, whatever the language of the machine running the tests.
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
    }
}

// A real SQLite database (with the app's migrations) in a temp folder owned by each test,
// plus the services already wired up. It never touches real data.
public sealed class TestDb : IDisposable
{
    private static readonly Lazy<string> Template = new(CreateTemplate);

    public string Dir { get; }
    public string DbPath { get; }
    public IDbContextFactory<PanialContext> Factory { get; }
    public AppAuthenticationStateProvider Auth { get; } = new();
    public AuditService Audit { get; }
    public ProductService Products { get; }
    public SaleService Sales { get; }
    public AuthService Users { get; }
    public CustomerService Customers { get; }
    public ExpenseService Expenses { get; }
    public TodoService Todos { get; }
    public StockCountService StockCounts { get; }
    public StockSnapshotService Snapshots { get; }
    public InsightsService Insights { get; }
    public PasswordHasher Hasher { get; } = new();

    // AI analysis with one provider account with a key, answered by a provider in memory (nothing
    // goes out). The provider name must be a registered one for the account to be usable.
    public static readonly AiAccount AiTestAccount = new(ClaudeAiClient.ProviderName, "test-key", null);

    public static readonly AiPrice[] AiTestPrices = [new("modelo-1", 4m, 20m), new("modelo-barato", 0.1m, 0.5m)];

    // The model "modelo-1" as the service builds it from the list.
    public static readonly AiProfile AiTestProfile = new(AiTestAccount, "modelo-1", "Modelo de prueba", "high", 4m, 20m);

    public static AiSettings AiTestSettings(params AiAccount[] accounts) =>
        new(accounts.Length == 0 ? [AiTestAccount] : accounts, AiTestPrices, null, "high", TimeSpan.FromSeconds(30), 10m);

    public FakeAiClient AiClient { get; } = new();

    // Which provider accounts the analysis opened, through the test factory.
    public List<string> AiOpened { get; } = new();
    public AiAnalysisService Ai { get; }

    public TestDb()
    {
        Dir = Path.Combine(Path.GetTempPath(), "carinitos-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Dir);
        DbPath = Path.Combine(Dir, "test.db");
        File.Copy(Template.Value, DbPath);
        AppImages.Init(DbPath);

        Factory = new ContextFactory(Options(DbPath));
        Audit = new AuditService(Factory, Auth);
        Products = new ProductService(Factory, Audit);
        Sales = new SaleService(Factory, Products, Audit);
        Users = new AuthService(Factory, Hasher, Audit);
        Customers = new CustomerService(Factory, Audit);
        Expenses = new ExpenseService(Factory, Audit);
        Todos = new TodoService(Factory, Audit);
        StockCounts = new StockCountService(Factory, Audit, Auth);
        Snapshots = new StockSnapshotService(Factory);
        Insights = new InsightsService(Factory);
        Ai = NewAi();
    }

    public AiAnalysisService NewAi(AiSettings? settings = null, Func<DateTime>? clock = null) =>
        new(Factory, Insights, Audit, Auth, settings ?? AiTestSettings(), account =>
        {
            AiOpened.Add(account.Provider);
            return AiClient;
        }, clock);

    public DistributorService Distributor(string? scraperPath = null) =>
        new(Factory, Audit, Auth, new DistributorOptions(scraperPath ?? Path.Combine(Dir, "missing.exe")));

    public PanialContext Context() => Factory.CreateDbContext();

    public Task<Product> NewProduct(string name = "Pañal", int stock = 10, decimal cost = 100m,
        decimal price = 150m, string? code = null, string? category = null, string description = "",
        int minStock = 0, string? image = null) =>
        Products.AddAsync(new Product
        {
            Name = name,
            Stock = stock,
            PurchasePrice = cost,
            SalePrice = price,
            Code = code,
            Category = category,
            Description = description,
            MinStock = minStock,
            ImageFile = image
        });

    // A sale item with the product snapshot, the way the form builds it.
    public static SaleItem Item(Product p, int quantity = 1, PaymentType payment = PaymentType.Cash) => new()
    {
        ProductId = p.Id,
        ProductName = p.Name,
        ProductDescription = p.Description,
        Quantity = quantity,
        SalePrice = p.SalePrice,
        PurchasePrice = p.PurchasePrice,
        PaymentType = payment
    };

    public Task<Sale> Sell(Product p, int quantity = 1, PaymentType payment = PaymentType.Cash, DateTime? date = null,
        int? userId = null, int? customerId = null, decimal discount = 0, string? reason = null) =>
        Sales.CreateSaleAsync(new Sale
        {
            Date = date ?? DateTime.Now,
            UserId = userId,
            CustomerId = customerId,
            DiscountAmount = discount,
            DiscountValue = discount,
            DiscountReason = reason,
            Items = [Item(p, quantity, payment)]
        });

    public async Task<User> NewUser(string name = "juana", UserRole role = UserRole.Employee, string password = "clave")
    {
        await using var db = Context();
        var u = new User { Name = name, PasswordHash = Hasher.Hash(password), Role = role };
        db.Users.Add(u);
        await db.SaveChangesAsync();
        return u;
    }

    public async Task<int> Stock(int productId)
    {
        await using var db = Context();
        return (await db.Products.AsNoTracking().FirstAsync(p => p.Id == productId)).Stock;
    }

    public async Task<List<AuditLog>> AuditLog(AuditCategory? category = null)
    {
        await using var db = Context();
        var q = db.AuditLogs.AsNoTracking().AsQueryable();
        if (category.HasValue)
            q = q.Where(a => a.Category == category.Value);
        return await q.OrderBy(a => a.Id).ToListAsync();
    }

    public void Dispose()
    {
        try { Directory.Delete(Dir, recursive: true); }
        catch { /* temp folder: harmless if it stays */ }
    }

    // Pooling=False: the connection really closes, so the file can be copied and deleted.
    internal static DbContextOptions<PanialContext> Options(string path) =>
        new DbContextOptionsBuilder<PanialContext>()
            .UseSqlite($"Data Source={path};Pooling=False")
            .Options;

    // Migrations are applied once and every test copies the result (much faster).
    private static string CreateTemplate()
    {
        var dir = Path.Combine(Path.GetTempPath(), "carinitos-tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"template-{Guid.NewGuid():N}.db");
        using var db = new PanialContext(Options(path));
        db.Database.Migrate();
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { File.Delete(path); } catch { /* temp file */ }
        };
        return path;
    }

    private sealed class ContextFactory(DbContextOptions<PanialContext> options) : IDbContextFactory<PanialContext>
    {
        public PanialContext CreateDbContext() => new(options);
    }
}
