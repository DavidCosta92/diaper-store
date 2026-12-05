using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using panialera.Components.Pages;
using panialera.Models;

namespace panialera.Tests.UI;

public class ProductsPageTests : PageTest
{
    private IRenderedComponent<Products> Open(int expectedRows)
    {
        var cut = Render<Products>();
        cut.WaitForAssertion(() => Assert.Equal(expectedRows, cut.FindAll("tbody tr").Count));
        return cut;
    }

    private static List<string> Names(IRenderedComponent<Products> cut) =>
        cut.FindAll("tbody tr").Select(f => f.Children[4].TextContent.Trim()).ToList();

    [Fact]
    public void NoProducts_SaysSo()
    {
        var cut = Render<Products>();
        cut.WaitForAssertion(() => Assert.Contains("No hay productos registrados", cut.Markup));
    }

    [Fact]
    public async Task Create_FromForm_ShowsInList()
    {
        var u = await LogIn();
        var cut = Render<Products>();
        cut.WaitForAssertion(() => Assert.Contains("No hay productos", cut.Markup));

        cut.Find("#code").Input("  C1 ");
        cut.Find("#name").Input("Pañal");
        cut.Find("#category").Input(" Bebé ");
        cut.Find("#stock").Input("5");
        cut.Find("#purchase-price").Input("100");
        cut.Find("#sale-price").Input("150");
        await cut.Find(".product-form-container .btn-success").ClickAsync(new MouseEventArgs());

        var p = Assert.Single(await T.Products.GetAllAsync());
        Assert.Equal(("C1", "Pañal", "Bebé", 5, 100m, 150m), (p.Code, p.Name, p.Category, p.Stock, p.PurchasePrice, p.SalePrice));
        Assert.Equal(u.Id, p.LastUpdatedByUserId);
        cut.WaitForAssertion(() => Assert.Equal(["Pañal"], Names(cut)));
        Assert.False(Guard.IsDirty); // the form is clean again
    }

    [Fact]
    public void Create_WithoutName_ShowsAnError()
    {
        var cut = Render<Products>();
        cut.WaitForAssertion(() => Assert.Contains("No hay productos", cut.Markup));

        cut.Find("#code").Input("C1");
        cut.Find(".product-form-container .btn-success").Click();

        cut.WaitForAssertion(() => Assert.Contains("El nombre es obligatorio", cut.Find(".alert-danger").TextContent));
    }

    [Fact]
    public void AddButton_DisabledUntilThereAreChanges()
    {
        var cut = Render<Products>();
        var button = () => cut.Find(".product-form-container .btn-success");

        Assert.True(button().HasAttribute("disabled"));
        cut.Find("#name").Input("x");
        Assert.False(button().HasAttribute("disabled"));
        Assert.True(Guard.IsDirty);
    }

    [Fact]
    public void Profit_ShowsPercentWhileTyping()
    {
        var cut = Render<Products>();

        cut.Find("#purchase-price").Input("100");
        cut.Find("#sale-price").Input("150");

        Assert.Contains("Ganancia: 50.0%", cut.Find(".badge.bg-success").TextContent);
    }

    [Fact]
    public void Profit_NegativeShowsRed()
    {
        var cut = Render<Products>();

        cut.Find("#purchase-price").Input("100");
        cut.Find("#sale-price").Input("80");

        Assert.Contains("Ganancia: -20.0%", cut.Find(".badge.bg-danger").TextContent);
    }

    [Fact]
    public async Task Edit_LoadsFormAndSavesChanges()
    {
        var p = await T.NewProduct("Viejo", stock: 5, price: 100);
        var cut = Open(1);

        cut.Find("button[title=Editar]").Click();
        Assert.Contains("Editar Producto", cut.Find(".product-form-container h4").TextContent);
        Assert.Equal("Viejo", cut.Find("#name").GetAttribute("value"));

        cut.Find("#name").Input("Nuevo");
        cut.Find("#stock").Input("3");
        await cut.Find(".product-form-container .btn-success").ClickAsync(new MouseEventArgs());

        var read = await T.Products.GetByIdAsync(p.Id);
        Assert.Equal(("Nuevo", 3), (read!.Name, read.Stock));
        cut.WaitForAssertion(() => Assert.Contains("Crear Nuevo Producto", cut.Find(".product-form-container h4").TextContent));
    }

    // ---------- The code works almost as an id ----------

