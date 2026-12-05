using Microsoft.EntityFrameworkCore;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.Services;

public class StockCountServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    private async Task<StockCount> Iniciar()
    {
        var (ok, error) = await _t.StockCounts.StartAsync();
        Assert.True(ok, error);
        return (await _t.StockCounts.GetInProgressAsync())!;
    }

    private async Task EnterDifference(StockCountItem item, int difference, string? note = null)
    {
        item.Difference = difference;
        item.Verified = true;
        item.Note = note;
        await _t.StockCounts.SaveItemAsync(item);
    }

    [Fact]
    public async Task Start_SnapshotsAllProductsIncludingOutOfStock()
    {
        await _t.NewProduct("A", stock: 5, cost: 10, code: "C1", category: "Cat", description: "Desc");
        await _t.NewProduct("B", stock: 0);

        var arqueo = await Iniciar();

        Assert.True(arqueo.IsInProgress);
        Assert.Equal(2, arqueo.Items.Count);
        var a = arqueo.Items.Single(i => i.ProductName == "A");
        Assert.Equal(("C1", "Cat", "Desc", 5, 10m), (a.Code, a.Category, a.ProductDescription, a.SystemStock, a.PurchasePrice));
        Assert.False(a.Verified);
        Assert.Equal(0, a.Difference);
    }

    [Fact]
    public async Task Start_StoresWhoStartedAndLogs()
    {
        await _t.NewProduct();
        var u = await _t.NewUser("juana");
        _t.Auth.SignIn(u);

        var arqueo = await Iniciar();

        Assert.Equal("juana", arqueo.StartedBy);
        var log = Assert.Single(await _t.AuditLog(AuditCategory.StockCounts));
        Assert.Equal("Iniciar", log.Action);
        Assert.Equal((AuditEntity.StockCount, arqueo.Id), (log.EntityType, log.EntityId));
    }

    [Fact]
    public async Task Start_OnlyOneCanBeInProgress()
    {
        await _t.NewProduct();
        await Iniciar();

        var (ok, error) = await _t.StockCounts.StartAsync();

        Assert.False(ok);
        Assert.Contains("en curso", error);
    }

    [Fact]
    public async Task Start_WithoutProducts_Fails()
    {
        var (ok, error) = await _t.StockCounts.StartAsync();

        Assert.False(ok);
        Assert.Contains("No hay productos", error);
        Assert.Null(await _t.StockCounts.GetInProgressAsync());
    }

    [Fact]
    public async Task NoCountInProgress_ReturnsNull()
    {
        Assert.Null(await _t.StockCounts.GetInProgressAsync());
    }

    [Fact]
    public async Task Items_SortedByCategoryAndName_NoCategoryLast()
    {
        await _t.NewProduct("Z", category: "Beta");
        await _t.NewProduct("A", category: "Beta");
        await _t.NewProduct("M", category: "Alfa");
        await _t.NewProduct("B", category: null);
        await _t.NewProduct("C", category: "");

        var arqueo = await Iniciar();

        Assert.Equal(["M", "A", "Z", "B", "C"], arqueo.Items.Select(i => i.ProductName));
    }

    [Fact]
    public async Task SaveItem_PersistsSoItCanBeResumed()
    {
        await _t.NewProduct();
        var arqueo = await Iniciar();

        await EnterDifference(arqueo.Items[0], -3, "  rotos  ");

        var resumed = await _t.StockCounts.GetInProgressAsync();
        var item = resumed!.Items[0];
        Assert.True(item.Verified);
        Assert.Equal(-3, item.Difference);
        Assert.Equal("rotos", item.Note);
    }

    [Fact]
    public async Task SaveItem_BlankNote_BecomesNull()
    {
        await _t.NewProduct();
        var arqueo = await Iniciar();

        await EnterDifference(arqueo.Items[0], 0, "   ");

        Assert.Null((await _t.StockCounts.GetInProgressAsync())!.Items[0].Note);
    }

    [Fact]
    public async Task SaveItem_DoesNotTouchStockUntilFinished()
    {
        var p = await _t.NewProduct(stock: 10);
        var arqueo = await Iniciar();

        await EnterDifference(arqueo.Items[0], -3);

        Assert.Equal(10, await _t.Stock(p.Id));
    }

    [Fact]
    public async Task SaveItem_FinishedCount_CannotBeChanged()
    {
        await _t.NewProduct();
        var arqueo = await Iniciar();
        await _t.StockCounts.FinishAsync(arqueo.Id);

        await EnterDifference(arqueo.Items[0], -3, "tarde");

        var item = (await _t.StockCounts.GetFinishedAsync())[0].Items[0];
        Assert.Equal(0, item.Difference);
        Assert.Null(item.Note);
    }

    [Fact]
    public async Task Finish_AppliesMissingAndExtraToStock()
    {
        var missing = await _t.NewProduct("Falta", stock: 10);
        var extra = await _t.NewProduct("Sobra", stock: 10);
        var same = await _t.NewProduct("Igual", stock: 10);
        var arqueo = await Iniciar();
        await EnterDifference(arqueo.Items.Single(i => i.ProductName == "Falta"), -3);
        await EnterDifference(arqueo.Items.Single(i => i.ProductName == "Sobra"), 2);

        var (ok, _) = await _t.StockCounts.FinishAsync(arqueo.Id);

        Assert.True(ok);
        Assert.Equal(7, await _t.Stock(missing.Id));
        Assert.Equal(12, await _t.Stock(extra.Id));
        Assert.Equal(10, await _t.Stock(same.Id));
    }

    [Fact]
    public async Task Finish_SaleDuringCountIsNotLost()
    {
        // The difference is added to the CURRENT stock: it is not overwritten with the counted value.
        var p = await _t.NewProduct(stock: 10);
        var arqueo = await Iniciar();
        await EnterDifference(arqueo.Items[0], -2);

        await _t.Sell(p, 3); // ends at 7

        await _t.StockCounts.FinishAsync(arqueo.Id);

        Assert.Equal(5, await _t.Stock(p.Id));
    }

    [Fact]
    public async Task Finish_StockNeverGoesNegative()
    {
        var p = await _t.NewProduct(stock: 2);
        var arqueo = await Iniciar();
        await EnterDifference(arqueo.Items[0], -5);

        await _t.StockCounts.FinishAsync(arqueo.Id);

        Assert.Equal(0, await _t.Stock(p.Id));
    }

    [Fact]
    public async Task Finish_DeletedProduct_DoesNotFailAndIsNoted()
    {
        var p = await _t.NewProduct("Borrado", stock: 2);
        var arqueo = await Iniciar();
        await EnterDifference(arqueo.Items[0], -1);
        await _t.Products.DeleteAsync(p.Id);

        var (ok, _) = await _t.StockCounts.FinishAsync(arqueo.Id);

        Assert.True(ok);
        var log = (await _t.AuditLog(AuditCategory.StockCounts)).Last();
        Assert.Contains("Sin ajustar (el producto ya no existe): Borrado", log.Details);
        Assert.DoesNotContain(await _t.AuditLog(AuditCategory.Stock), l => l.Action == "Ajuste por arqueo");
    }

    [Fact]
    public async Task Finish_LogsSummaryAndOneAdjustmentPerProduct()
    {
        var u = await _t.NewUser("juana");
        _t.Auth.SignIn(u);
        var p = await _t.NewProduct("Pañal", stock: 10, cost: 100, description: "M");
        await _t.NewProduct("Sin cambio");
        var arqueo = await Iniciar();
        await EnterDifference(arqueo.Items.Single(i => i.ProductName == "Pañal"), -3, "rotos");

        await _t.StockCounts.FinishAsync(arqueo.Id);

        var closing = (await _t.AuditLog(AuditCategory.StockCounts)).Last();
        Assert.Equal("Finalizar", closing.Action);
        Assert.Contains("faltan 3 u, sobran 0 u", closing.Description);
        Assert.Contains("Faltantes: 3 u ($300.00 a costo)", closing.Details);
        Assert.Contains("-3 Pañal - M — rotos", closing.Details);

        var adjustment = Assert.Single(await _t.AuditLog(AuditCategory.Stock), l => l.Action == "Ajuste por arqueo");
        Assert.Equal((AuditEntity.Product, p.Id), (adjustment.EntityType, adjustment.EntityId));
        Assert.Contains("10 → 7", adjustment.Details);
        Assert.Contains("Nota: rotos", adjustment.Details);

        var final = (await _t.StockCounts.GetFinishedAsync())[0];
        Assert.False(final.IsInProgress);
        Assert.Equal("juana", final.FinishedBy);
    }

    [Fact]
    public async Task Finish_Twice_DoesNotApplyDifferencesTwice()
    {
        var p = await _t.NewProduct(stock: 10);
        var arqueo = await Iniciar();
        await EnterDifference(arqueo.Items[0], -1);
        await _t.StockCounts.FinishAsync(arqueo.Id);

        var (ok, error) = await _t.StockCounts.FinishAsync(arqueo.Id);

        Assert.False(ok);
        Assert.Contains("ya fue finalizado", error);
        Assert.Equal(9, await _t.Stock(p.Id));
    }

    [Fact]
    public async Task Finish_MissingCount_Fails()
    {
        Assert.False((await _t.StockCounts.FinishAsync(999)).ok);
    }

    [Fact]
    public async Task Finish_AllowsStartingAnother()
    {
        await _t.NewProduct();
        var arqueo = await Iniciar();
        await _t.StockCounts.FinishAsync(arqueo.Id);

        Assert.True((await _t.StockCounts.StartAsync()).ok);
    }

    [Fact]
    public async Task Discard_DeletesCountWithoutTouchingStockAndLogs()
    {
        var p = await _t.NewProduct(stock: 10);
        var arqueo = await Iniciar();
        await EnterDifference(arqueo.Items[0], -3);

        await _t.StockCounts.DiscardAsync(arqueo.Id);

        Assert.Null(await _t.StockCounts.GetInProgressAsync());
        Assert.Equal(10, await _t.Stock(p.Id));
        await using var db = _t.Context();
        Assert.Equal(0, await db.StockCountItems.CountAsync());
        Assert.Equal("Descartar", (await _t.AuditLog(AuditCategory.StockCounts)).Last().Action);
    }

    [Fact]
    public async Task Discard_FinishedCount_IsNotDeleted()
    {
        await _t.NewProduct();
        var arqueo = await Iniciar();
        await _t.StockCounts.FinishAsync(arqueo.Id);

        await _t.StockCounts.DiscardAsync(arqueo.Id);

        Assert.Single(await _t.StockCounts.GetFinishedAsync());
    }

    [Fact]
    public async Task FinishedCount_StaysReadableAfterProductEditOrDelete()
    {
        var p = await _t.NewProduct("Original", stock: 5);
        var arqueo = await Iniciar();
        await _t.StockCounts.FinishAsync(arqueo.Id);

        await _t.Products.DeleteAsync(p.Id);

        var item = (await _t.StockCounts.GetFinishedAsync())[0].Items[0];
        Assert.Equal(("Original", 5), (item.ProductName, item.SystemStock));
    }

    [Fact]
    public async Task Finished_NewestFirst()
    {
        await _t.NewProduct();
        var a = await Iniciar();
        await _t.StockCounts.FinishAsync(a.Id);
        await Task.Delay(5);
        var b = await Iniciar();
        await _t.StockCounts.FinishAsync(b.Id);

        Assert.Equal([b.Id, a.Id], (await _t.StockCounts.GetFinishedAsync()).Select(x => x.Id));
    }

    [Fact]
    public void Summary_ComputesMissingAndExtraInUnitsAndMoney()
    {
        var r = StockCountSummary.Of(new StockCount
        {
            Items =
            [
                new StockCountItem { Verified = true, Difference = -3, PurchasePrice = 100 },
                new StockCountItem { Verified = true, Difference = -1, PurchasePrice = 50 },
                new StockCountItem { Verified = true, Difference = 2, PurchasePrice = 10 },
                new StockCountItem { Verified = true, Difference = 0, PurchasePrice = 999 },
                new StockCountItem { Verified = false, Difference = 0, PurchasePrice = 999 }
            ]
        });

        Assert.Equal(new StockCountSummary(5, 4, 3, 4, 2, 350m, 20m), r);
    }

    [Fact]
    public void Summary_EmptyCount_AllZero()
    {
        Assert.Equal(new StockCountSummary(0, 0, 0, 0, 0, 0m, 0m), StockCountSummary.Of(new StockCount()));
    }

    [Theory]
    [InlineData(10, -3, 7)]
    [InlineData(10, 2, 12)]
    [InlineData(10, 0, 10)]
    public void Counted_IsSystemPlusDifference(int system, int difference, int expected)
    {
        Assert.Equal(expected, new StockCountItem { SystemStock = system, Difference = difference }.Counted);
    }
}
