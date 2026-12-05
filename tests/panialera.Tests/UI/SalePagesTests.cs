using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using panialera.Components.Pages;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.UI;

public class SaleFormTests : PageTest
{
    private static void Elegir(IRenderedComponent<SaleForm> cut, string search)
    {
        cut.Find("#product-search").Input(search);
        cut.WaitForElement(".search-results-floating button").Click();
    }

    private static void Cantidad(IRenderedComponent<SaleForm> cut, int quantity) =>
        cut.Find("#quantity").Input(quantity.ToString());

    private static void Añadir(IRenderedComponent<SaleForm> cut) => cut.Find(".btn-add-item").Click();

    private static Task Guardar(IRenderedComponent<SaleForm> cut) =>
        cut.Find(".save-btn").ClickAsync(new MouseEventArgs());

    private static string Total(IRenderedComponent<SaleForm> cut) => cut.Find(".total-amount").TextContent.Trim();

    private async Task<Sale> SingleSale()
    {
        await using var db = T.Context();
        return await db.Sales.Include(s => s.Items).AsNoTracking().SingleAsync();
    }

    [Fact]
    public async Task SingleItemSale_SavesWithoutPressingPlus()
    {
        var p = await T.NewProduct("Pañal", stock: 10, price: 100);
        var cut = Render<SaleForm>();

        Elegir(cut, "pañal");
        Cantidad(cut, 2);
        Assert.Equal("$200.00", Total(cut)); // the total already includes the selection
        await Guardar(cut);

        var sale = await SingleSale();
        var item = Assert.Single(sale.Items);
        Assert.Equal((p.Id, "Pañal", 2, 100m), (item.ProductId, item.ProductName, item.Quantity, item.SalePrice));
        Assert.Equal(8, await T.Stock(p.Id));
    }

    [Fact]
    public async Task SeveralItems_SavedTogetherAndFormIsCleared()
    {
        await T.NewProduct("A", price: 10);
        await T.NewProduct("B", price: 20);
        Sale? notified = null;
        var cut = Render<SaleForm>(ps => ps.Add(x => x.OnSaleCreated, EventCallback.Factory.Create<Sale>(this, s => notified = s)));

        Elegir(cut, "A");
        Añadir(cut);
        Elegir(cut, "B");
        Añadir(cut);
        Assert.Equal("$30.00", Total(cut));
        await Guardar(cut);

        Assert.Equal(2, (await SingleSale()).Items.Count);
        Assert.NotNull(notified);
        Assert.Equal("$0.00", Total(cut));
        Assert.Empty(cut.FindAll(".current-items"));
        Assert.False(Guard.IsDirty);
    }

    [Fact]
    public async Task SellerIsLoggedInUser()
    {
        var u = await LogIn();
        await T.NewProduct("A");
        var cut = Render<SaleForm>();

        Elegir(cut, "A");
        await Guardar(cut);

        Assert.Equal(u.Id, (await SingleSale()).UserId);
    }

    [Fact]
    public async Task DefaultIsCash_AndMercadoPagoAppliesToAllItems()
    {
        await T.NewProduct("A");
        await T.NewProduct("B");
        var cut = Render<SaleForm>();

        Elegir(cut, "A");
        Añadir(cut);
        Elegir(cut, "B");
        Añadir(cut);
        cut.Find("#is-mercado-pago").Change(true);
        await Guardar(cut);

        Assert.All((await SingleSale()).Items, i => Assert.Equal(PaymentType.MercadoPago, i.PaymentType));
    }

    [Fact]
    public async Task MercadoPagoUnticked_IsCash()
    {
        await T.NewProduct("A");
        var cut = Render<SaleForm>();

        Elegir(cut, "A");
        await Guardar(cut);

        Assert.Equal(PaymentType.Cash, Assert.Single((await SingleSale()).Items).PaymentType);
    }

    [Fact]
    public async Task ChosenDateIsSavedWithCurrentTime()
    {
        await T.NewProduct("A");
        var cut = Render<SaleForm>();

        Elegir(cut, "A");
        cut.Find("#sale-date").Change("2026-03-10");
        var before = DateTime.Now.TimeOfDay;
        await Guardar(cut);

        var date = (await SingleSale()).Date;
        Assert.Equal(new DateTime(2026, 3, 10), date.Date);
        Assert.True(date.TimeOfDay >= before);
    }

