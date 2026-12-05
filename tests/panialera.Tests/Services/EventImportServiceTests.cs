using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.EntityFrameworkCore;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.Services;

public class EventImportServiceTests : IDisposable
{
    private static readonly DateTime SaleDate = new(2026, 11, 8, 16, 42, 10);

    private readonly TestDb _t = new();
    private readonly FakeEventLog _log = new();
    private readonly EventImportService _import;

    public EventImportServiceTests() => _import = new EventImportService(_t.Sales, _t.Products, _t.Customers, _t.Audit, _log);

    public void Dispose() => _t.Dispose();

    private static object Payload(Product p, int quantity = 1, int? userId = null, int? customerId = null,
        object? discount = null, decimal? total = null, string payment = "Cash", int formatVersion = 1) => new
    {
        formatVersion,
        date = SaleDate,
        userId,
        customerId,
        paymentType = payment,
        discount,
        items = new[]
        {
            new { productId = p.Id, name = p.Name, description = p.Description, quantity, salePrice = p.SalePrice }
        },
        total = total ?? p.SalePrice * quantity
    };

    private async Task<Sale> OnlySale()
    {
        await using var db = _t.Context();
        return await db.Sales.Include(s => s.Items).SingleAsync();
    }

    private async Task<int> SaleCount()
    {
        await using var db = _t.Context();
        return await db.Sales.CountAsync();
    }

    [Fact]
    public async Task Applies_SaleWithItsDataAndDiscountsStock()
    {
        var user = await _t.NewUser();
        var customer = (await _t.Customers.AddAsync(new Customer { Name = "Marta" })).customer!;
        var p = await _t.NewProduct(stock: 10, cost: 100, price: 150);
        var stored = _log.Add(Payload(p, 2, user.Id, customer.Id,
            new { value = 10m, isPercentage = true, amount = 30m, reason = "Promo" }, total: 270m, payment: "MercadoPago"));

        var run = await _import.RunOnceAsync();

        Assert.Equal(new ImportRun(1, 0, true, null), run);
        Assert.Equal(8, await _t.Stock(p.Id));
        var sale = await OnlySale();
        Assert.Equal(SaleDate, sale.Date);
        Assert.Equal((user.Id, customer.Id), (sale.UserId, sale.CustomerId));
        Assert.Equal((10m, true, 30m, "Promo"),
            (sale.DiscountValue, sale.DiscountIsPercentage, sale.DiscountAmount, sale.DiscountReason));
        var item = Assert.Single(sale.Items);
        Assert.Equal((2, 150m, PaymentType.MercadoPago), (item.Quantity, item.SalePrice, item.PaymentType));
        Assert.Equal("Aplicada", stored.Status);
        Assert.Equal(sale.Id.ToString(), stored.ResultId);
    }

    [Fact]
    public async Task FillsThePurchasePriceFromTheProduct()
    {
        var p = await _t.NewProduct(cost: 77, price: 150);
        _log.Add(Payload(p));

        await _import.RunOnceAsync();

        Assert.Equal(77m, Assert.Single((await OnlySale()).Items).PurchasePrice);
    }

    [Fact]
    public async Task AuditLog_IsAttributedToThePhoneUser_NotTheOneLoggedInOnThePc()
    {
        var pcUser = await _t.NewUser("escritorio");
        var phoneUser = await _t.NewUser("celular");
        _t.Auth.SignIn(pcUser);
        var p = await _t.NewProduct(stock: 10);
        _log.Add(Payload(p, 3, phoneUser.Id), createdBy: "celular");

        await _import.RunOnceAsync();

        var sale = Assert.Single(await _t.AuditLog(AuditCategory.Sales));
        Assert.Equal((phoneUser.Id, "celular"), (sale.UserId, sale.UserName));
        Assert.Contains("desde el celular", sale.Description);
        Assert.Contains("Origen: celular", sale.Details);
        var move = (await _t.AuditLog(AuditCategory.Stock)).Last();
        Assert.Equal("10 → 7", move.Details);
        Assert.Equal("celular", move.UserName);
    }

