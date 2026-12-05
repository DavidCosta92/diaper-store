using System.Net.Http;
using Bunit;
using Microsoft.EntityFrameworkCore;
using panialera.Components.Pages;
using panialera.Components.Shared;
using panialera.Models;

namespace panialera.Tests.UI;

public class EventImportPagesTests : PageTest
{
    private static object SalePayload(Product p, int quantity) => new
    {
        formatVersion = 1,
        date = new DateTime(2026, 11, 8, 16, 42, 10),
        paymentType = "Cash",
        items = new[] { new { productId = p.Id, name = p.Name, quantity, salePrice = p.SalePrice } },
        total = p.SalePrice * quantity
    };

    private static void ClickStart(IRenderedComponent<StockCounts> cut) =>
        cut.WaitForElement("button.btn-success").Click();

    [Fact]
    public async Task StartingAStockCount_BringsPhoneSalesInFirst()
    {
        await LogIn();
        var p = await T.NewProduct(stock: 10);
        EventLog.Add(SalePayload(p, 3));
        var cut = Render<StockCounts>();

        ClickStart(cut);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".count-header")));
        await using var db = T.Context();
        Assert.Equal(7, await db.StockCountItems.Select(i => i.SystemStock).SingleAsync());
    }

    [Fact]
    public async Task StartingAStockCount_WithoutReachingTheLog_AsksFirst()
    {
        await LogIn();
        await T.NewProduct();
        EventLog.FailOnList = new HttpRequestException("sin internet");
        Confirm(false);
        var cut = Render<StockCounts>();

        ClickStart(cut);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("button[disabled]")));
        Assert.Null(await T.StockCounts.GetInProgressAsync());
    }

    [Fact]
    public async Task StartingAStockCount_WithoutReachingTheLog_CanContinueAnyway()
    {
        await LogIn();
        await T.NewProduct();
        EventLog.FailOnList = new HttpRequestException("sin internet");
        Confirm(true);
        var cut = Render<StockCounts>();

        ClickStart(cut);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".count-header")));
    }

    [Fact]
    public void Toast_ShowsABackgroundNotice()
    {
        var cut = Render<ToastHost>();

        AppNotices.Raise("Venta del celular", "juana registró la venta #5.");

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("app-toast-info", cut.Find(".app-toast").ClassName);
            Assert.Equal("Venta del celular", cut.Find(".app-toast-title").TextContent);
            Assert.Contains("#5", cut.Find(".app-toast-msg").TextContent);
        });
    }

    [Fact]
    public async Task SalesPage_ShowsASaleThatArrivesInTheBackground()
    {
        var p = await T.NewProduct("Pañal");
        var cut = Render<Sales>();
        cut.WaitForAssertion(() => Assert.Contains("No hay ventas registradas", cut.Markup));

        await T.Sell(p);
        AppNotices.NotifySalesChanged();

        cut.WaitForAssertion(() => Assert.DoesNotContain("No hay ventas registradas", cut.Markup));
    }

    [Fact]
    public async Task SalesPage_ShowsAPhoneIconOnlyOnPhoneSales()
    {
        var p = await T.NewProduct("Pañal", stock: 10);
        await T.Sell(p);
        EventLog.Add(SalePayload(p, 1));
        await new panialera.Services.EventImportService(T.Sales, T.Products, T.Customers, T.Audit, EventLog).RunOnceAsync();

        var cut = Render<Sales>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".sale-from-phone")));
        Assert.Contains("#2", cut.Find(".sale-from-phone").ParentElement!.TextContent);
    }

    [Fact]
    public void Toast_WithoutMessage_ShowsOnlyTheTitle()
    {
        var cut = Render<ToastHost>();

        AppNotices.Raise("Ventas sincronizadas", string.Empty);

        cut.WaitForAssertion(() => Assert.Equal("Ventas sincronizadas", cut.Find(".app-toast-title").TextContent));
        Assert.Empty(cut.FindAll(".app-toast-msg"));
    }

    [Fact]
    public async Task ProductsPage_ShowsTheNewStockAfterABackgroundSale()
    {
        var p = await T.NewProduct("Pañal", stock: 10);
        var cut = Render<Products>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("tbody tr")));

        await T.Sell(p, 4);
        AppNotices.NotifySalesChanged();

        cut.WaitForAssertion(() => Assert.Contains(">6<", cut.Find("tbody tr").InnerHtml.Replace(" ", "")));
    }
}