    [Theory]
    [InlineData("cod-77")]
    [InlineData("PAÑAL")]
    [InlineData("talle m")]
    public async Task Search_ByCodeNameOrDescription_CaseInsensitive(string search)
    {
        await T.NewProduct("Pañal", code: "COD-77", description: "Talle M");
        await T.NewProduct("Otra cosa");
        var cut = Render<SaleForm>();

        cut.Find("#product-search").Input(search);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-result-row")));
    }

    [Fact]
    public async Task Search_ClickOutside_ClosesList_AndReopensOnFocus()
    {
        await T.NewProduct("Pañal");
        var cut = Render<SaleForm>();
        cut.Find("#product-search").Input("pañal");
        cut.WaitForElement(".search-results-floating");

        cut.Find("#product-search").Blur();

        Assert.Empty(cut.FindAll(".search-results-floating"));
        Assert.Equal("pañal", cut.Find("#product-search").GetAttribute("value")); // the text stays

        cut.Find("#product-search").Focus();

        Assert.Single(cut.FindAll(".search-result-row"));
    }

    [Fact]
    public async Task Search_Escape_ClosesList_AndTypingReopensIt()
    {
        await T.NewProduct("Pañal");
        var cut = Render<SaleForm>();
        cut.Find("#product-search").Input("pa");
        cut.WaitForElement(".search-results-floating");

        cut.Find("#product-search").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(cut.FindAll(".search-results-floating"));

        cut.Find("#product-search").Input("pañ");
        Assert.Single(cut.FindAll(".search-result-row"));
    }

    [Fact]
    public async Task Search_ClickOnPick_SelectsProduct_EvenIfSearchLosesFocus()
    {
        // Real browser order: the mouse enters the list, mousedown takes focus away from
        // the search box (blur) and only then the click on "Elegir" arrives (bug fixed in 1.10).
        await T.NewProduct("Apósitos", stock: 5);
        var cut = Render<SaleForm>();
        cut.Find("#product-search").Input("apósitos");

        await cut.Find(".search-results-floating").TriggerEventAsync("onmouseenter", new MouseEventArgs());
        cut.Find("#product-search").Blur();
        cut.Find(".search-result-row button").Click();

        Assert.Contains("Disp.: 5", cut.Find("label[for=quantity]").TextContent);
        Assert.Empty(cut.FindAll(".search-results-floating"));
        Añadir(cut);
        Assert.Single(cut.FindAll(".items-table tbody tr"));
    }

    [Fact]
    public async Task Search_ClickInListWithoutPicking_ClosesWhenMouseLeaves()
    {
        await T.NewProduct("Pañal");
        var cut = Render<SaleForm>();
        cut.Find("#product-search").Input("pañal");

        await cut.Find(".search-results-floating").TriggerEventAsync("onmouseenter", new MouseEventArgs());
        cut.Find("#product-search").Blur();
        Assert.Single(cut.FindAll(".search-results-floating"));

        await cut.Find(".search-results-floating").TriggerEventAsync("onmouseleave", new MouseEventArgs());
        Assert.Empty(cut.FindAll(".search-results-floating"));
    }

    [Fact]
    public async Task Search_NoMatches_SaysSo()
    {
        await T.NewProduct("Pañal");
        var cut = Render<SaleForm>();

        cut.Find("#product-search").Input("zzz");

        cut.WaitForAssertion(() => Assert.Contains("Sin resultados", cut.Find(".search-results-floating").TextContent));
    }

    [Theory]
    [InlineData(9, "No hay tanto stock: hay 3.")]
    [InlineData(0, "La cantidad tiene que ser al menos 1.")]
    [InlineData(-5, "La cantidad tiene que ser al menos 1.")]
    public async Task InvalidQuantity_KeepsTypedValue_AndTurnsRed(int typed, string message)
    {
        await T.NewProduct("A", stock: 3, price: 10);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");

        Cantidad(cut, typed);

        var field = cut.Find("#quantity");
        Assert.Equal(typed.ToString(), field.GetAttribute("value")); // what was typed is not changed
        Assert.Contains("is-invalid", field.ClassName);
        Assert.Equal(message, cut.Find(".invalid-feedback").TextContent.Trim());
        Assert.True(cut.Find(".btn-add-item").HasAttribute("disabled"));
        Assert.Equal("$0.00", Total(cut)); // the invalid value does not add up
    }

    [Theory]
    [InlineData(9)]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task InvalidQuantity_OnSave_DoesNotSaveAndExplainsWhy(int typed)
    {
        var p = await T.NewProduct("A", stock: 3);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Cantidad(cut, typed);

        await Guardar(cut);

        Assert.Contains("La venta no se guardó: la cantidad de A", cut.Find(".alert-danger").TextContent);
        Assert.Equal(3, await T.Stock(p.Id));
        await using var db = T.Context();
        Assert.Empty(db.Sales);
    }