    [Fact]
    public async Task EventAlreadyAppliedLocally_IsOnlyMarkedAsApplied()
    {
        var p = await _t.NewProduct(stock: 10);
        var stored = _log.Add(Payload(p, 2));
        _log.FailOnMarkApplied = new HttpRequestException("sin internet");

        // The sale is saved but the log could not be told (like a power cut at that point).
        var first = await _import.RunOnceAsync();
        Assert.False(first.Drained);
        Assert.Equal("Aplicando", stored.Status);

        _log.FailOnMarkApplied = null;
        var second = await _import.RunOnceAsync();

        Assert.Equal(0, second.Applied);
        Assert.True(second.Drained);
        Assert.Equal(8, await _t.Stock(p.Id));
        Assert.Equal(1, await SaleCount());
        Assert.Equal("Aplicada", stored.Status);
        Assert.Equal((await OnlySale()).Id.ToString(), stored.ResultId);
    }

    [Fact]
    public async Task SameEventAppliedConcurrently_RegistersOneSale()
    {
        var p = await _t.NewProduct(stock: 10);
        var remote = new RemoteSale
        {
            FormatVersion = 1,
            Date = SaleDate,
            PaymentType = PaymentType.Cash,
            Total = p.SalePrice,
            Items = [new RemoteSaleItem { ProductId = p.Id, Name = p.Name, Quantity = 1, SalePrice = p.SalePrice }]
        };

        var results = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => _t.Sales.ApplyRemoteSaleAsync("evento-1", remote, "juana"))));

        Assert.Single(results, r => !r.AlreadyApplied);
        Assert.Single(results.Select(r => r.SaleId).Distinct());
        Assert.Equal(1, await SaleCount());
        Assert.Equal(9, await _t.Stock(p.Id));
    }

    [Fact]
    public async Task ImportAndDesktopSaleAtTheSameTime_LoseNoStockMovement()
    {
        var p = await _t.NewProduct(stock: 100);
        for (var i = 0; i < 10; i++)
            _log.Add(Payload(p));

        var import = _import.RunOnceAsync();
        var desktop = Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => _t.Sell(p))));
        await Task.WhenAll(import, desktop);

        Assert.Equal(80, await _t.Stock(p.Id));
        Assert.Equal(20, await SaleCount());
    }

    [Fact]
    public async Task FailureWhileSaving_LeavesNothingAndIsRetried()
    {
        var p = await _t.NewProduct(stock: 10);
        var stored = _log.Add(Payload(p, 2));
        await using (var db = _t.Context())
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER FailStock BEFORE UPDATE ON Products BEGIN SELECT RAISE(ABORT, 'falla'); END");

        var failed = await _import.RunOnceAsync();

        Assert.False(failed.Drained);
        Assert.Equal(0, await SaleCount());
        Assert.Equal(10, await _t.Stock(p.Id));
        Assert.Equal("Aplicando", stored.Status);

        await using (var db = _t.Context())
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailStock");

        var retried = await _import.RunOnceAsync();

        Assert.Equal(1, retried.Applied);
        Assert.Equal(8, await _t.Stock(p.Id));
        Assert.Equal("Aplicada", stored.Status);
    }

    [Fact]
    public async Task EventsAreAppliedInOrder()
    {
        var p = await _t.NewProduct(stock: 10);
        _log.Add(Payload(p, 1));
        _log.Add(Payload(p, 2));

        await _import.RunOnceAsync();

        await using var db = _t.Context();
        var quantities = await db.SaleItems.OrderBy(i => i.Id).Select(i => i.Quantity).ToListAsync();
        Assert.Equal([1, 2], quantities);
    }

    [Fact]
    public async Task NotEnoughStock_StillRegistersTheSaleAndWarns()
    {
        var p = await _t.NewProduct("Pañal", stock: 1);
        var notices = new List<AppNotice>();
        void Handler(AppNotice n) => notices.Add(n);
        AppNotices.Raised += Handler;
        try
        {
            _log.Add(Payload(p, 3));

            await _import.RunOnceAsync();
        }
        finally
        {
            AppNotices.Raised -= Handler;
        }

        Assert.Equal(-2, await _t.Stock(p.Id));
        Assert.Contains(notices, n => n.IsWarning && n.Message.Contains("stock negativo"));
        Assert.Contains("Aviso: Pañal quedó con stock negativo", Assert.Single(await _t.AuditLog(AuditCategory.Sales)).Details);
    }

    [Fact]
    public async Task DeletedProduct_KeepsTheSaleWithoutCostOrStockMovement()
    {
        var p = await _t.NewProduct(stock: 5, cost: 100);
        await _t.Products.DeleteAsync(p.Id);
        var stored = _log.Add(Payload(p));

        await _import.RunOnceAsync();

        Assert.Equal(0m, Assert.Single((await OnlySale()).Items).PurchasePrice);
        Assert.DoesNotContain(await _t.AuditLog(AuditCategory.Stock), l => l.Action == "Salida por venta");
        Assert.Equal("Aplicada", stored.Status);
    }

    [Fact]
    public async Task DeletedUserAndCustomer_KeepTheSaleWithoutThem()
    {
        var p = await _t.NewProduct();
        var stored = _log.Add(Payload(p, userId: 999, customerId: 888));

        await _import.RunOnceAsync();

        var sale = await OnlySale();
        Assert.Null(sale.UserId);
        Assert.Null(sale.CustomerId);
        Assert.Equal("Aplicada", stored.Status);
        Assert.Contains("ya no existe", Assert.Single(await _t.AuditLog(AuditCategory.Sales)).Details);
    }

    public static TheoryData<string, Func<Product, object>> InvalidPayloads => new()
    {
        { "Formato de venta 2", p => Payload(p, formatVersion: 2) },
        { "total", p => Payload(p, total: 1m) },
        { "cantidad", p => Payload(p, quantity: 0, total: 0m) },
        { "descuento", p => Payload(p, discount: new { value = 1m, isPercentage = false, amount = p.SalePrice + 1 }, total: -1m) },
        { "formato", p => new { formatVersion = 1, total = 1m } },
        { "formato", p => Payload(p, payment: "Cheque") },
        { "no tiene productos", p => new { formatVersion = 1, date = SaleDate, paymentType = "Cash", items = Array.Empty<object>(), total = 0m } }
    };

    [Theory]
    [MemberData(nameof(InvalidPayloads))]
    public async Task InvalidSale_IsMarkedAsErrorAndChangesNothing(string expected, Func<Product, object> payload)
    {
        var p = await _t.NewProduct(stock: 10);
        var stored = _log.Add(payload(p));

        var run = await _import.RunOnceAsync();

        Assert.Equal(new ImportRun(0, 1, true, null), run);
        Assert.Equal("Error", stored.Status);
        Assert.Contains(expected, stored.Error);
        Assert.Equal(0, await SaleCount());
        Assert.Equal(10, await _t.Stock(p.Id));
        Assert.Equal("Rechazar", Assert.Single(await _t.AuditLog(AuditCategory.Sales)).Action);
    }

    [Fact]
    public async Task UnknownType_StaysPendingForANewerVersion()
    {
        var p = await _t.NewProduct(stock: 10);
        var unknown = _log.Add(new { amount = 100 }, type: "giftCard");
        _log.Add(Payload(p));

        var run = await _import.RunOnceAsync();

        Assert.Equal(new ImportRun(1, 0, true, null), run);
        Assert.Equal("Pendiente", unknown.Status);
        Assert.Null(unknown.Error);
    }

    // ---------- Stock adjustments ----------

    private static object Stock(Product p, int seen, int newStock, int? userId = null, int formatVersion = 1) => new
    {
        formatVersion,
        productId = p.Id,
        name = p.Name,
        description = p.Description,
        userId,
        seenStock = seen,
        newStock,
        delta = newStock - seen
    };

    [Fact]
    public async Task StockAdjustment_AppliesTheDeltaToTheCurrentStock()
    {
        var user = await _t.NewUser();
        var p = await _t.NewProduct(stock: 8);
        var stored = _log.Add(Stock(p, seen: 8, newStock: 20, user.Id), type: "stock");

        var run = await _import.RunOnceAsync();

        Assert.Equal(new ImportRun(1, 0, true, null), run);
        Assert.Equal(20, await _t.Stock(p.Id));
        Assert.Equal("Aplicada", stored.Status);
        Assert.Equal(p.Id.ToString(), stored.ResultId);
        var entry = Assert.Single(await _t.AuditLog(AuditCategory.Stock), a => a.Action == "Ajuste desde el celular");
        Assert.Equal((user.Id, "juana", "8 → 20"), (entry.UserId, entry.UserName, entry.Details));
        await using var db = _t.Context();
        var product = await db.Products.SingleAsync(x => x.Id == p.Id);
        Assert.Equal(user.Id, product.LastUpdatedByUserId);
    }

    [Fact]
    public async Task StockAdjustment_KeepsASaleMadeMeanwhile()
    {
        var p = await _t.NewProduct(stock: 8);
        await _t.Sell(p, 2);
        _log.Add(Stock(p, seen: 8, newStock: 20), type: "stock");

        await _import.RunOnceAsync();

        Assert.Equal(18, await _t.Stock(p.Id));
        var entry = Assert.Single(await _t.AuditLog(AuditCategory.Stock), a => a.Action == "Ajuste desde el celular");
        Assert.Contains("6 → 18", entry.Details);
        Assert.Contains("se veía 8", entry.Details);
    }

    [Fact]
    public async Task StockAdjustment_IsNotAppliedTwice()
    {
        var p = await _t.NewProduct(stock: 8);
        var stored = _log.Add(Stock(p, seen: 8, newStock: 20), type: "stock");
        _log.FailOnMarkApplied = new HttpRequestException("sin red");

        await _import.RunOnceAsync();
        _log.FailOnMarkApplied = null;
        await _import.RunOnceAsync();

        Assert.Equal(20, await _t.Stock(p.Id));
        Assert.Equal("Aplicada", stored.Status);
    }

    [Fact]
    public async Task StockAdjustment_WaitsWhileAStockCountIsOpen()
    {
        var p = await _t.NewProduct(stock: 8);
        Assert.True((await _t.StockCounts.StartAsync()).ok);
        var stored = _log.Add(Stock(p, seen: 8, newStock: 20), type: "stock");
        _log.Add(Payload(p));

        var run = await _import.RunOnceAsync();

        Assert.Equal(new ImportRun(1, 0, true, null), run);
        Assert.Equal("Pendiente", stored.Status);
        Assert.Equal(7, await _t.Stock(p.Id));

        var count = (await _t.StockCounts.GetInProgressAsync())!;
        await _t.StockCounts.DiscardAsync(count.Id);
        await _import.RunOnceAsync();

        Assert.Equal("Aplicada", stored.Status);
        Assert.Equal(19, await _t.Stock(p.Id));
    }

    [Fact]
    public async Task StockAdjustment_ClaimedWhenACountStarts_GoesBackToPending()
    {
        var p = await _t.NewProduct(stock: 8);
        var stored = _log.Add(Stock(p, seen: 8, newStock: 20), type: "stock");
        _log.AfterClaim = _ => _t.StockCounts.StartAsync().GetAwaiter().GetResult();

        await _import.RunOnceAsync();

        Assert.Equal("Pendiente", stored.Status);
        Assert.Equal(8, await _t.Stock(p.Id));
    }

    [Fact]
    public async Task StockAdjustment_OfADeletedProduct_IsAnError()
    {
        var p = await _t.NewProduct(stock: 8);
        var stored = _log.Add(Stock(p, seen: 8, newStock: 20), type: "stock");
        await _t.Products.DeleteAsync(p.Id);

        var run = await _import.RunOnceAsync();

        Assert.Equal(new ImportRun(0, 1, true, null), run);
        Assert.Equal("Error", stored.Status);
        Assert.Contains("ya no existe", stored.Error);
        Assert.Equal("Rechazar", Assert.Single(await _t.AuditLog(AuditCategory.Stock), a => a.Action == "Rechazar").Action);
    }

    [Theory]
    [InlineData(1, 8, 8, "no cambia")]
    [InlineData(2, 8, 20, "Formato")]
    public async Task StockAdjustment_Invalid_IsAnError(int formatVersion, int seen, int newStock, string expected)
    {
        var p = await _t.NewProduct(stock: 8);
        var stored = _log.Add(Stock(p, seen, newStock, formatVersion: formatVersion), type: "stock");

        await _import.RunOnceAsync();

        Assert.Equal("Error", stored.Status);
        Assert.Contains(expected, stored.Error);
        Assert.Equal(8, await _t.Stock(p.Id));
    }

    [Fact]
    public async Task StockAdjustment_WhoseDeltaDoesNotMatch_IsAnError()
    {
        var p = await _t.NewProduct(stock: 8);
        var stored = _log.Add(new
        {
            formatVersion = 1, productId = p.Id, name = p.Name, seenStock = 8, newStock = 20, delta = 5
        }, type: "stock");

        await _import.RunOnceAsync();

        Assert.Equal("Error", stored.Status);
        Assert.Equal(8, await _t.Stock(p.Id));
    }

    // ---------- Product edits ----------

    private static object Edit(Product p, object changes, int? userId = null) => new
    {
        formatVersion = 1,
        productId = p.Id,
        name = p.Name,
        description = p.Description,
        userId,
        changes
    };

    [Fact]
    public async Task ProductEdit_AppliesTheChangedFieldsWhenTheyStillMatch()
    {
        var user = await _t.NewUser();
        var p = await _t.NewProduct("Pañal", cost: 100, price: 150, code: "A1");
        var stored = _log.Add(Edit(p, new
        {
            salePrice = new { seen = 150m, @new = 180m },
            name = new { seen = "Pañal", @new = "Pañal XG" },
            category = new { seen = (string?)null, @new = "BEBES" }
        }, user.Id), type: "productEdit");

        var run = await _import.RunOnceAsync();

        Assert.Equal(new ImportRun(1, 0, true, null), run);
        Assert.Equal("Aplicada", stored.Status);
        Assert.Equal(p.Id.ToString(), stored.ResultId);
        var read = (await _t.Products.GetByIdAsync(p.Id))!;
        Assert.Equal(("Pañal XG", 180m, "BEBES", 100m, "A1"), (read.Name, read.SalePrice, read.Category, read.PurchasePrice, read.Code));
        Assert.Equal(user.Id, read.LastUpdatedByUserId);
        var entry = Assert.Single(await _t.AuditLog(AuditCategory.Products), a => a.Action == "Editar desde el celular");
        Assert.Contains("Precio venta: $150.00 → $180.00", entry.Details);
        Assert.Equal("juana", entry.UserName);
        Assert.Equal(2, (await _t.Products.GetPriceHistoryAsync(p.Id)).Count);
    }

    [Fact]
    public async Task ProductEdit_WhenTheDesktopChangedTheField_TheDesktopWins()
    {
        var p = await _t.NewProduct("Pañal", price: 150);
        p.SalePrice = 170;
        await _t.Products.UpdateAsync(p);
        var stored = _log.Add(Edit(p, new { salePrice = new { seen = 150m, @new = 180m } }), type: "productEdit");

        var run = await _import.RunOnceAsync();

        Assert.Equal(new ImportRun(0, 1, true, null), run);
        Assert.Equal("Error", stored.Status);
        Assert.Contains("$150.00", stored.Error);
        Assert.Contains("$170.00", stored.Error);
        Assert.Equal(170m, (await _t.Products.GetByIdAsync(p.Id))!.SalePrice);
        Assert.Contains(await _t.AuditLog(AuditCategory.Products), a => a.Action == "Rechazar");
    }

    [Fact]
    public async Task ProductEdit_IgnoresChangesToOtherFields()
    {
        var p = await _t.NewProduct("Pañal", price: 150);
        p.Name = "Otro nombre";
        await _t.Products.UpdateAsync(p);
        _log.Add(Edit(p, new { salePrice = new { seen = 150m, @new = 180m } }), type: "productEdit");

        await _import.RunOnceAsync();

        var read = (await _t.Products.GetByIdAsync(p.Id))!;
        Assert.Equal(("Otro nombre", 180m), (read.Name, read.SalePrice));
    }

    [Fact]
    public async Task ProductEdit_IsAppliedEvenWithACountOpen()
    {
        var p = await _t.NewProduct("Pañal", price: 150);
        Assert.True((await _t.StockCounts.StartAsync()).ok);
        var stored = _log.Add(Edit(p, new { salePrice = new { seen = 150m, @new = 180m } }), type: "productEdit");

        await _import.RunOnceAsync();

        Assert.Equal("Aplicada", stored.Status);
    }

    [Theory]
    [InlineData("salePrice", -1, "mayor o igual a cero")]
    [InlineData("stock", 3, "no es un campo conocido")]
    public async Task ProductEdit_Invalid_IsAnError(string field, int value, string expected)
    {
        var p = await _t.NewProduct("Pañal", price: 150);
        var changes = new Dictionary<string, object> { [field] = new { seen = 150m, @new = value } };
        var stored = _log.Add(Edit(p, changes), type: "productEdit");

        await _import.RunOnceAsync();

        Assert.Equal("Error", stored.Status);
        Assert.Contains(expected, stored.Error);
    }

    [Fact]
    public async Task ProductEdit_ToACodeAnotherProductHas_IsAnError()
    {
        await _t.NewProduct("Toallitas", code: "B7");
        var p = await _t.NewProduct("Pañal", code: "A1");
        var stored = _log.Add(Edit(p, new { code = new { seen = "A1", @new = "b7" } }), type: "productEdit");

        await _import.RunOnceAsync();

        Assert.Equal("Error", stored.Status);
        Assert.Contains("Ya existe Toallitas con el código b7", stored.Error);
        Assert.Equal("A1", (await _t.Products.GetByIdAsync(p.Id))!.Code);
    }

    [Fact]
    public async Task ProductEdit_OfADeletedProduct_IsAnError()
    {
        var p = await _t.NewProduct("Pañal", price: 150);
        var stored = _log.Add(Edit(p, new { salePrice = new { seen = 150m, @new = 180m } }), type: "productEdit");
        await _t.Products.DeleteAsync(p.Id);

        await _import.RunOnceAsync();

        Assert.Contains("ya no existe", stored.Error);
    }

    // ---------- Product creates ----------

    private static object Create(string name = "Toallitas", string? code = "B7", int stock = 6, bool fromDistributor = false,
        int? userId = null, string description = "x80") => new
    {
        formatVersion = 1,
        code,
        name,
        category = "HIGIENE",
        description,
        purchasePrice = 900m,
        salePrice = 1500m,
        stock,
        minStock = 2,
        userId,
        fromDistributor
    };

    [Fact]
    public async Task ProductCreate_CreatesTheProductWithItsHistory()
    {
        var user = await _t.NewUser();
        var stored = _log.Add(Create(fromDistributor: true, userId: user.Id), type: "productCreate");

        var run = await _import.RunOnceAsync();

        Assert.Equal(new ImportRun(1, 0, true, null), run);
        await using var db = _t.Context();
        var p = await db.Products.SingleAsync();
        Assert.Equal(("B7", "Toallitas", "HIGIENE", "x80", 900m, 1500m, 6, 2),
            (p.Code, p.Name, p.Category, p.Description, p.PurchasePrice, p.SalePrice, p.Stock, p.MinStock));
        Assert.Equal(user.Id, p.LastUpdatedByUserId);
        Assert.Equal(p.Id.ToString(), stored.ResultId);
        Assert.Single(await _t.Products.GetPriceHistoryAsync(p.Id));
        var created = Assert.Single(await _t.AuditLog(AuditCategory.Products), a => a.Action == "Crear desde el celular");
        Assert.Contains("distribuidor", created.Details);
        Assert.Contains(await _t.AuditLog(AuditCategory.Stock), a => a.Action == "Stock inicial" && a.UserName == "juana");
    }

    [Theory]
    [InlineData(true, "x80")]
    [InlineData(false, "x80 UxB: 2 | UxD: 1")]
    public async Task ProductCreate_FromTheDistributor_DropsThePackingData(bool fromDistributor, string saved)
    {
        // Older phone versions copy "UxB: n | UxD: n"; only a product taken from the catalog loses it.
        _log.Add(Create(fromDistributor: fromDistributor, description: "x80 UxB: 2 | UxD: 1"), type: "productCreate");

        await _import.RunOnceAsync();

        await using var db = _t.Context();
        Assert.Equal(saved, (await db.Products.SingleAsync()).Description);
    }

    [Fact]
    public async Task ProductCreate_WithACodeThatExists_IsAnErrorAndCreatesNothing()
    {
        await _t.NewProduct("Toallitas viejas", code: " b7 ");
        var stored = _log.Add(Create(code: "B7"), type: "productCreate");

        await _import.RunOnceAsync();

        Assert.Equal("Error", stored.Status);
        Assert.Contains("Ya existe Toallitas viejas con el código B7", stored.Error);
        await using var db = _t.Context();
        Assert.Equal(1, await db.Products.CountAsync());
    }

    [Fact]
    public async Task ProductCreate_WithoutCode_IsCreatedEvenIfTheNameExists()
    {
        await _t.NewProduct("Toallitas");
        _log.Add(Create(code: null), type: "productCreate");

        await _import.RunOnceAsync();

        await using var db = _t.Context();
        Assert.Equal(2, await db.Products.CountAsync());
    }

    [Fact]
    public async Task ProductCreate_IsNotAppliedTwice()
    {
        var stored = _log.Add(Create(), type: "productCreate");
        _log.FailOnMarkApplied = new HttpRequestException("sin red");

        await _import.RunOnceAsync();
        _log.FailOnMarkApplied = null;
        await _import.RunOnceAsync();

        await using var db = _t.Context();
        Assert.Equal(1, await db.Products.CountAsync());
        Assert.Equal("Aplicada", stored.Status);
    }

    [Fact]
    public async Task ProductCreate_WithoutName_IsAnError()
    {
        var stored = _log.Add(Create(name: " "), type: "productCreate");

        await _import.RunOnceAsync();

        Assert.Equal("Error", stored.Status);
    }

    [Theory]
    [InlineData(2, 0, "Ventas sincronizadas")]
    [InlineData(0, 1, "Stock sincronizado")]
    [InlineData(1, 1, "Cambios del celular sincronizados")]
    public void SyncedNotice_NamesWhatCameIn(int sales, int stock, string expected) =>
        Assert.Equal(expected, EventImportService.SyncedNotice(sales, stock));

    [Fact]
    public void SyncedNotice_ForProducts() =>
        Assert.Equal("Productos sincronizados", EventImportService.SyncedNotice(0, 0, 2));

    [Fact]
    public async Task InvalidEvent_DoesNotBlockTheNextOnes()
    {
        var p = await _t.NewProduct(stock: 10);
        _log.Add(Payload(p, total: 1m));
        var valid = _log.Add(Payload(p));

        var run = await _import.RunOnceAsync();

        Assert.Equal((1, 1), (run.Applied, run.Rejected));
        Assert.Equal("Aplicada", valid.Status);
    }

    [Fact]
    public async Task EventCancelledAfterBeingListed_IsSkipped()
    {
        var p = await _t.NewProduct(stock: 10);
        var stored = _log.Add(Payload(p));
        _log.AfterList = _ => stored.Status = "Cancelada";

        var run = await _import.RunOnceAsync();

        Assert.Equal(new ImportRun(0, 0, true, null), run);
        Assert.Equal(10, await _t.Stock(p.Id));
    }

    [Fact]
    public async Task ConnectionFailure_IsReportedInTheResultAndDoesNotThrow()
    {
        _log.FailOnList = new HttpRequestException("sin internet");

        var run = await _import.RunOnceAsync();

        Assert.False(run.Drained);
        Assert.Equal("sin internet", run.Problem);
    }

    [Fact]
    public async Task ConnectionFailure_DoesNotShowAnErrorToTheUser_ButAKeyProblemDoesOnce()
    {
        var shown = new List<ErrorNotice>();
        void Handler(ErrorNotice n) => shown.Add(n);
        ErrorHub.ErrorOccurred += Handler;
        try
        {
            _log.FailOnList = new HttpRequestException("sin internet");
            await _import.RunOnceAsync();
            Assert.Empty(shown);

            _log.FailOnList = new EventLogException("UNAUTHORIZED", "Clave inválida.");
            await _import.RunOnceAsync();
            _log.FailOnList = new EventLogException("UNAUTHORIZED", "Clave inválida.");
            await _import.RunOnceAsync();

            Assert.Single(shown);
        }
        finally
        {
            ErrorHub.ErrorOccurred -= Handler;
        }
    }

    [Fact]
    public async Task WithoutConfiguration_DoesNothingAndDoesNotBlock()
    {
        var import = new EventImportService(_t.Sales, _t.Products, _t.Customers, _t.Audit, client: null);

        Assert.Equal(new ImportRun(0, 0, true, null), await import.RunOnceAsync());
    }

    [Fact]
    public async Task NotifiesTheScreens_OnlyWhenSomethingWasApplied()
    {
        var p = await _t.NewProduct();
        var changes = 0;
        void Handler() => changes++;
        AppNotices.SalesChanged += Handler;
        try
        {
            await _import.RunOnceAsync();
            Assert.Equal(0, changes);

            _log.Add(Payload(p));
            await _import.RunOnceAsync();
            Assert.Equal(1, changes);
        }
        finally
        {
            AppNotices.SalesChanged -= Handler;
        }
    }

    [Fact]
    public async Task SeveralSales_ShowASingleNotice()
    {
        var p = await _t.NewProduct(stock: 10);
        _log.Add(Payload(p));
        _log.Add(Payload(p));
        var notices = new List<AppNotice>();
        void Handler(AppNotice n) => notices.Add(n);
        AppNotices.Raised += Handler;
        try
        {
            await _import.RunOnceAsync();
            await _import.RunOnceAsync();
        }
        finally
        {
            AppNotices.Raised -= Handler;
        }

        var notice = Assert.Single(notices);
        Assert.Equal(("Ventas sincronizadas", "", false), (notice.Title, notice.Message, notice.IsWarning));
    }

    [Fact]
    public async Task SalesList_MarksTheOnesFromThePhone()
    {
        var p = await _t.NewProduct(stock: 10);
        var desktop = await _t.Sell(p);
        _log.Add(Payload(p));
        await _import.RunOnceAsync();

        var sales = await _t.Sales.GetAllAsync();

        Assert.False(sales.Single(s => s.Id == desktop.Id).FromPhone);
        Assert.True(sales.Single(s => s.Id != desktop.Id).FromPhone);
    }

    // ---------- HTTP client ----------

    private sealed class StubHandler(string response, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }

    private static HttpEventLogClient Client(StubHandler handler) =>
        new(new HttpClient(handler), "https://script.test/exec", "clave");

    [Fact]
    public async Task Client_ListsOnlyWhatIsPending_WithItsKey()
    {
        var handler = new StubHandler("""
            {"ok":true,"total":1,"events":[{"id":"a","type":"sale","payload":{"total":5},"status":"Pendiente","revision":1,"createdBy":"juana","createdAt":"x"}]}
            """);

        var events = await Client(handler).ListPendingAsync(CancellationToken.None);

        var e = Assert.Single(events);
        Assert.Equal(("a", "sale", "juana"), (e.Id, e.Type, e.CreatedBy));
        Assert.Equal(5, e.Payload.GetProperty("total").GetInt32());
        Assert.Contains("\"key\":\"clave\"", handler.LastBody);
        Assert.Contains("\"action\":\"list\"", handler.LastBody);
        Assert.Contains("[\"Pendiente\",\"Aplicando\"]", handler.LastBody);
    }

    [Fact]
    public async Task Client_ApiError_KeepsItsCode()
    {
        var handler = new StubHandler("""{"ok":false,"error":{"code":"INVALID_STATE","message":"No."}}""");

        var ex = await Assert.ThrowsAsync<EventLogException>(() => Client(handler).ClaimAsync("a", CancellationToken.None));

        Assert.Equal("INVALID_STATE", ex.Code);
    }

    [Fact]
    public async Task Client_HtmlInsteadOfJson_IsABadResponse()
    {
        var handler = new StubHandler("<html>login</html>");

        var ex = await Assert.ThrowsAsync<EventLogException>(() => Client(handler).ListPendingAsync(CancellationToken.None));

        Assert.Equal("BAD_RESPONSE", ex.Code);
    }

    [Fact]
    public async Task Client_MarkApplied_SendsTheResult()
    {
        var handler = new StubHandler("""{"ok":true,"duplicate":false}""");

        await Client(handler).MarkAppliedAsync("a", "123", CancellationToken.None);

        Assert.Contains("\"action\":\"markApplied\"", handler.LastBody);
        Assert.Contains("\"resultId\":\"123\"", handler.LastBody);
    }
}
