using Microsoft.EntityFrameworkCore;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.Services;

public class InsightsServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    private static readonly DateTime Now = new(2026, 6, 30, 18, 0, 0);

    private Task<InsightsReport> Report(DateTime? from = null, DateTime? to = null, int deadDays = 60) =>
        _t.Insights.BuildAsync(from, to, deadDays, now: Now);

    [Fact]
    public async Task Summary_CountsValidSalesOnly_AndSharesTheDiscount()
    {
        var a = await _t.NewProduct("PAÑAL MARCA", description: "G x 60", stock: 50, cost: 80, price: 100);
        var b = await _t.NewProduct("TOALLAS HUMEDAS MARCA", stock: 50, cost: 30, price: 50);
        await _t.Sales.CreateSaleAsync(new Sale
        {
            Date = new DateTime(2026, 6, 5, 11, 0, 0),
            DiscountAmount = 30,
            Items = [TestDb.Item(a, 2, PaymentType.MercadoPago), TestDb.Item(b, 2)]
        });
        var voided = await _t.Sell(a, 5, date: new DateTime(2026, 6, 6));
        await _t.Sales.VoidSaleAsync(voided.Id);

        var r = await Report();

        Assert.Equal(1, r.Summary.Sales);
        Assert.Equal(4, r.Summary.Units);
        Assert.Equal(270m, r.Summary.Revenue);        // 200 + 100 - 30
        Assert.Equal(270m - 220m, r.Summary.Profit);   // cost 160 + 60
        // The $30 discount is shared 2/3 for the diapers ($200 of $300) and 1/3 for the wipes.
        var diapers = r.ByType.Single(t => t.Key == ProductClassifier.BabyDiaper);
        Assert.Equal(180m, diapers.Revenue);
        Assert.Equal(1m, diapers.MercadoPagoShare);
        Assert.Equal(90m, r.ByType.Single(t => t.Key == "Toallitas húmedas").Revenue);
    }

    [Fact]
    public async Task Range_FiltersTheSales()
    {
        var p = await _t.NewProduct("PAÑAL MARCA", description: "M x 50", stock: 50);
        await _t.Sell(p, 1, date: new DateTime(2026, 5, 20));
        await _t.Sell(p, 2, date: new DateTime(2026, 6, 10));

        var r = await Report(from: new DateTime(2026, 6, 1), to: new DateTime(2026, 6, 30));

        Assert.Equal(2, r.Summary.Units);
        Assert.Equal(new DateTime(2026, 6, 1), r.From);
        Assert.Equal(new DateTime(2026, 6, 30), r.To);
    }

    [Fact]
    public async Task Families_AddAllSizes_AndDeletedProductsByTheirSnapshot()
    {
        var g = await _t.NewProduct("DUFFY COTTON", description: "G x 32", stock: 10);
        var xg = await _t.NewProduct("DUFFY COTTON", description: "XG x 28", stock: 10);
        var old = await _t.NewProduct("DUFFY COTTON", description: "P x 40", stock: 10);
        await _t.Sell(g, 1, date: new DateTime(2026, 6, 1));
        await _t.Sell(xg, 2, date: new DateTime(2026, 6, 2));
        await _t.Sell(old, 3, date: new DateTime(2026, 6, 3));
        await _t.Products.DeleteAsync(old.Id);

        var r = await Report();

        var family = Assert.Single(r.Families);
        Assert.Equal("DUFFY COTTON", family.Key);
        Assert.Equal(6, family.Units);
        Assert.Equal(["P", "G", "XG"], r.BabySizes.Select(s => s.Key));
        Assert.Equal(0.5m, r.BabySizes.Single(s => s.Key == "P").UnitShare);
    }

    [Fact]
    public async Task MonthMoments_AreUnitsPerCalendarDay()
    {
        var p = await _t.NewProduct("PAÑAL MARCA", description: "G x 60", stock: 100);
        await _t.Sell(p, 10, date: new DateTime(2026, 6, 5));
        await _t.Sell(p, 10, date: new DateTime(2026, 6, 25));

        var r = await Report(from: new DateTime(2026, 6, 1), to: new DateTime(2026, 6, 30));

        Assert.Equal([10, 10, 10], r.MonthMoments.Select(m => m.Days));
        Assert.Equal([1m, 0m, 1m], r.MonthMoments.Select(m => m.UnitsPerDay));
        Assert.Equal(1m, r.MonthMoments[0].BabyDiaperUnitsPerDay);
    }

    [Fact]
    public async Task WeekdaysAndHours()
    {
        var p = await _t.NewProduct("PAÑAL MARCA", stock: 100);
        await _t.Sell(p, 3, date: new DateTime(2026, 6, 1, 11, 15, 0)); // Monday
        await _t.Sell(p, 1, date: new DateTime(2026, 6, 6, 18, 40, 0)); // Saturday

        var r = await Report();

        Assert.Equal(3, r.UnitsByWeekday[0]);
        Assert.Equal(1, r.UnitsByWeekday[5]);
        Assert.Equal(1, r.SalesByHour[11]);
        Assert.Equal(1, r.SalesByHour[18]);
    }

    [Fact]
    public async Task Coverage_OutOfStockFirst_ThenFewestDays()
    {
        var gone = await _t.NewProduct("PAÑAL A", stock: 2);
        var low = await _t.NewProduct("PAÑAL B", stock: 13);
        var fine = await _t.NewProduct("PAÑAL C", stock: 100);
        var once = await _t.NewProduct("PAÑAL D", stock: 1);
        await _t.Sell(gone, 2, date: new DateTime(2026, 6, 10));   // stock 0
        await _t.Sell(low, 6, date: new DateTime(2026, 6, 10));
        await _t.Sell(low, 6, date: new DateTime(2026, 6, 20));    // 1 left; 12 in 60 days = 0.2 a day -> 5 days
        await _t.Sell(fine, 2, date: new DateTime(2026, 6, 10));
        await _t.Sell(once, 1, date: new DateTime(2026, 6, 10));   // sold once: not enough

        var r = await Report();

        Assert.Equal(["PAÑAL A", "PAÑAL B", "PAÑAL C"], r.Coverage.Select(c => c.Name));
        Assert.Equal(CoverageStatus.OutOfStock, r.Coverage[0].Status);
        Assert.Equal(CoverageStatus.Low, r.Coverage[1].Status);
        Assert.Equal(5m, r.Coverage[1].DaysLeft);
        Assert.Equal(CoverageStatus.Ok, r.Coverage[2].Status);
        Assert.Equal(1, r.Summary.OutOfStockSellers);
    }

    [Fact]
    public async Task DeadStock_WithStockAndNoRecentSales_ValuedAtCost()
    {
        var never = await _t.NewProduct("PAÑAL NUNCA", stock: 4, cost: 1000);
        var old = await _t.NewProduct("PAÑAL VIEJO", stock: 2, cost: 500);
        var recent = await _t.NewProduct("PAÑAL NUEVO", stock: 5, cost: 100);
        await _t.NewProduct("PAÑAL VACIO", stock: 0, cost: 100);
        await _t.Sell(old, 1, date: new DateTime(2026, 4, 1));
        await _t.Sell(recent, 1, date: new DateTime(2026, 6, 20));

        var r = await Report();

        Assert.Equal(["PAÑAL NUNCA", "PAÑAL VIEJO"], r.DeadStock.Select(d => d.Name));
        Assert.Null(r.DeadStock[0].LastSale);
        Assert.Equal(new DateTime(2026, 4, 1), r.DeadStock[1].LastSale!.Value.Date);
        Assert.Equal(4000m + 500m, r.Summary.DeadStockValue);
        Assert.Equal(4500m, Assert.Single(r.DeadStockByType).Value);
    }

    [Fact]
    public async Task DeadStock_DaysAreConfigurable()
    {
        var p = await _t.NewProduct("PAÑAL", stock: 3);
        await _t.Sell(p, 1, date: new DateTime(2026, 6, 10));

        Assert.Empty((await Report(deadDays: 60)).DeadStock);
        Assert.Single((await Report(deadDays: 10)).DeadStock);
    }

    [Fact]
    public async Task Customers_ShareRecurrenceAndBabyStage()
    {
        var marta = (await _t.Customers.AddAsync(new Customer { Name = "Marta" })).customer!;
        var big = await _t.NewProduct("PAÑAL MARCA", description: "XXG x 50", stock: 20);
        var small = await _t.NewProduct("PAÑAL MARCA", description: "M x 68", stock: 20);
        await _t.Sell(small, 1, date: new DateTime(2026, 5, 1), customerId: marta.Id);
        await _t.Sell(big, 1, date: new DateTime(2026, 5, 31), customerId: marta.Id);
        await _t.Sell(big, 1, date: new DateTime(2026, 6, 30, 10, 0, 0), customerId: marta.Id);
        await _t.Sell(big, 1, date: new DateTime(2026, 6, 15));

        var r = await Report();

        Assert.Equal(3, r.Summary.SalesWithCustomer);
        Assert.Equal(0.75m, r.Summary.CustomerShare);
        Assert.Equal(1, r.Summary.RecurrentCustomers);
        var c = Assert.Single(r.Customers);
        Assert.Equal("Marta", c.Name);
        Assert.Equal(3, c.Purchases);
        Assert.Equal(30m, Math.Round(c.AverageDaysBetween!.Value));
        Assert.StartsWith("Bebé grande", c.BabyStage); // by the latest size bought
    }

    [Fact]
    public async Task ZeroCostItems_AreListedAsDataToFix()
    {
        var p = await _t.NewProduct("body bebe", stock: 5, cost: 0, price: 9000);
        await _t.Sell(p, 1, date: new DateTime(2026, 6, 10));

        var r = await Report();

        Assert.Equal(1, r.Summary.ZeroCostItems);
        Assert.Equal(["body bebe"], r.ZeroCostProducts);
    }

    [Fact]
    public async Task NoSales_DoesNotFail()
    {
        var r = await Report();

        Assert.Equal(0, r.Summary.Sales);
        Assert.Equal(0m, r.Summary.CustomerShare);
        Assert.Empty(r.ByType);
        Assert.Equal(Now.Date, r.To);
    }
}