    [Fact]
    public async Task InvalidQuantity_WithOtherItems_SavesNothingAndKeepsEverything()
    {
        var a = await T.NewProduct("A", stock: 5, price: 10);
        var b = await T.NewProduct("B", stock: 2, price: 20);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Añadir(cut);
        Elegir(cut, "B");
        Cantidad(cut, 9);

        await Guardar(cut);

        Assert.Contains("La venta no se guardó: la cantidad de B", cut.Find(".alert-danger").TextContent);
        await using (var db = T.Context())
            Assert.Empty(db.Sales);
        Assert.Equal((5, 2), (await T.Stock(a.Id), await T.Stock(b.Id)));
        Assert.Single(cut.FindAll(".items-table tbody tr"));
        Assert.Equal("9", cut.Find("#quantity").GetAttribute("value"));
    }

    [Fact]
    public async Task InvalidQuantity_WhenFixed_RedGoesAwayAndSaves()
    {
        var p = await T.NewProduct("A", stock: 10);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Cantidad(cut, 0);    // meant to type 10: the 0 is left alone
        await Guardar(cut);
        Assert.NotEmpty(cut.FindAll(".alert-danger"));

        Cantidad(cut, 10);

        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.Empty(cut.FindAll(".invalid-feedback"));
        Assert.DoesNotContain("is-invalid", cut.Find("#quantity").ClassName);
        await Guardar(cut);
        Assert.Equal(0, await T.Stock(p.Id));
    }

    [Fact]
    public async Task FieldSpinner_LimitedFromOneToStock()
    {
        await T.NewProduct("A", stock: 3);
        var cut = Render<SaleForm>();

        Elegir(cut, "A");

        Assert.Equal(("1", "3"), (cut.Find("#quantity").GetAttribute("min"), cut.Find("#quantity").GetAttribute("max")));
    }

    [Fact]
    public async Task InvalidQuantity_LeaveWarningWithSave_DoesNotLeave()
    {
        await T.NewProduct("A", stock: 3);
        Guard.DialogHandler = () => Task.FromResult(panialera.Services.GuardChoice.Save);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Cantidad(cut, 9);

        var canLeave = await cut.InvokeAsync(() => Guard.TryLeaveAsync());

        Assert.False(canLeave);
        Assert.Contains("La venta no se guardó", cut.Find(".alert-danger").TextContent);
    }

    [Fact]
    public void NothingToSell_SaveIsDisabled()
    {
        var cut = Render<SaleForm>();

        Assert.True(cut.Find(".save-btn").HasAttribute("disabled"));
    }

    [Fact]
    public async Task RemovingSelectedProduct_LetsTheRestBeSaved()
    {
        await T.NewProduct("A", stock: 5, price: 10);
        var b = await T.NewProduct("B", stock: 2, price: 20);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Añadir(cut);
        Elegir(cut, "B");

        cut.Find(".remove-selection").Click();

        Assert.Equal("$10.00", Total(cut));
        await Guardar(cut);
        Assert.Equal("A", Assert.Single((await SingleSale()).Items).ProductName);
        Assert.Equal(2, await T.Stock(b.Id));
    }

    [Fact]
    public async Task OutOfStockProduct_IsShownButCannotBePicked()
    {
        await T.NewProduct("A", stock: 0);
        var cut = Render<SaleForm>();

        cut.Find("#product-search").Input("A");
        var row = cut.WaitForElement(".search-result-row");
        Assert.Contains("out-of-stock", row.ClassName);
        Assert.True(row.QuerySelector("button")!.HasAttribute("disabled"));

        row.DoubleClick();

        Assert.Empty(cut.FindAll("#quantity"));
        Assert.True(cut.Find(".save-btn").HasAttribute("disabled"));
    }

    [Fact]
    public async Task IfStockDroppedWhileBuildingSale_DoesNotSave()
    {
        var p = await T.NewProduct("A", stock: 5);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Cantidad(cut, 5);
        Añadir(cut);

        await T.Sell(p, 3); // otra sale mientras tanto
        await Guardar(cut);

        Assert.Contains("Stock insuficiente para A", cut.Find(".alert-danger").TextContent);
        Assert.Equal(2, await T.Stock(p.Id));
    }

