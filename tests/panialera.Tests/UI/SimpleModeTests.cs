using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using panialera.Components.Layout;
using panialera.Components.Pages;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.UI;

// "Modo simple": only Productos, Distribuidor, Ventas and Clientes, with fewer columns and buttons.
public class SimpleModeTests : PageTest
{
    [Theory]
    [InlineData("products", true)]
    [InlineData("products?distributor=3", true)]
    [InlineData("sales", true)]
    [InlineData("customers", true)]
    [InlineData("distributor", true)]
    [InlineData("account", true)]
    [InlineData("login", true)]
    [InlineData("", false)] // the start goes to Ventas
    [InlineData("stock-counts", false)]
    [InlineData("expenses", false)]
    [InlineData("todos", false)]
    [InlineData("reports", false)]
    [InlineData("insights", false)]
    [InlineData("insights/ia", false)]
    [InlineData("errors", false)]
    [InlineData("users", false)]
    [InlineData("audit", false)]
    public void Only_the_simple_pages_are_allowed(string path, bool allowed)
    {
        Assert.Equal(allowed, SimpleMode.Allows(path));
    }

    [Fact]
    public async Task It_is_remembered_on_this_pc()
    {
        var saved = JSInterop.SetupVoid("localStorage.setItem", "modoSimple", "1");
        saved.SetVoidResult();

        await TurnOnSimpleMode();

        Assert.True(Simple.IsOn);
        Assert.Single(saved.Invocations);
    }