    [Fact]
    public async Task Create_WithTheCodeOfOurProduct_OpensItForEditing()
    {
        await T.NewProduct("Pañal", code: "A1", price: 150);
        var cut = Open(1);

        cut.Find("#code").Input("a1");
        cut.Find("#code").FocusOut();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("Editar Producto", cut.Find(".product-form-container h4").TextContent);
            Assert.Equal("Pañal", cut.Find("#name").GetAttribute("value"));
            Assert.Contains("ya es de «Pañal»", cut.Find(".code-found-notice").TextContent);
        });
    }

    [Fact]
    public async Task Create_WithACodeOnlyTheDistributorHas_LoadsItsDataWithAWarning()
    {
        await LoadCatalog(new DistributorProduct { Code = "B7", Name = "Toallitas", Category = "HIGIENE", WebPrice = 900m, InStock = true });
        var cut = Open(0);

        cut.Find("#code").Input("b7");
        cut.Find("#code").FocusOut();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("NO está entre tus productos", cut.Find(".not-mine-alert").TextContent);
            Assert.Equal("Toallitas", cut.Find("#name").GetAttribute("value"));
            Assert.Equal(900m, decimal.Parse(cut.Find("#purchase-price").GetAttribute("value")!));
            Assert.Contains("NO está en tus productos", cut.Find(".not-mine-banner").TextContent);
            Assert.NotEmpty(cut.FindAll(".missing-sale-price"));
            Assert.NotEmpty(cut.FindAll(".missing-stock"));
        });
    }

    [Fact]
    public async Task Create_WithADistributorCode_DoesNotCopyThePackingData()
    {
        await LoadCatalog(new DistributorProduct { Code = "B7", Name = "Pañal", Description = "UxB: 3 | UxD: 1", WebPrice = 900m, InStock = true });
        var cut = Open(0);

        cut.Find("#code").Input("B7");
        cut.Find("#code").FocusOut();

        cut.WaitForAssertion(() => Assert.Equal("Pañal", cut.Find("#name").GetAttribute("value")));
        Assert.Equal("", cut.Find("#description").GetAttribute("value"));
    }

    [Fact]
    public async Task Create_WithACodeNobodyHas_ChangesNothing()
    {
        var cut = Open(0);

        cut.Find("#name").Input("Nuevo");
        cut.Find("#code").Input("Z9");
        cut.Find("#code").FocusOut();

        Assert.Empty(cut.FindAll(".not-mine-alert"));
        Assert.Equal("Nuevo", cut.Find("#name").GetAttribute("value"));
        Assert.Contains("Crear Nuevo Producto", cut.Find(".product-form-container h4").TextContent);
    }

    [Fact]
    public async Task Create_WithStock0FromTheDistributor_AsksAndSavesOnlyIfConfirmed()
    {
        await LoadCatalog(new DistributorProduct { Code = "B7", Name = "Toallitas", WebPrice = 900m, InStock = true });
        var cut = Open(0);
        cut.Find("#code").Input("B7");
        cut.Find("#code").FocusOut();
        cut.WaitForAssertion(() => Assert.Equal("Toallitas", cut.Find("#name").GetAttribute("value")));
        cut.Find("#sale-price").Input("1500");

        Confirm(false);
        await cut.Find(".product-form-container .btn-success").ClickAsync(new MouseEventArgs());
        Assert.Empty(await T.Products.GetAllAsync());

        Confirm(true);
        await cut.Find(".product-form-container .btn-success").ClickAsync(new MouseEventArgs());
        Assert.Equal("B7", Assert.Single(await T.Products.GetAllAsync()).Code);
    }

    [Fact]
    public async Task Editing_ToTheCodeOfAnotherProduct_IsNotSaved()
    {
        await T.NewProduct("Pañal", code: "A1");
        var other = await T.NewProduct("Otro", code: "B2");
        var cut = Open(2);

        cut.FindAll("button[title=Editar]")[1].Click();
        cut.Find("#code").Input("a1");
        await cut.Find(".product-form-container .btn-success").ClickAsync(new MouseEventArgs());

        Assert.Contains("Ya existe Pañal con el código a1", cut.Markup);
        Assert.Equal("B2", (await T.Products.GetByIdAsync(other.Id))!.Code);
    }

    [Fact]
    public void SuggestedPrice_UsesTheExpectedMargin_25ByDefault()
    {
        var cut = Open(0);

        cut.Find("#purchase-price").Input("1000");

        cut.WaitForAssertion(() => Assert.Matches(@"sugerido: \$1250[.,]00 \(25%\)", cut.Find(".suggested-price").TextContent));
    }

    [Fact]
    public async Task Edit_KeepsAPhoneChangeAppliedWhileTheFormWasOpen()
    {
        var p = await T.NewProduct("Viejo", stock: 5, price: 100);
        var cut = Open(1);
        cut.Find("button[title=Editar]").Click();

        // A phone edit to the sale price arrives while the form is open.
        var phone = (await T.Products.GetByIdAsync(p.Id))!;
        phone.SalePrice = 130;
        await T.Products.UpdateAsync(phone);

        cut.Find("#name").Input("Nuevo");
        await cut.Find(".product-form-container .btn-success").ClickAsync(new MouseEventArgs());

        var read = (await T.Products.GetByIdAsync(p.Id))!;
        Assert.Equal(("Nuevo", 130m), (read.Name, read.SalePrice));
    }

    [Fact]
    public async Task Edit_StockWithACountOpen_Warns()
    {
        await T.NewProduct("A", stock: 5);
        Assert.True((await T.StockCounts.StartAsync()).ok);
        var cut = Open(1);

        cut.Find("button[title=Editar]").Click();
        Assert.Empty(cut.FindAll(".stock-count-warning"));
        cut.Find("#stock").Input("9");

        cut.WaitForAssertion(() => Assert.Contains("arqueo en curso", cut.Find(".stock-count-warning").TextContent));
    }

    [Fact]
    public async Task Share_ChosenProducts_OpensWhatsAppWithThePhoneMessage()
    {
        await T.NewProduct("Pañal", stock: 3, price: 5500, description: "XG");
        await T.NewProduct("Sin stock", stock: 0);
        var cut = Open(2);

        var buttons = cut.FindAll(".products-table-section .share-add");
        Assert.True(buttons[1].HasAttribute("disabled"));
        buttons[0].Click();
        cut.Find(".share-panel .share-info").Click();

        var link = Assert.Single(WhatsAppLinks);
        var text = Uri.UnescapeDataString(link["whatsapp://send?text=".Length..]);
        Assert.Contains("• Pañal – XG – $5.500", text);
        Assert.StartsWith("Actualmente tenemos estos productos:", text);
    }

    [Fact]
    public async Task Share_SaleMessage_UsesTheQuantityCappedToStock()
    {
        await T.NewProduct("Pañal", stock: 2, price: 5500);
        var cut = Open(1);

        cut.Find(".share-add").Click();
        var plus = cut.FindAll(".share-qty button")[1];
        plus.Click();
        Assert.True(cut.FindAll(".share-qty button")[1].HasAttribute("disabled"));
        cut.Find(".share-sale").Click();

        var text = Uri.UnescapeDataString(WhatsAppLinks.Single()["whatsapp://send?text=".Length..]);
        Assert.Contains("• 2x Pañal – $11.000 (2 x $5.500)", text);
        Assert.Contains("El total es de $11.000 (2 ítems).", text);
    }

    [Fact]
    public async Task DoubleClickOnRow_OpensEdit()
    {
        await T.NewProduct("A");
        var cut = Open(1);

        cut.Find("tbody tr").DoubleClick();

        Assert.Contains("Editar Producto", cut.Find(".product-form-container h4").TextContent);
    }

    [Fact]
    public async Task CancelEdit_SavesNothing()
    {
        var p = await T.NewProduct("Original");
        var cut = Open(1);
        cut.Find("button[title=Editar]").Click();
        cut.Find("#name").Input("Cambiado");

        cut.Find(".product-form-container .btn-secondary").Click();

        Assert.Equal("Original", (await T.Products.GetByIdAsync(p.Id))!.Name);
        Assert.Contains("Crear Nuevo Producto", cut.Find(".product-form-container h4").TextContent);
    }

    [Fact]
    public async Task Delete_AsksForConfirmation()
    {
        var p = await T.NewProduct();
        var cut = Open(1);

        Confirm(false);
        await cut.Find("button[title=Eliminar]").ClickAsync(new MouseEventArgs());
        Assert.NotNull(await T.Products.GetByIdAsync(p.Id));

        JSInterop.Setup<bool>("confirm", _ => true).SetResult(true);
        await cut.Find("button[title=Eliminar]").ClickAsync(new MouseEventArgs());
        Assert.Null(await T.Products.GetByIdAsync(p.Id));
    }

    [Theory]
    [InlineData("cod", "PorCodigo")]
    [InlineData("PORNOMBRE", "PorNombre")]
    [InlineData("rubro", "PorCategoria")]
    [InlineData("detalle", "PorDescripcion")]
    public async Task Filter_ByCodeNameCategoryOrDescription(string text, string expected)
    {
        await T.NewProduct("PorCodigo", code: "COD-1");
        await T.NewProduct("PorNombre");
        await T.NewProduct("PorCategoria", category: "Rubro");
        await T.NewProduct("PorDescripcion", description: "Detalle");
        var cut = Open(4);

        cut.Find(".product-filter").Input(text);

        Assert.Equal([expected], Names(cut));
    }

    [Fact]
    public async Task StockFilter_OutOfStockAndBelowMin_AndClear()
    {
        await T.NewProduct("Cero", stock: 0, minStock: 5);
        await T.NewProduct("Bajo", stock: 2, minStock: 5);
        await T.NewProduct("Justo", stock: 5, minStock: 5);
        var cut = Open(3);

        cut.Find(".stock-filter").Change("OutOfStock");
        Assert.Equal(["Cero"], Names(cut));

        cut.Find(".stock-filter").Change("BelowMin");
        Assert.Equal(["Bajo"], Names(cut));

        cut.Find(".reset-filters").Click();
        Assert.Equal(3, Names(cut).Count);
    }

    [Fact]
    public async Task Filter_NoMatches_SaysSo()
    {
        await T.NewProduct();
        var cut = Open(1);

        cut.Find(".product-filter").Input("zzz");

        Assert.Contains("No hay productos que coincidan", cut.Markup);
    }

    [Fact]
    public async Task RowsHighlightZeroAndLowStock()
    {
        await T.NewProduct("Cero", stock: 0, minStock: 5);
        await T.NewProduct("Bajo", stock: 2, minStock: 5);
        await T.NewProduct("Bien", stock: 9, minStock: 5);
        var cut = Open(3);

        var rows = cut.FindAll("tbody tr");
        Assert.Contains("stock-zero", rows[0].ClassName);
        Assert.Contains("stock-low", rows[1].ClassName);
        Assert.DoesNotContain("stock", rows[2].ClassName ?? "");
    }

    [Fact]
    public async Task DistColumn_IsLast_AndOnlyMarksCatalogProducts()
    {
        await LoadCatalog(new DistributorProduct { Code = "ABC", Name = "x" });
        await T.NewProduct("Coincide", code: " abc ");
        await T.NewProduct("No coincide", code: "zzz");
        await T.NewProduct("Sin código");
        var cut = Open(3);

        Assert.Equal("Dist.", cut.FindAll("thead th").Last().TextContent.Trim());
        var latest = cut.FindAll("tbody tr").Select(f => f.Children.Last().TextContent.Trim()).ToList();
        Assert.Equal(["✓", "", ""], latest);
    }

    [Fact]
    public async Task History_ShowsPricesAndChangesCollapsed()
    {
        var p = await T.NewProduct(cost: 100, price: 150);
        p.SalePrice = 200;
        await T.Products.UpdateAsync(p);
        var cut = Open(1);

        await cut.Find(".action-buttons button:nth-child(2)").ClickAsync(new MouseEventArgs());

        var modal = cut.WaitForElement(".modal-content");
        Assert.Contains("(2 registros)", modal.TextContent);
        Assert.Empty(modal.QuerySelectorAll("table"));

        cut.FindAll(".section-toggle")[0].Click();
        cut.WaitForAssertion(() => Assert.Contains("$100.00 (100.0%)", cut.Find(".modal-content").TextContent));
    }

    [Fact]
    public async Task FromDistributor_PrefillsNewProduct_WithWebPriceAsCost()
    {
        await LoadCatalog(new DistributorProduct { Code = "A1", Name = "Pañal", Category = "Bebé", Description = "M UxB: 2 | UxD: 1", WebPrice = 94.5m });
        int id;
        await using (var db = T.Context())
            id = db.DistributorProducts.Single().Id;
        Services.GetRequiredService<NavigationManager>().NavigateTo($"products?distributor={id}");

        var cut = Render<Products>();

        cut.WaitForAssertion(() => Assert.Contains("NO está en tus productos", cut.Markup));
        Assert.Equal("A1", cut.Find("#code").GetAttribute("value"));
        Assert.Equal("Pañal", cut.Find("#name").GetAttribute("value"));
        Assert.Equal("Bebé", cut.Find("#category").GetAttribute("value"));
        Assert.Equal("M", cut.Find("#description").GetAttribute("value"));
        Assert.Equal(94.5m, decimal.Parse(cut.Find("#purchase-price").GetAttribute("value")!));
        // Decision: sale price and stock are filled in by hand.
        Assert.Equal(0m, decimal.Parse(cut.Find("#sale-price").GetAttribute("value")!));
        Assert.False(cut.Find(".product-form-container .btn-success").HasAttribute("disabled"));
        Assert.True(Guard.IsDirty);
    }
}