    [Fact]
    public async Task QuantityButtons_RespectStockAndRemoveItemAtZero()
    {
        await T.NewProduct("A", stock: 2, price: 10);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Añadir(cut);

        cut.Find("button[title=Aumentar]").Click();
        Assert.Equal("$20.00", Total(cut));
        cut.Find("button[title=Aumentar]").Click(); // already at the maximum
        Assert.Equal("$20.00", Total(cut));

        cut.Find("button[title=Disminuir]").Click();
        Assert.Equal("$10.00", Total(cut));
        cut.Find("button[title=Disminuir]").Click();
        Assert.Empty(cut.FindAll(".current-items"));
    }

    [Fact]
    public async Task RemoveButton_RemovesItem()
    {
        await T.NewProduct("A");
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Añadir(cut);

        cut.Find("button[title=Quitar]").Click();

        Assert.Empty(cut.FindAll(".current-items"));
    }

    [Fact]
    public async Task PercentDiscount_IsComputedAndStoredFrozen()
    {
        await T.NewProduct("A", price: 200);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");

        cut.Find("#discount-pct").Change(true);
        cut.Find(".discount-num").Input("10");
        cut.Find(".discount-desc").Input("  Redondeo ");

        Assert.Equal("-$20.00", cut.Find(".discount-amount").TextContent.Trim());
        Assert.Equal("$180.00", Total(cut));
        await Guardar(cut);

        var v = await SingleSale();
        Assert.Equal((10m, true, 20m, "Redondeo"), (v.DiscountValue, v.DiscountIsPercentage, v.DiscountAmount, v.DiscountReason));
    }

    [Fact]
    public async Task AmountDiscount_IsSubtractedFromTotal()
    {
        await T.NewProduct("A", price: 200);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");

        cut.Find(".discount-num").Input("50");

        Assert.Equal("$150.00", Total(cut));
        await Guardar(cut);
        var v = await SingleSale();
        Assert.Equal((50m, false, 50m, null), (v.DiscountValue, v.DiscountIsPercentage, v.DiscountAmount, v.DiscountReason));
    }

    [Theory]
    [InlineData(false, "9999", "$0.00")]  // amount: at most the subtotal
    [InlineData(true, "150", "$0.00")]    // percent: at most 100
    [InlineData(false, "-5", "$200.00")]  // no negatives
    public async Task Discount_RespectsCaps(bool percent, string value, string total)
    {
        await T.NewProduct("A", price: 200);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");

        cut.Find("#discount-pct").Change(percent);
        cut.Find(".discount-num").Input(value);

        Assert.Equal(total, Total(cut));
    }

    [Fact]
    public async Task SwitchingFromAmountToPercent_ClampsValueToCap()
    {
        await T.NewProduct("A", price: 1000);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        cut.Find(".discount-num").Input("500");

        cut.Find("#discount-pct").Change(true);

        Assert.Equal("100", decimal.Parse(cut.Find(".discount-num").GetAttribute("value")!).ToString("0"));
        Assert.Equal("$0.00", Total(cut));
    }

    [Fact]
    public async Task Discount_WhenItemsRemoved_NeverExceedsSubtotal()
    {
        await T.NewProduct("A", price: 100);
        await T.NewProduct("B", price: 900);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Añadir(cut);
        Elegir(cut, "B");
        Añadir(cut);
        cut.Find(".discount-num").Input("500");

        cut.FindAll("button[title=Quitar]")[1].Click();

        Assert.Equal("$0.00", Total(cut));
    }

    [Fact]
    public async Task OptionalCustomer_IsLinkedToSale()
    {
        var c = (await T.Customers.AddAsync(new Customer { Name = "Marta", Phone = "555" })).customer!;
        await T.NewProduct("Pañal");
        var cut = Render<SaleForm>();
        Elegir(cut, "Pañal");

        cut.Find(".customer-search-wrapper input").Input("mar");
        cut.WaitForElement(".customer-search-wrapper .search-result-row").Click();
        await Guardar(cut);

        Assert.Equal(c.Id, (await SingleSale()).CustomerId);
    }

    [Fact]
    public async Task UnsavedChangesWarning_TurnsOnWhenSaleStarts()
    {
        await T.NewProduct("A");
        var cut = Render<SaleForm>();
        Assert.False(Guard.IsDirty);

        Elegir(cut, "A");

        Assert.True(Guard.IsDirty);
    }

    // ---------- The same product cannot be added twice ----------

