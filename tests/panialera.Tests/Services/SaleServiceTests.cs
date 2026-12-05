using Microsoft.EntityFrameworkCore;
using panialera.Models;

namespace panialera.Tests.Services;

public class SaleServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    private static readonly DateTime Day = new(2026, 3, 10, 15, 30, 0);

    [Fact]
    public async Task CreateSale_SavesItemsAndReducesStock()
    {
        var a = await _t.NewProduct("A", stock: 10);
        var b = await _t.NewProduct("B", stock: 5);

        var sale = await _t.Sales.CreateSaleAsync(new Sale { Items = [TestDb.Item(a, 3), TestDb.Item(b, 2)] });

        Assert.Equal(7, await _t.Stock(a.Id));
        Assert.Equal(3, await _t.Stock(b.Id));
        var read = await _t.Sales.GetByIdAsync(sale.Id);
        Assert.Equal(2, read!.Items.Count);
        Assert.False(read.Voided);
    }

    [Fact]
    public async Task CreateSale_LogsFullDetails()
    {
        var c = (await _t.Customers.AddAsync(new Customer { Name = "Marta" })).customer!;
        var p = await _t.NewProduct("Pañal", description: "M", price: 100);

        var v = await _t.Sell(p, 2, PaymentType.MercadoPago, customerId: c.Id, discount: 50, reason: "Redondeo");

        var log = Assert.Single(await _t.AuditLog(AuditCategory.Sales));
        Assert.Equal("Registrar", log.Action);
        Assert.Equal((AuditEntity.Sale, v.Id), (log.EntityType, log.EntityId));
        Assert.Contains("por $150.00", log.Description);
        Assert.Contains("2 x Pañal - M @ $100.00 = $200.00", log.Details);
        Assert.Contains("Subtotal: $200.00", log.Details);
        Assert.Contains("Descuento (Redondeo): -$50.00", log.Details);
        Assert.Contains("Total: $150.00", log.Details);
        Assert.Contains("Pago: Mercado Pago", log.Details);
        Assert.Contains("Cliente: Marta", log.Details);
    }

    [Fact]
    public async Task CreateSale_LogsOneStockMovementPerItem()
    {
        var p = await _t.NewProduct(stock: 10);

        await _t.Sell(p, 4);

        var move = (await _t.AuditLog(AuditCategory.Stock)).Last();
        Assert.Equal("Salida por venta", move.Action);
        Assert.Equal("10 → 6", move.Details);
        Assert.Equal((AuditEntity.Product, p.Id), (move.EntityType, move.EntityId));
    }

    [Fact]
    public async Task CreateSale_ProductGone_SavesSaleWithoutMovement()
    {
        var p = await _t.NewProduct(stock: 0);
        await _t.Products.DeleteAsync(p.Id);

        var v = await _t.Sell(p);

        Assert.NotNull(await _t.Sales.GetByIdAsync(v.Id));
        Assert.Empty(await _t.AuditLog(AuditCategory.Stock));
    }

    [Fact]
    public async Task CreateSale_FailureDiscountingStock_DoesNotKeepTheSale()
    {
        var p = await _t.NewProduct(stock: 10);
        await using (var db = _t.Context())
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER FailStock BEFORE UPDATE ON Products BEGIN SELECT RAISE(ABORT, 'falla'); END");

        await Assert.ThrowsAnyAsync<Exception>(() => _t.Sell(p, 2));

        Assert.Empty(await _t.Sales.GetAllAsync());
        Assert.Empty(await _t.AuditLog(AuditCategory.Sales));
    }

    [Fact]
    public async Task Sale_KeepsPriceAtThatTimeEvenIfItChangesLater()
    {
        var p = await _t.NewProduct("Original", cost: 100, price: 150);
        var v = await _t.Sell(p);

        p.Name = "Renombrado";
        p.PurchasePrice = 500;
        p.SalePrice = 900;
        await _t.Products.UpdateAsync(p);

        var item = Assert.Single((await _t.Sales.GetByIdAsync(v.Id))!.Items);
        Assert.Equal("Original", item.ProductName);
        Assert.Equal(150m, item.SalePrice);
        var row = Assert.Single(await _t.Sales.GetProfitReportAsync());
        Assert.Equal(50m, row.TotalProfit);
    }

    [Fact]
    public async Task DeletingProduct_DoesNotAffectSalesOrReports()
    {
        var p = await _t.NewProduct("Se va", cost: 100, price: 150);
        var v = await _t.Sell(p, 2);

        await _t.Products.DeleteAsync(p.Id);

        var item = Assert.Single((await _t.Sales.GetByIdAsync(v.Id))!.Items);
        Assert.Equal("Se va", item.ProductName);
        var row = Assert.Single(await _t.Sales.GetProfitReportAsync());
        Assert.Equal(300m, row.TotalRevenue);
    }

    [Fact]
    public async Task Void_MarksSaleRestoresStockAndLogs()
    {
        var p = await _t.NewProduct(stock: 10);
        var v = await _t.Sell(p, 4);

        await _t.Sales.VoidSaleAsync(v.Id);

        Assert.True((await _t.Sales.GetByIdAsync(v.Id))!.Voided);
        Assert.Equal(10, await _t.Stock(p.Id));
        Assert.Contains(await _t.AuditLog(AuditCategory.Sales), l => l.Action == "Anular");
        var move = (await _t.AuditLog(AuditCategory.Stock)).Last();
        Assert.Equal("Reingreso por anulación", move.Action);
        Assert.Equal("6 → 10", move.Details);
    }

    [Fact]
    public async Task Void_Twice_DoesNotRestoreStockTwice()
    {
        var p = await _t.NewProduct(stock: 10);
        var v = await _t.Sell(p, 4);

        await _t.Sales.VoidSaleAsync(v.Id);
        await _t.Sales.VoidSaleAsync(v.Id);

        Assert.Equal(10, await _t.Stock(p.Id));
        Assert.Single(await _t.AuditLog(AuditCategory.Sales), l => l.Action == "Anular");
    }

    [Fact]
    public async Task Void_DeletedProduct_StillVoidsWithoutFailing()
    {
        var p = await _t.NewProduct();
        var v = await _t.Sell(p);
        await _t.Products.DeleteAsync(p.Id);

        await _t.Sales.VoidSaleAsync(v.Id);

        Assert.True((await _t.Sales.GetByIdAsync(v.Id))!.Voided);
    }

    [Fact]
    public async Task Void_MissingSale_DoesNothing()
    {
        await _t.Sales.VoidSaleAsync(999);
        Assert.Empty(await _t.AuditLog());
    }

    [Theory]
    [InlineData(5, 5, true)]
    [InlineData(5, 4, true)]
    [InlineData(5, 6, false)]
    public async Task ValidateStock(int stock, int requested, bool expected)
    {
        var p = await _t.NewProduct(stock: stock);
        Assert.Equal(expected, await _t.Sales.ValidateStockAsync(p.Id, requested));
    }

    [Fact]
    public async Task ValidateStock_MissingProduct_IsFalse()
    {
        Assert.False(await _t.Sales.ValidateStockAsync(999, 1));
    }

    [Fact]
    public async Task List_NewestFirst_WithUserCustomerAndItems()
    {
        var u = await _t.NewUser();
        var c = (await _t.Customers.AddAsync(new Customer { Name = "Marta" })).customer!;
        var p = await _t.NewProduct();
        var v1 = await _t.Sell(p);
        var v2 = await _t.Sell(p, userId: u.Id, customerId: c.Id);

        var sales = await _t.Sales.GetAllAsync();

        Assert.Equal([v2.Id, v1.Id], sales.Select(v => v.Id));
        Assert.Equal(u.Name, sales[0].User!.Name);
        Assert.Equal("Marta", sales[0].Customer!.Name);
        Assert.Single(sales[0].Items);
    }

    // ---------- Profit report ----------

    [Fact]
    public async Task ProfitReport_GroupsByProductAndSortsByProfit()
    {
        var small = await _t.NewProduct("Chico", cost: 10, price: 11);
        var large = await _t.NewProduct("Grande", cost: 10, price: 100);
        await _t.Sell(small, 2);
        await _t.Sell(small, 3);
        await _t.Sell(large);

        var rows = await _t.Sales.GetProfitReportAsync();

        Assert.Equal(["Grande", "Chico"], rows.Select(f => f.ProductName));
        var row = rows[1];
        Assert.Equal(5, row.UnitsSold);
        Assert.Equal(50m, row.TotalCost);
        Assert.Equal(55m, row.TotalRevenue);
        Assert.Equal(5m, row.TotalProfit);
    }

    [Fact]
    public async Task ProfitReport_IgnoresVoidedSales()
    {
        var p = await _t.NewProduct();
        var v = await _t.Sell(p);
        await _t.Sales.VoidSaleAsync(v.Id);

        Assert.Empty(await _t.Sales.GetProfitReportAsync());
    }

    [Fact]
    public async Task ProfitReport_DateFilter_IncludesWholeDayAtBothEnds()
    {
        var p = await _t.NewProduct();
        await _t.Sell(p, 1, date: new DateTime(2026, 3, 9, 23, 59, 59));
        await _t.Sell(p, 2, date: new DateTime(2026, 3, 10, 0, 0, 0));
        await _t.Sell(p, 4, date: new DateTime(2026, 3, 11, 23, 59, 59));
        await _t.Sell(p, 8, date: new DateTime(2026, 3, 12, 0, 0, 0));

        // The filters' times do not matter: days are compared.
        var rows = await _t.Sales.GetProfitReportAsync(new DateTime(2026, 3, 10, 12, 0, 0), new DateTime(2026, 3, 11, 1, 0, 0));

        Assert.Equal(6, Assert.Single(rows).UnitsSold);
    }

    [Fact]
    public async Task ProfitReport_FilterByProductSellerAndPayment()
    {
        var ana = await _t.NewUser("ana");
        var beto = await _t.NewUser("beto");
        var a = await _t.NewProduct("A");
        var b = await _t.NewProduct("B");
        await _t.Sell(a, 1, PaymentType.Cash, userId: ana.Id);
        await _t.Sell(a, 2, PaymentType.MercadoPago, userId: beto.Id);
        await _t.Sell(b, 4, PaymentType.Cash, userId: beto.Id);

        Assert.Equal(3, Assert.Single(await _t.Sales.GetProfitReportAsync(productId: a.Id)).UnitsSold);
        Assert.Equal(1, Assert.Single(await _t.Sales.GetProfitReportAsync(userId: ana.Id)).UnitsSold);
        Assert.Equal(2, Assert.Single(await _t.Sales.GetProfitReportAsync(paymentType: PaymentType.MercadoPago)).UnitsSold);
        Assert.Equal(2, (await _t.Sales.GetProfitReportAsync(userId: beto.Id)).Count);
        Assert.Empty(await _t.Sales.GetProfitReportAsync(productId: b.Id, paymentType: PaymentType.MercadoPago));
    }

    [Fact]
    public async Task ProfitReport_ProfitIsComputedBeforeDiscount()
    {
        var p = await _t.NewProduct(cost: 100, price: 150);
        await _t.Sell(p, discount: 30);

        Assert.Equal(50m, Assert.Single(await _t.Sales.GetProfitReportAsync()).TotalProfit);
    }

    // ---------- Discount report ----------

    [Fact]
    public async Task DiscountReport_GroupsByReasonAndSortsByTotal()
    {
        var p = await _t.NewProduct();
        await _t.Sell(p, discount: 10, reason: "Redondeo");
        await _t.Sell(p, discount: 5, reason: "  Redondeo ");
        await _t.Sell(p, discount: 40, reason: null);
        await _t.Sell(p, discount: 2, reason: "   ");

        var rows = await _t.Sales.GetDiscountReportAsync();

        Assert.Equal(["Sin motivo", "Redondeo"], rows.Select(f => f.Reason));
        Assert.Equal((2, 42m), (rows[0].Count, rows[0].Total));
        Assert.Equal((2, 15m), (rows[1].Count, rows[1].Total));
    }

    [Fact]
    public async Task DiscountReport_IgnoresSalesWithoutDiscountAndVoided()
    {
        var p = await _t.NewProduct();
        await _t.Sell(p);
        var voided = await _t.Sell(p, discount: 10);
        await _t.Sales.VoidSaleAsync(voided.Id);

        Assert.Empty(await _t.Sales.GetDiscountReportAsync());
    }

    [Fact]
    public async Task DiscountReport_ComparesAmountsAsNumbersNotText()
    {
        // SQLite stores decimals as text: 0.50 and 1000 must still compare as > 0.
        var p = await _t.NewProduct();
        await _t.Sell(p, discount: 0.5m, reason: "A");
        await _t.Sell(p, discount: 1000m, reason: "B");

        Assert.Equal(["B", "A"], (await _t.Sales.GetDiscountReportAsync()).Select(f => f.Reason));
    }

    [Fact]
    public async Task DiscountReport_FilterByDateSellerAndPayment()
    {
        var ana = await _t.NewUser("ana");
        var p = await _t.NewProduct();
        await _t.Sell(p, payment: PaymentType.Cash, date: Day, userId: ana.Id, discount: 1, reason: "Efectivo");
        await _t.Sell(p, payment: PaymentType.MercadoPago, date: Day.AddDays(5), discount: 2, reason: "MP");

        Assert.Equal("Efectivo", Assert.Single(await _t.Sales.GetDiscountReportAsync(to: Day.Date)).Reason);
        Assert.Equal("MP", Assert.Single(await _t.Sales.GetDiscountReportAsync(from: Day.AddDays(1))).Reason);
        Assert.Equal("Efectivo", Assert.Single(await _t.Sales.GetDiscountReportAsync(userId: ana.Id)).Reason);
        Assert.Equal("MP", Assert.Single(await _t.Sales.GetDiscountReportAsync(paymentType: PaymentType.MercadoPago)).Reason);
    }

    // ── Editing a saved sale: only the payment type and the customer ──

    [Fact]
    public async Task UpdateDetails_ChangesPaymentOnEveryItemAndCustomer_AndLogsBeforeAfter()
    {
        var marta = (await _t.Customers.AddAsync(new Customer { Name = "Marta" })).customer!;
        var a = await _t.NewProduct("A");
        var b = await _t.NewProduct("B");
        var sale = await _t.Sales.CreateSaleAsync(new Sale { Items = [TestDb.Item(a), TestDb.Item(b)] });

        Assert.True(await _t.Sales.UpdateDetailsAsync(sale.Id, PaymentType.MercadoPago, marta.Id));

        var read = await _t.Sales.GetByIdAsync(sale.Id);
        Assert.All(read!.Items, i => Assert.Equal(PaymentType.MercadoPago, i.PaymentType));
        Assert.Equal(marta.Id, read.CustomerId);
        var log = (await _t.AuditLog(AuditCategory.Sales)).Single(l => l.Action == "Editar");
        Assert.Equal((AuditEntity.Sale, sale.Id), (log.EntityType, log.EntityId));
        Assert.Equal($"Se editó la venta #{sale.Id}", log.Description);
        Assert.Equal("Pago: Efectivo → Mercado Pago\nCliente: sin cliente → Marta", log.Details);
    }

    [Fact]
    public async Task UpdateDetails_RemovesTheCustomer_AndLeavesTheRestOfTheSaleAlone()
    {
        var marta = (await _t.Customers.AddAsync(new Customer { Name = "Marta" })).customer!;
        var p = await _t.NewProduct(stock: 10, price: 100);
        var v = await _t.Sell(p, 2, PaymentType.MercadoPago, customerId: marta.Id, discount: 50);

        Assert.True(await _t.Sales.UpdateDetailsAsync(v.Id, PaymentType.MercadoPago, null));

        var read = await _t.Sales.GetByIdAsync(v.Id);
        Assert.Null(read!.CustomerId);
        var item = Assert.Single(read.Items);
        Assert.Equal((2, 100m, PaymentType.MercadoPago), (item.Quantity, item.SalePrice, item.PaymentType));
        Assert.Equal(50m, read.DiscountAmount);
        Assert.Equal(8, await _t.Stock(p.Id));
        Assert.Equal("Cliente: Marta → sin cliente",
            (await _t.AuditLog(AuditCategory.Sales)).Single(l => l.Action == "Editar").Details);
    }

    [Fact]
    public async Task UpdateDetails_NothingChanged_ReturnsFalseAndLogsNothing()
    {
        var p = await _t.NewProduct();
        var v = await _t.Sell(p);

        Assert.False(await _t.Sales.UpdateDetailsAsync(v.Id, PaymentType.Cash, null));

        Assert.DoesNotContain(await _t.AuditLog(AuditCategory.Sales), l => l.Action == "Editar");
    }

    [Fact]
    public async Task UpdateDetails_VoidedSale_IsRefused()
    {
        var p = await _t.NewProduct();
        var v = await _t.Sell(p);
        await _t.Sales.VoidSaleAsync(v.Id);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _t.Sales.UpdateDetailsAsync(v.Id, PaymentType.MercadoPago, null));

        Assert.Contains("anulada", ex.Message);
        Assert.Equal(PaymentType.Cash, Assert.Single((await _t.Sales.GetByIdAsync(v.Id))!.Items).PaymentType);
    }

    [Fact]
    public async Task UpdateDetails_CustomerThatNoLongerExists_IsRefused()
    {
        var p = await _t.NewProduct();
        var v = await _t.Sell(p);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _t.Sales.UpdateDetailsAsync(v.Id, PaymentType.Cash, 999));

        Assert.Null((await _t.Sales.GetByIdAsync(v.Id))!.CustomerId);
    }

    [Fact]
    public async Task UpdateDetails_NewPaymentTypeCountsInTheReports()
    {
        var p = await _t.NewProduct(price: 100);
        var v = await _t.Sell(p);

        await _t.Sales.UpdateDetailsAsync(v.Id, PaymentType.MercadoPago, null);

        Assert.Empty(await _t.Sales.GetProfitReportAsync(paymentType: PaymentType.Cash));
        Assert.Single(await _t.Sales.GetProfitReportAsync(paymentType: PaymentType.MercadoPago));
    }
}