public class DistributorPageTests : PageTest
{
    private BunitAuthorizationContext AuthorizationOf => this.AddAuthorization();

    private async Task<IRenderedComponent<Distributor>> Open(int rows, params DistributorProduct[] catalog)
    {
        AuthorizationOf.SetAuthorized("juana");
        await LoadCatalog(catalog);
        var cut = Render<Distributor>();
        cut.WaitForAssertion(() => Assert.Equal(rows, cut.FindAll("tbody tr").Count));
        return cut;
    }

    private static DistributorProduct Prod(string code = "A1", decimal? web = 100m, bool stock = true, string? category = null) =>
        new() { Code = code, Name = "Prod " + code, WebPrice = web, InStock = stock, Category = category };

    [Fact]
    public async Task Share_UsesTheSuggestedPrice_NeverTheWebPrice()
    {
        var cut = await Open(1, Prod("A1", web: 1000m));

        // 25% by default; without a margin a product that is not ours cannot be shared.
        cut.WaitForAssertion(() => Assert.Equal("25", cut.Find("#margin").GetAttribute("value")));
        cut.Find("#margin").Input("");
        Assert.True(cut.Find(".share-add").HasAttribute("disabled"));
        cut.Find("#margin").Input("30");
        cut.Find(".share-add").Click();
        cut.Find(".share-info").Click();

        var text = Uri.UnescapeDataString(WhatsAppLinks.Single()["whatsapp://send?text=".Length..]);
        Assert.Contains("• Prod A1 – $1.300", text);
        Assert.DoesNotContain("$1.000", text);
    }