    [Fact]
    public async Task ProductAlreadyAdded_DoesNotShowInSearch()
    {
        await T.NewProduct("Pañal M");
        await T.NewProduct("Pañal G");
        var cut = Render<SaleForm>();
        Elegir(cut, "Pañal M");
        Añadir(cut);

        cut.Find("#product-search").Input("pañal");

        var rows = cut.WaitForElement(".search-results-floating").QuerySelectorAll(".search-result-row");
        Assert.Equal("Pañal G", Assert.Single(rows).Children[0].TextContent.Trim());
    }

    [Fact]
    public async Task IfOnlyMatchIsAlreadyInSale_NoResults()
    {
        await T.NewProduct("A");
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Añadir(cut);

        cut.Find("#product-search").Input("A");

        Assert.Contains("Sin resultados", cut.Find(".search-results-floating").TextContent);
    }

    [Fact]
    public async Task RemovingTheRow_ProductReturnsToSearch()
    {
        await T.NewProduct("A");
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Añadir(cut);

        cut.Find("button[title=Quitar]").Click();
        cut.Find("#product-search").Input("A");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-result-row")));
    }

    [Fact]
    public async Task DecreasingQuantityToZero_ProductReturnsToSearch()
    {
        await T.NewProduct("A");
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Añadir(cut);

        cut.Find("button[title=Disminuir]").Click();
        cut.Find("#product-search").Input("A");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".search-result-row")));
    }

    [Fact]
    public async Task SaleWithSeveralProducts_EachOnItsOwnRow()
    {
        await T.NewProduct("A");
        await T.NewProduct("B");
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Añadir(cut);
        Elegir(cut, "B");
        Añadir(cut);

        await Guardar(cut);

        var items = (await SingleSale()).Items;
        Assert.Equal(2, items.Count);
        Assert.Equal(2, items.Select(i => i.ProductId).Distinct().Count());
    }

    // ---------- Product selected without pressing "+" ----------

    [Fact]
    public async Task WithItemsAndAnotherPendingProduct_ChargesWhatTotalShows()
    {
        await T.NewProduct("A", price: 100);
        await T.NewProduct("B", price: 100);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Añadir(cut);
        Elegir(cut, "B"); // selected, without pressing "+"
        Assert.Equal("$200.00", Total(cut));

        await Guardar(cut);

        var sale = await SingleSale();
        Assert.Equal(200m, sale.Total);
        Assert.Equal(2, sale.Items.Count);
    }

    [Fact]
    public async Task WithItemsAndAnotherPendingProduct_DiscountUsesWhatIsSold()
    {
        await T.NewProduct("A", price: 100);
        await T.NewProduct("B", price: 100);
        var cut = Render<SaleForm>();
        Elegir(cut, "A");
        Añadir(cut);
        Elegir(cut, "B");
        cut.Find("#discount-pct").Change(true);
        cut.Find(".discount-num").Input("10");

        await Guardar(cut);

        var v = await SingleSale();
        Assert.Equal(v.Subtotal * 0.10m, v.DiscountAmount);
    }
}

public class SalesPageTests : PageTest
{
    private async Task<IRenderedComponent<Sales>> Open()
    {
        var cut = Render<Sales>();
        await cut.InvokeAsync(() => { });
        return cut;
    }

    [Fact]
    public async Task NoSales_SaysSo()
    {
        var cut = await Open();
        cut.WaitForAssertion(() => Assert.Contains("No hay ventas registradas", cut.Markup));
    }