    [Fact]
    public async Task It_starts_as_it_was_left()
    {
        JSInterop.Setup<string?>("localStorage.getItem", "modoSimple").SetResult("1");
        var raised = 0;
        Simple.Changed += () => raised++;

        await Simple.LoadAsync(JSInterop.JSRuntime);

        Assert.True(Simple.IsOn);
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task Menu_has_only_the_four_sections_and_the_name_goes_to_sales()
    {
        var auth = this.AddAuthorization();
        auth.SetAuthorized("admin");
        auth.SetRoles("Admin");
        var cut = Render<NavMenu>();

        await TurnOnSimpleMode();

        cut.WaitForAssertion(() => Assert.Equal(["Productos", "Distribuidor", "Ventas", "Clientes"],
            cut.FindAll(".nav-item").Select(n => n.TextContent.Trim()).ToList()));
        Assert.Empty(cut.FindAll(".nav-home"));
        Assert.Equal("sales", cut.Find(".navbar-brand").GetAttribute("href"));
    }

    private IRenderedComponent<MainLayout> Layout(string at)
    {
        this.AddAuthorization().SetAuthorized("juana");
        Services.GetRequiredService<NavigationManager>().NavigateTo(at);
        return Render<MainLayout>(p => p.Add(l => l.Body, b => b.AddContent(0, "pantalla")));
    }

    private string Here => Services.GetRequiredService<NavigationManager>().ToBaseRelativePath(
        Services.GetRequiredService<NavigationManager>().Uri);

    [Fact]
    public async Task Turning_it_on_in_a_hidden_page_goes_to_sales_and_hides_the_note()
    {
        var cut = Layout("reports");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".todo-note")));
        Assert.False(cut.Find("#simple-mode").HasAttribute("checked"));

        await cut.InvokeAsync(() => cut.Find("#simple-mode").Change(true));

        cut.WaitForAssertion(() => Assert.Equal("sales", Here));
        Assert.True(Simple.IsOn);
        Assert.Empty(cut.FindAll(".todo-note"));
        Assert.Contains("on", cut.Find(".simple-mode-switch").ClassList);
    }

    [Fact]
    public async Task In_simple_mode_the_start_and_hidden_pages_go_to_sales()
    {
        var cut = Layout("products");
        await TurnOnSimpleMode();
        var nav = Services.GetRequiredService<NavigationManager>();

        nav.NavigateTo("customers");
        Assert.Equal("customers", Here);

        nav.NavigateTo("");
        cut.WaitForAssertion(() => Assert.Equal("sales", Here));

        nav.NavigateTo("expenses");
        cut.WaitForAssertion(() => Assert.Equal("sales", Here));
    }

    [Fact]
    public async Task Turning_it_off_stays_and_shows_everything_again()
    {
        var cut = Layout("products");
        await TurnOnSimpleMode();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".todo-note")));

        await cut.InvokeAsync(() => cut.Find("#simple-mode").Change(false));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".todo-note")));
        Assert.False(Simple.IsOn);
        Assert.Equal("products", Here);
    }

    [Fact]
    public async Task Products_list_drops_the_extra_columns_filters_and_buttons()
    {
        await T.NewProduct("Pañal", code: "C1", description: "Talle M", minStock: 5);
        await TurnOnSimpleMode();

        var cut = Render<Products>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("tbody tr")));

        var headers = cut.FindAll("thead th").Select(h => h.TextContent.Trim()).ToList();
        Assert.DoesNotContain("ID", headers);
        Assert.DoesNotContain("Stock Mín.", headers);
        Assert.DoesNotContain("Últ. actualización", headers);
        Assert.DoesNotContain("Dist.", headers);
        Assert.Contains("Descripción", headers);
        Assert.Equal(headers.Count, cut.Find("tbody tr").Children.Length);
        Assert.Contains("Talle M", cut.Find("tbody tr").TextContent);

        Assert.Single(cut.FindAll(".product-filter"));
        Assert.Empty(cut.FindAll(".stock-filter"));
        Assert.Empty(cut.FindAll(".reset-filters"));

        Assert.Equal(["Editar"], cut.FindAll("tbody .action-btn").Select(b => b.GetAttribute("title")).ToList());
        Assert.Single(cut.FindAll("tbody .share-add")); // sharing stays
    }

    [Fact]
    public async Task Turning_it_on_redraws_the_open_products_screen()
    {
        await T.NewProduct("Pañal");
        var cut = Render<Products>();
        cut.WaitForAssertion(() => Assert.Contains("Stock Mín.", cut.Find("thead").TextContent));

        await TurnOnSimpleMode();

        cut.WaitForAssertion(() => Assert.DoesNotContain("Stock Mín.", cut.Find("thead").TextContent));
    }

    [Fact]
    public async Task Editing_shows_only_stock_and_prices_and_keeps_the_rest()
    {
        await LogIn();
        var p = await T.NewProduct("Pañal", stock: 4, cost: 100m, price: 150m, code: "C1", category: "Bebé",
            description: "Talle M", minStock: 5);
        await TurnOnSimpleMode();
        var cut = Render<Products>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("tbody tr")));

        cut.Find("tbody .action-btn[title=Editar]").Click();

        cut.WaitForAssertion(() => Assert.Contains("Pañal", cut.Find(".simple-edit-product").TextContent));
        Assert.Contains("C1", cut.Find(".simple-edit-product").TextContent);
        foreach (var hidden in new[] { "#code", "#name", "#category", "#description", "#min-stock", "#product-image-input" })
            Assert.Empty(cut.FindAll(hidden));

        cut.Find("#stock").Input("9");
        cut.Find("#purchase-price").Input("110");
        cut.Find("#sale-price").Input("170");
        await cut.Find(".product-form-container .btn-success").ClickAsync(new MouseEventArgs());

        var saved = Assert.Single(await T.Products.GetAllAsync());
        Assert.Equal((9, 110m, 170m), (saved.Stock, saved.PurchasePrice, saved.SalePrice));
        Assert.Equal(("C1", "Pañal", "Bebé", "Talle M", 5), (saved.Code, saved.Name, saved.Category, saved.Description, saved.MinStock));
        Assert.Equal(p.Id, saved.Id);
    }

    [Fact]
    public async Task Creating_still_asks_for_everything()
    {
        await TurnOnSimpleMode();

        var cut = Render<Products>();
        cut.WaitForAssertion(() => Assert.Contains("No hay productos", cut.Markup));

        Assert.Contains("Crear Nuevo Producto", cut.Find(".product-form-container h4").TextContent);
        foreach (var field in new[] { "#code", "#name", "#category", "#description", "#stock", "#min-stock", "#purchase-price", "#sale-price", "#product-image-input" })
            Assert.Single(cut.FindAll(field));
    }

    [Fact]
    public async Task Distributor_has_no_remove_button()
    {
        this.AddAuthorization().SetAuthorized("juana");
        await T.NewProduct(code: "A1");
        await LoadCatalog(new DistributorProduct { Code = "A1", Name = "Prod A1", WebPrice = 100m, InStock = true },
                          new DistributorProduct { Code = "B2", Name = "Prod B2", WebPrice = 100m, InStock = true });
        await TurnOnSimpleMode();

        var cut = Render<Distributor>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("tbody tr").Count));

        var rows = cut.FindAll("tbody tr");
        Assert.Contains("✓", rows[0].TextContent);
        Assert.DoesNotContain("Quitar", rows[0].TextContent);
        Assert.Contains("+ Agregar", rows[1].TextContent);
    }
}