    [Fact]
    public async Task Share_UsesOurOwnPrice_WhenWeAlreadySellIt()
    {
        await T.NewProduct("Mío", code: "A1", price: 1500);
        var cut = await Open(1, Prod("A1", web: 1000m));

        cut.Find(".share-add").Click();
        cut.Find(".share-info").Click();

        Assert.Contains("%241.500", WhatsAppLinks.Single());
    }

    [Fact]
    public async Task Share_IsNotPossibleWithoutStockAtTheDistributor()
    {
        await T.NewProduct("Mío", code: "A1", price: 1500);
        var cut = await Open(1, Prod("A1", stock: false));

        Assert.True(cut.Find(".share-add").HasAttribute("disabled"));
    }

    [Fact]
    public async Task Add_FromTheCatalog_RequiresTheSalePrice()
    {
        await LoadCatalog(Prod("A1", web: 100m));
        int id;
        await using (var db = T.Context())
            id = db.DistributorProducts.Single().Id;
        Services.GetRequiredService<NavigationManager>().NavigateTo($"products?distributor={id}");
        var cut = Render<Products>();
        cut.WaitForAssertion(() => Assert.Equal("A1", cut.Find("#code").GetAttribute("value")));

        await cut.Find(".product-form-container .btn-success").ClickAsync(new MouseEventArgs());

        Assert.Contains("Completá el precio de venta", cut.Markup);
        Assert.Empty(await T.Products.GetAllAsync());

        cut.Find("#sale-price").Input("150");
        Confirm(true);
        await cut.Find(".product-form-container .btn-success").ClickAsync(new MouseEventArgs());

        Assert.Equal(150m, Assert.Single(await T.Products.GetAllAsync()).SalePrice);
    }