    [Fact]
    public async Task AgrupaPorDia_ConElNombreDelDiaEnEspañolYLaCantidad()
    {
        var p = await T.NewProduct();
        await T.Sell(p, date: new DateTime(2026, 3, 10, 9, 0, 0));
        await T.Sell(p, date: new DateTime(2026, 3, 10, 10, 0, 0));
        await T.Sell(p, date: new DateTime(2026, 3, 11, 10, 0, 0));

        var cut = await Open();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".day-separator").Count));
        var days = cut.FindAll(".day-separator");
        Assert.Contains("Miércoles 11/03/2026", days[0].TextContent);
        Assert.Contains("Martes 10/03/2026", days[1].TextContent);
        Assert.Contains("(2 ventas)", days[1].TextContent);
    }

    [Fact]
    public async Task CollapsingDay_HidesItsSales()
    {
        var p = await T.NewProduct("Pañal único");
        await T.Sell(p);
        var cut = await Open();
        cut.WaitForAssertion(() => Assert.Contains("Pañal único", cut.Find(".table-responsive").TextContent));

        cut.Find(".day-separator").Click();

        Assert.DoesNotContain("Pañal único", cut.Find(".table-responsive").TextContent);
    }

    [Fact]
    public async Task TotalShowsAppliedDiscount()
    {
        var p = await T.NewProduct(price: 100);
        await T.Sell(p, 2, discount: 30);

        var cut = await Open();

        cut.WaitForAssertion(() => Assert.Contains("$170.00", cut.Find(".table-responsive").TextContent));
        Assert.Contains("desc.", cut.Find(".table-responsive").TextContent);
    }

    private static IElement VoidButton(IRenderedComponent<Sales> cut) =>
        cut.FindAll(".table-responsive button").First(b => b.TextContent.Contains("Anular") || (b.GetAttribute("title") ?? "").Contains("Anular"));

    [Fact]
    public async Task Void_Confirmed_MarksSaleAndRestoresStock()
    {
        var p = await T.NewProduct(stock: 10);
        await T.Sell(p, 4);
        Confirm(true);
        var cut = await Open();
        cut.WaitForAssertion(() => VoidButton(cut));

        await VoidButton(cut).ClickAsync(new MouseEventArgs());

        Assert.Equal(10, await T.Stock(p.Id));
        cut.WaitForAssertion(() => Assert.Contains("ANULADA", cut.Find(".table-responsive").TextContent));
    }

    [Fact]
    public async Task Void_NotConfirmed_ChangesNothing()
    {
        var p = await T.NewProduct(stock: 10);
        await T.Sell(p, 4);
        Confirm(false);
        var cut = await Open();
        cut.WaitForAssertion(() => VoidButton(cut));

        await VoidButton(cut).ClickAsync(new MouseEventArgs());

        Assert.Equal(6, await T.Stock(p.Id));
    }

    // ── "Venta guardada" ──

    [Fact]
    public async Task SavingASale_ShowsVentaGuardada_UntilAceptar()
    {
        await T.NewProduct("Pañal", stock: 10, price: 100);
        var cut = await Open();
        Assert.Empty(cut.FindAll(".sale-saved-overlay"));

        cut.Find("#product-search").Input("pañal");
        cut.WaitForElement(".search-results-floating button").Click();
        await cut.Find(".save-btn").ClickAsync(new MouseEventArgs());

        var dialog = cut.WaitForElement(".sale-saved-overlay");
        Assert.Contains("Venta guardada", dialog.TextContent);
        Assert.Contains("Venta #1 · $100.00", dialog.TextContent);
        Assert.Contains("Efectivo", dialog.TextContent);

        // Only "Aceptar" closes it: the background has no click or key handler.
        Assert.Throws<MissingEventHandlerException>(() => dialog.Click());
        Assert.Single(cut.FindAll(".sale-saved-overlay"));

        await cut.Find(".sale-saved-ok").ClickAsync(new MouseEventArgs());
        Assert.Empty(cut.FindAll(".sale-saved-overlay"));
    }

    [Fact]
    public async Task FailedSale_DoesNotShowVentaGuardada()
    {
        await T.NewProduct("Pañal", stock: 1);
        var cut = await Open();

        cut.Find("#product-search").Input("pañal");
        cut.WaitForElement(".search-results-floating button").Click();
        cut.Find("#quantity").Input("5");
        await cut.Find(".save-btn").ClickAsync(new MouseEventArgs());

        Assert.Empty(cut.FindAll(".sale-saved-overlay"));
    }

    // ── Editing the payment type and the customer ──

    private static IElement EditButton(IRenderedComponent<Sales> cut) => cut.Find(".sale-edit-btn button");

    private static void ChooseCustomer(IRenderedComponent<Sales> cut, string search)
    {
        cut.Find(".modal-content .customer-search-wrapper input").Input(search);
        cut.WaitForElement(".modal-content .search-result-row").Click();
    }

    [Fact]
    public async Task Edit_ChangesPaymentAndCustomer_AndTheListShowsIt()
    {
        var marta = (await T.Customers.AddAsync(new Customer { Name = "Marta" })).customer!;
        var p = await T.NewProduct(stock: 10);
        var v = await T.Sell(p, 2);
        var cut = await Open();
        cut.WaitForAssertion(() => EditButton(cut));

        EditButton(cut).Click();
        Assert.Contains($"Editar venta #{v.Id}", cut.Find(".modal-title").TextContent);
        Assert.True(cut.Find(".sale-edit-save").HasAttribute("disabled")); // nothing changed yet
        cut.Find("#edit-mercado-pago").Change(true);
        ChooseCustomer(cut, "mar");
        await cut.Find(".sale-edit-save").ClickAsync(new MouseEventArgs());

        Assert.Empty(cut.FindAll(".modal-content"));
        await using (var db = T.Context())
        {
            var read = await db.Sales.Include(s => s.Items).AsNoTracking().SingleAsync();
            Assert.Equal(marta.Id, read.CustomerId);
            Assert.Equal(PaymentType.MercadoPago, Assert.Single(read.Items).PaymentType);
        }
        Assert.Equal(8, await T.Stock(p.Id)); // the stock is not touched
        var table = cut.Find(".table-responsive").TextContent;
        Assert.Contains("Mercado Pago", table);
        Assert.Contains("Marta", table);
    }

    [Fact]
    public async Task Edit_ShowsTheCurrentValues_AndCancelChangesNothing()
    {
        var marta = (await T.Customers.AddAsync(new Customer { Name = "Marta" })).customer!;
        var p = await T.NewProduct();
        await T.Sell(p, payment: PaymentType.MercadoPago, customerId: marta.Id);
        var cut = await Open();
        cut.WaitForAssertion(() => EditButton(cut));

        EditButton(cut).Click();
        Assert.True(cut.Find("#edit-mercado-pago").HasAttribute("checked"));
        Assert.Contains("Marta", cut.Find(".modal-content .selected-customer").TextContent);
        cut.Find("#edit-mercado-pago").Change(false);
        cut.FindAll(".modal-content button").First(b => b.TextContent.Trim() == "Cancelar").Click();

        Assert.Empty(cut.FindAll(".modal-content"));
        await using var db = T.Context();
        Assert.Equal(PaymentType.MercadoPago, (await db.SaleItems.SingleAsync()).PaymentType);
    }

    [Fact]
    public async Task Edit_ClosingWithChanges_AsksAndSaves()
    {
        var p = await T.NewProduct();
        await T.Sell(p);
        var asked = 0;
        Guard.DialogHandler = () => { asked++; return Task.FromResult(GuardChoice.Save); };
        var cut = await Open();
        cut.WaitForAssertion(() => EditButton(cut));

        EditButton(cut).Click();
        cut.Find("#edit-mercado-pago").Change(true);
        await cut.Find(".modal-content .btn-close").ClickAsync(new MouseEventArgs());

        Assert.Equal(1, asked);
        Assert.Empty(cut.FindAll(".modal-content"));
        await using var db = T.Context();
        Assert.Equal(PaymentType.MercadoPago, (await db.SaleItems.SingleAsync()).PaymentType);
    }

    [Fact]
    public async Task VoidedSale_HasNoEditButton()
    {
        var p = await T.NewProduct();
        var v = await T.Sell(p);
        await T.Sales.VoidSaleAsync(v.Id);

        var cut = await Open();

        cut.WaitForAssertion(() => Assert.Contains("ANULADA", cut.Find(".table-responsive").TextContent));
        Assert.Empty(cut.FindAll(".sale-edit-btn"));
        Assert.Empty(cut.FindAll(".table-responsive .sale-share"));
    }

    // The receipt handed to receipt-image.js to draw.
    private SaleReceipt.Receipt DrawnReceipt() =>
        Assert.IsType<SaleReceipt.Receipt>(JSInterop.VerifyInvoke("carinitosReceipt.render").Arguments[0]);

    [Fact]
    public async Task Share_SendsTheReceiptImageByWhatsApp_WithoutTheCustomer()
    {
        var marta = (await T.Customers.AddAsync(new Customer { Name = "Marta Privada" })).customer!;
        var p = await T.NewProduct("Pañal", stock: 10, price: 5500);
        var v = await T.Sell(p, 2, PaymentType.MercadoPago, customerId: marta.Id);
        var cut = await Open();
        cut.WaitForAssertion(() => cut.Find(".table-responsive .sale-share"));

        await cut.Find(".table-responsive .sale-share").ClickAsync(new MouseEventArgs());

        var receipt = DrawnReceipt();
        Assert.Equal($"Venta #{v.Id}", receipt.Sale);
        Assert.Equal([new SaleReceipt.ItemRow("2x Pañal", "2 x $5.500", "$11.000")], receipt.Items);
        Assert.Contains(new SaleReceipt.TotalRow("Pago", "Mercado Pago"), receipt.Totals);
        Assert.DoesNotContain("Marta", System.Text.Json.JsonSerializer.Serialize(receipt));

        // The drawn image is saved, copied, and WhatsApp opens without text, to paste it.
        var image = Path.Combine(ReceiptFolder, $"comprobante-venta-{v.Id}.png");
        Assert.Equal(image, Assert.Single(CopiedImages));
        Assert.Equal(DrawnImage, File.ReadAllBytes(image));
        Assert.Equal("whatsapp://send?text=", Assert.Single(WhatsAppLinks));
        Assert.Empty(ShownImages);
        Assert.Empty(cut.FindAll(".detail-row")); // sharing does not open the row
    }

    [Fact]
    public async Task Share_WhenTheClipboardFails_ShowsTheImageInItsFolder()
    {
        var p = await T.NewProduct("Pañal", stock: 10, price: 5500);
        var v = await T.Sell(p);
        ClipboardWorks = false;
        var cut = await Open();
        cut.WaitForAssertion(() => cut.Find(".table-responsive .sale-share"));

        await cut.Find(".table-responsive .sale-share").ClickAsync(new MouseEventArgs());

        Assert.Equal(Path.Combine(ReceiptFolder, $"comprobante-venta-{v.Id}.png"), Assert.Single(ShownImages));
        Assert.Single(WhatsAppLinks); // WhatsApp opens anyway, to drag the image to the chat
    }

    [Fact]
    public async Task Share_WhenTheImageCannotBeDrawn_OpensNothing()
    {
        var p = await T.NewProduct("Pañal", stock: 10, price: 5500);
        await T.Sell(p);
        JSInterop.Setup<string>("carinitosReceipt.render", _ => true).SetException(new Microsoft.JSInterop.JSException("no canvas"));
        var cut = await Open();
        cut.WaitForAssertion(() => cut.Find(".table-responsive .sale-share"));

        await cut.Find(".table-responsive .sale-share").ClickAsync(new MouseEventArgs());

        Assert.Empty(WhatsAppLinks);
        Assert.Empty(CopiedImages);
        Assert.False(cut.Find(".table-responsive .sale-share").HasAttribute("disabled")); // can be tried again
    }

    [Fact]
    public async Task VentaGuardada_SharesTheReceipt_AndStaysOpen()
    {
        await T.NewProduct("Pañal", stock: 10, price: 100);
        var cut = await Open();
        cut.Find("#product-search").Input("pañal");
        cut.WaitForElement(".search-results-floating button").Click();
        await cut.Find(".save-btn").ClickAsync(new MouseEventArgs());
        var dialog = cut.WaitForElement(".sale-saved-overlay");
        Assert.Contains("Compartir comprobante", dialog.TextContent);

        await cut.Find(".sale-saved-overlay .sale-share").ClickAsync(new MouseEventArgs());

        Assert.Equal([new SaleReceipt.ItemRow("Pañal", null, "$100")], DrawnReceipt().Items);
        Assert.Single(CopiedImages);
        Assert.Single(cut.FindAll(".sale-saved-overlay"));
    }
}