public class StockSnapshotServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    private async Task<List<StockSnapshot>> Snapshots()
    {
        await using var db = _t.Context();
        return await db.StockSnapshots.AsNoTracking().OrderBy(s => s.Date).ThenBy(s => s.ProductId).ToListAsync();
    }

    [Fact]
    public async Task SavesOneRowPerProduct_OncePerDay()
    {
        var a = await _t.NewProduct("A", stock: 4, cost: 10, price: 15);
        await _t.NewProduct("B", stock: 0);
        var morning = new DateTime(2026, 6, 1, 9, 0, 0);

        Assert.Equal(2, await _t.Snapshots.TakeIfDueAsync(morning));
        Assert.Equal(0, await _t.Snapshots.TakeIfDueAsync(morning.AddHours(8)));

        var rows = await Snapshots();
        Assert.Equal(2, rows.Count);
        var first = rows.Single(r => r.ProductId == a.Id);
        Assert.Equal((new DateTime(2026, 6, 1), 4, 10m, 15m), (first.Date, first.Stock, first.PurchasePrice, first.SalePrice));
    }

    [Fact]
    public async Task NextDay_SavesTheNewStock()
    {
        var a = await _t.NewProduct("A", stock: 4);
        await _t.Snapshots.TakeIfDueAsync(new DateTime(2026, 6, 1, 9, 0, 0));
        await _t.Sell(a, 3);

        await _t.Snapshots.TakeIfDueAsync(new DateTime(2026, 6, 2, 0, 5, 0));

        Assert.Equal([4, 1], (await Snapshots()).Select(r => r.Stock));
    }

    [Fact]
    public async Task CalledTogether_DoesNotDuplicate()
    {
        await _t.NewProduct("A");
        var day = new DateTime(2026, 6, 1, 9, 0, 0);

        await Task.WhenAll(_t.Snapshots.TakeIfDueAsync(day), _t.Snapshots.TakeIfDueAsync(day));

        Assert.Single(await Snapshots());
    }
}