    [Fact]
    public async Task NoCatalog_SaysSo()
    {
        AuthorizationOf.SetAuthorized("juana");
        var cut = Render<Distributor>();
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("El catálogo está vacío", cut.Markup);
            Assert.Contains("Todavía no se sincronizó", cut.Markup);
        });
    }

    [Theory]
    [InlineData("30", "$130.00")]
    [InlineData("0", "$100.00")]
    [InlineData("12.5", "$112.50")]
    public async Task SuggestedPrice_IsWebPricePlusMargin(string ganancia, string expected)
    {
        var cut = await Open(1, Prod());

        cut.Find("#margin").Input(ganancia);

        Assert.Contains(expected, cut.Find("tbody tr").TextContent);
    }

    [Fact]
    public async Task SuggestedPrice_WithoutMarginOrWebPrice_ShowsDash()
    {
        var cut = await Open(1, Prod(web: null));

        cut.Find("#margin").Input("30");

        Assert.Equal("—", cut.Find("tbody tr").Children[7].TextContent.Trim());
    }

    [Fact]
    public async Task Margin_IsRememberedBetweenSessions()
    {
        JSInterop.Setup<string?>("localStorage.getItem", "distribuidor.gananciaPct").SetResult("25");

        var cut = await Open(1, Prod());

        cut.WaitForAssertion(() => Assert.Contains("$125.00", cut.Find("tbody tr").TextContent));
    }

    [Fact]
    public async Task Filters_TextCategoryAndStock_AndClearKeepsMargin()
    {
        var cut = await Open(3, Prod("A1", category: "Bebé"), Prod("B2", stock: false), Prod("C3"));
        cut.Find("#margin").Input("10");

        cut.Find("input[type=text]").Input("b2");
        Assert.Single(cut.FindAll("tbody tr"));
        cut.Find("input[type=text]").Input("");

        cut.Find("select").Change("Bebé");
        Assert.Single(cut.FindAll("tbody tr"));
        cut.Find("select").Change("");

        cut.Find("#only-in-stock").Change(true);
        Assert.Equal(2, cut.FindAll("tbody tr").Count);

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Limpiar").Click();
        Assert.Equal(3, cut.FindAll("tbody tr").Count);
        Assert.Contains("$110.00", cut.Find("tbody tr").TextContent);
    }

    [Fact]
    public async Task Add_OpensPrefilledNewProduct()
    {
        var cut = await Open(1, Prod());
        var id = (await Distributor.GetAllAsync())[0].Id;

        cut.Find("tbody tr button:not(.share-add)").Click();

        Assert.EndsWith($"products?distributor={id}", Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public async Task OwnProduct_ShowsTickAndRemove_CaseInsensitive()
    {
        await T.NewProduct(code: " a1 ");

        var cut = await Open(2, Prod("A1"), Prod("B2"));

        var rows = cut.FindAll("tbody tr");
        Assert.Contains("Quitar", rows[0].TextContent);
        Assert.Contains("✓", rows[0].TextContent);
        Assert.Contains("+ Agregar", rows[1].TextContent);
    }

    [Fact]
    public async Task Remove_Confirmed_DeletesAllWithThatCodeWithoutAffectingSales()
    {
        var a = await T.NewProduct("Uno", code: "A1", price: 100);
        // A repeated code only exists in older databases: it cannot be created anymore.
        await using (var db = T.Context())
        {
            db.Products.Add(new Product { Name = "Dos", Code = "a1" });
            await db.SaveChangesAsync();
        }
        await T.Sell(a, 2);
        Confirm(true);
        var cut = await Open(1, Prod("A1"));

        await cut.Find("tbody tr button:not(.share-add)").ClickAsync(new MouseEventArgs());

        Assert.Empty(await T.Products.GetAllAsync());
        Assert.Equal(200m, Assert.Single(await T.Sales.GetProfitReportAsync()).TotalRevenue);
        cut.WaitForAssertion(() => Assert.Contains("+ Agregar", cut.Find("tbody tr").TextContent));
    }

    [Fact]
    public async Task Remove_NotConfirmed_Keeps()
    {
        await T.NewProduct(code: "A1");
        Confirm(false);
        var cut = await Open(1, Prod("A1"));

        await cut.Find("tbody tr button:not(.share-add)").ClickAsync(new MouseEventArgs());

        Assert.Single(await T.Products.GetAllAsync());
    }

    [Fact]
    public async Task Sync_EmployeeDoesNotSeeIt()
    {
        var cut = await Open(1, Prod());

        Assert.DoesNotContain("Sincronizar ahora", cut.Markup);
        Assert.DoesNotContain("No se encontró el sincronizador", cut.Markup);
    }

    [Fact]
    public void Sync_AdminSeesIt_AndWarnsIfScraperIsMissing()
    {
        var admin = this.AddAuthorization();
        admin.SetAuthorized("admin");
        admin.SetRoles("Admin");

        var cut = Render<Distributor>();

        cut.WaitForAssertion(() => Assert.Contains("Sincronizar ahora", cut.Markup));
        Assert.Contains("No se encontró el sincronizador", cut.Markup);
    }

    [Fact]
    public async Task LastSync_ShowsDateAndCount()
    {
        await using (var db = T.Context())
        {
            db.DistributorSyncs.Add(new DistributorSync { GeneratedAt = new DateTime(2026, 3, 10, 8, 5, 0), Count = 7, UserName = "juana" });
            await db.SaveChangesAsync();
        }

        var cut = await Open(1, Prod());

        var text = cut.Find(".dist-header").TextContent;
        Assert.Contains("10/03/2026 08:05", text);
        Assert.Contains("7 productos", text);
        Assert.Contains("por juana", text);
    }
}

public class StockCountsPageTests : PageTest
{
    private async Task<IRenderedComponent<StockCounts>> OpenInProgress(int rows)
    {
        Assert.True((await T.StockCounts.StartAsync()).ok);
        var cut = Render<StockCounts>();
        cut.WaitForAssertion(() => Assert.Equal(rows, cut.FindAll(".count-table tbody tr").Count));
        return cut;
    }

    private async Task<StockCountItem> SavedItem() => Assert.Single((await T.StockCounts.GetInProgressAsync())!.Items);

    private static IElement Row(IRenderedComponent<StockCounts> cut, string product) =>
        cut.FindAll(".count-table tbody tr").First(f => f.TextContent.Contains(product));

    private static Task Button(IRenderedComponent<StockCounts> cut, string text) =>
        cut.FindAll("button").First(b => b.TextContent.Trim() == text).ClickAsync(new MouseEventArgs());

    [Fact]
    public async Task Start_TakesSnapshotAndShowsList()
    {
        await T.NewProduct("Pañal", stock: 7);
        var cut = Render<StockCounts>();
        cut.WaitForAssertion(() => Assert.Contains("Iniciar arqueo", cut.Markup));

        await Button(cut, "Iniciar arqueo");

        cut.WaitForAssertion(() => Assert.Contains("en curso", cut.Find(".count-header").TextContent));
        var row = cut.Find(".count-table tbody tr");
        Assert.Contains("Pañal", row.TextContent);
        Assert.Equal("7", row.Children[5].TextContent.Trim());
    }

    [Fact]
    public async Task NoProducts_DoesNotStart_AndWarns()
    {
        var cut = Render<StockCounts>();
        cut.WaitForAssertion(() => Assert.Contains("Iniciar arqueo", cut.Markup));

        await Button(cut, "Iniciar arqueo");

        Assert.Null(await T.StockCounts.GetInProgressAsync());
        JSInterop.VerifyInvoke("alert");
    }

    [Fact]
    public async Task Resumes_TheCountLeftInProgress()
    {
        await T.NewProduct();
        var arqueo = await T.StockCounts.StartAsync();
        var item = (await T.StockCounts.GetInProgressAsync())!.Items[0];
        item.Verified = true;
        await T.StockCounts.SaveItemAsync(item);

        var cut = Render<StockCounts>();

        cut.WaitForAssertion(() => Assert.Contains("1 de 1 verificados", cut.Markup));
    }

    [Fact]
    public async Task MarkVerified_IsSavedRightAway()
    {
        await T.NewProduct();
        var cut = await OpenInProgress(1);

        await cut.Find(".count-check").ChangeAsync(new ChangeEventArgs { Value = true });

        Assert.True((await SavedItem()).Verified);
        cut.WaitForAssertion(() => Assert.Contains("row-verified", cut.Find(".count-table tbody tr").ClassName));
    }

    [Fact]
    public async Task EnterDifference_MarksVerifiedComputesCountedAndTotals()
    {
        await T.NewProduct(stock: 10, cost: 100);
        var cut = await OpenInProgress(1);

        await cut.Find(".diff-input").ChangeAsync(new ChangeEventArgs { Value = "-3" });

        var saved = await SavedItem();
        Assert.Equal((-3, true, 7), (saved.Difference, saved.Verified, saved.Counted));
        cut.WaitForAssertion(() =>
        {
            var row = cut.Find(".count-table tbody tr");
            Assert.Contains("row-difference", row.ClassName);
            Assert.Equal("7", row.Children[7].TextContent.Trim());
            var header = cut.Find(".count-header").TextContent;
            Assert.Contains("Faltan: 3 u ($300.00 a costo)", header);
            Assert.Contains("1 de 1 verificados", header);
        });
    }

    [Fact]
    public async Task CountedCannotBeNegative()
    {
        await T.NewProduct(stock: 2);
        var cut = await OpenInProgress(1);

        await cut.Find(".diff-input").ChangeAsync(new ChangeEventArgs { Value = "-50" });

        Assert.Equal(-2, (await SavedItem()).Difference);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    public async Task InvalidDifference_IsTakenAsZero(string value)
    {
        await T.NewProduct();
        var cut = await OpenInProgress(1);

        await cut.Find(".diff-input").ChangeAsync(new ChangeEventArgs { Value = value });

        Assert.Equal(0, (await SavedItem()).Difference);
    }

    [Fact]
    public async Task Note_IsSavedTrimmed()
    {
        await T.NewProduct();
        var cut = await OpenInProgress(1);

        await cut.Find("input[placeholder^=Motivo]").ChangeAsync(new ChangeEventArgs { Value = "  rotos " });

        Assert.Equal("rotos", (await SavedItem()).Note);
    }

    [Fact]
    public async Task Filters_SearchCategoryUnverifiedWithDifference_AndClear()
    {
        await T.NewProduct("Uno", category: "Alfa", code: "COD1");
        await T.NewProduct("Dos", category: "Beta");
        await T.NewProduct("Tres", category: "Beta");
        var cut = await OpenInProgress(3);
        int Rows() => cut.FindAll(".count-table tbody tr").Count;

        cut.Find("input[placeholder^=Código]").Input("cod1");
        Assert.Equal(1, Rows());
        cut.Find("input[placeholder^=Código]").Input("");

        cut.Find("select").Change("Beta");
        Assert.Equal(2, Rows());
        cut.Find("select").Change("");

        await Row(cut, "Dos").QuerySelector(".diff-input")!.ChangeAsync(new ChangeEventArgs { Value = "1" });
        cut.Find("#only-unverified").Change(true);
        Assert.Equal(2, Rows());
        cut.Find("#only-unverified").Change(false);

        cut.Find("#only-difference").Change(true);
        Assert.Equal(1, Rows());
        Assert.Contains("1 de 3 productos", cut.Markup);

        await Button(cut, "Limpiar");
        Assert.Equal(3, Rows());
    }

    [Fact]
    public async Task Finish_Confirmed_AdjustsStockAndMovesToHistory()
    {
        var p = await T.NewProduct("Pañal", stock: 10, cost: 100);
        Confirm(true);
        var cut = await OpenInProgress(1);
        await cut.Find(".diff-input").ChangeAsync(new ChangeEventArgs { Value = "-3" });
        await cut.Find("input[placeholder^=Motivo]").ChangeAsync(new ChangeEventArgs { Value = "rotos" });

        await Button(cut, "Finalizar arqueo");

        Assert.Equal(7, await T.Stock(p.Id));
        cut.WaitForAssertion(() => Assert.Contains("Iniciar arqueo", cut.Markup));
        Assert.Contains("3 u · $300.00", cut.Find("table").TextContent);

        // The chevron only expands the products with changes.
        cut.Find(".chevron-btn").Click();
        var details = cut.Find(".detail-row").TextContent;
        Assert.Contains("Pañal", details);
        Assert.Contains("rotos", details);
        Assert.Contains("-$300.00".Replace("-$", "$-"), details);
    }

    [Fact]
    public async Task Finish_NotConfirmed_ChangesNothing()
    {
        var p = await T.NewProduct(stock: 10);
        Confirm(false);
        var cut = await OpenInProgress(1);
        await cut.Find(".diff-input").ChangeAsync(new ChangeEventArgs { Value = "-3" });

        await Button(cut, "Finalizar arqueo");

        Assert.Equal(10, await T.Stock(p.Id));
        Assert.NotNull(await T.StockCounts.GetInProgressAsync());
    }

    [Fact]
    public async Task Finish_WarnsHowManyUnverifiedAndWhatWillBeAdjusted()
    {
        await T.NewProduct("A");
        await T.NewProduct("B");
        Confirm(false);
        var cut = await OpenInProgress(2);
        await Row(cut, "A").QuerySelector(".diff-input")!.ChangeAsync(new ChangeEventArgs { Value = "-1" });

        await Button(cut, "Finalizar arqueo");

        var message = (string)JSInterop.VerifyInvoke("confirm").Arguments[0]!;
        Assert.Contains("1 producto(s) sin verificar", message);
        Assert.Contains("ajustar el stock de 1 producto(s): faltan 1 u, sobran 0 u", message);
    }

    [Fact]
    public async Task Discard_Confirmed_DeletesWithoutTouchingStock()
    {
        var p = await T.NewProduct(stock: 10);
        Confirm(true);
        var cut = await OpenInProgress(1);
        await cut.Find(".diff-input").ChangeAsync(new ChangeEventArgs { Value = "-3" });

        await Button(cut, "Descartar");

        Assert.Null(await T.StockCounts.GetInProgressAsync());
        Assert.Equal(10, await T.Stock(p.Id));
        cut.WaitForAssertion(() => Assert.Contains("Iniciar arqueo", cut.Markup));
    }

    [Fact]
    public async Task History_NoDifferences_SaysSo()
    {
        await T.NewProduct();
        await T.StockCounts.StartAsync();
        await T.StockCounts.FinishAsync((await T.StockCounts.GetInProgressAsync())!.Id);

        var cut = Render<StockCounts>();
        cut.WaitForElement(".chevron-btn").Click();

        Assert.Contains("el stock coincidió", cut.Find(".detail-row").TextContent);
    }
}