public class SaleSavedDialogTests : BunitContext
{
    private IRenderedComponent<panialera.Components.Shared.SaleSavedDialog> Show(Action onClose)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton(new WhatsAppShare(_ => true, appInstalled: () => true));
        Services.AddSingleton(new ReceiptImageShare(Path.GetTempPath(), _ => true, _ => { }));
        var sale = new Sale { Id = 7, Items = [new SaleItem { SalePrice = 50, Quantity = 2, PaymentType = PaymentType.MercadoPago }] };
        return Render<panialera.Components.Shared.SaleSavedDialog>(ps => ps
            .Add(x => x.Sale, sale)
            .Add(x => x.OnClose, onClose));
    }

    [Fact]
    public async Task StaysOpen_UntilAceptar()
    {
        var closed = false;
        var cut = Show(() => closed = true);
        Assert.Contains("Venta #7 · $100.00", cut.Markup);
        Assert.Contains("Mercado Pago", cut.Markup);

        await Task.Delay(TimeSpan.FromSeconds(3.5)); // it used to close by itself after 3 s
        Assert.False(closed);

        cut.Find(".sale-saved-ok").Click();
        Assert.True(closed);
    }

    [Fact]
    public void ClickOutsideOrAKey_DoesNotClose()
    {
        var closed = false;
        var cut = Show(() => closed = true);

        // The background has no click or key handler: only "Aceptar" closes it.
        Assert.Throws<MissingEventHandlerException>(() => cut.Find(".sale-saved-overlay").Click());
        Assert.Throws<MissingEventHandlerException>(() => cut.Find(".sale-saved-overlay").KeyDown(new KeyboardEventArgs { Key = "Escape" }));
        Assert.Throws<MissingEventHandlerException>(() => cut.Find(".sale-saved-card").KeyDown(new KeyboardEventArgs { Key = "Enter" }));

        Assert.False(closed);
    }
}
