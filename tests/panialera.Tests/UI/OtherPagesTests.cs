using System.Reflection;
using System.Runtime.CompilerServices;
using Bunit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using panialera.Components.Layout;
using panialera.Components.Pages;
using panialera.Models;

namespace panialera.Tests.UI;

public class ReportsPageTests : PageTest
{
    private static string Valor(IRenderedComponent<Reports> cut, string card) =>
        cut.Find($".{card} .summary-value").TextContent.Trim();

    private IRenderedComponent<Reports> Open(Action<IRenderedComponent<Reports>>? wait = null)
    {
        var cut = Render<Reports>();
        cut.WaitForElement(".summary-card");
        return cut;
    }

    private async Task Datos()
    {
        var a = await T.NewProduct("A", stock: 10, cost: 100, price: 150);
        await T.Sell(a, 2, PaymentType.Cash, discount: 20, reason: "Redondeo");       // +300, gan 100
        await T.Sell(a, 1, PaymentType.MercadoPago);                                   // +150, gan 50
        var voided = await T.Sell(a, 3);
        await T.Sales.VoidSaleAsync(voided.Id);
        await T.Expenses.AddAsync(new Expense { Name = "Luz", Amount = 30, Date = DateTime.Now, PaymentType = PaymentType.MercadoPago });
    }

    [Fact]
    public async Task Cards_ComputeRevenueProfitDiscountsExpensesAndNet()
    {
        await Datos();

        var cut = Open();

        cut.WaitForAssertion(() =>
        {
            Assert.Equal("$450.00", Valor(cut, "summary-revenue"));
            Assert.Equal("$150.00", Valor(cut, "summary-profit"));
            Assert.Equal("$20.00", Valor(cut, "summary-discounts"));
            Assert.Equal("$30.00", Valor(cut, "summary-expenses"));
            Assert.Equal("$100.00", Valor(cut, "summary-net"));
        });
    }

    [Fact]
    public async Task PaymentType_SplitsRevenueAndTablesIntoCashAndMP()
    {
        await Datos();
        var cut = Open();

        await cut.Find("#split-by-payment").ChangeAsync(new ChangeEventArgs { Value = true });

        cut.WaitForAssertion(() =>
        {
            var values = cut.FindAll(".summary-revenue .summary-value-sm").Select(v => v.TextContent.Trim()).ToList();
            Assert.Equal(["$300.00", "$150.00"], values);
        });
        var texts = cut.FindAll(".reports-table-section").Select(s => s.TextContent).ToList();
        Assert.All(texts, t =>
        {
            Assert.Contains("Efectivo", t);
            Assert.Contains("Mercado Pago", t);
        });
    }

    [Fact]
    public async Task Inventory_ValuesStockAtCostAndSalePrice_IgnoringNegatives()
    {
        await T.NewProduct("A", stock: 2, cost: 100, price: 150);
        await T.NewProduct("B", stock: 0, cost: 999, price: 999);
        await T.NewProduct("C", stock: -5, cost: 999, price: 999);

        var cut = Open();

        cut.WaitForAssertion(() =>
        {
            var v = cut.FindAll(".summary-inventory .summary-value-sm").Select(x => x.TextContent.Trim()).ToList();
            Assert.Equal(["$200.00", "$300.00"], v);
        });
    }

    [Fact]
    public async Task Inventory_IgnoresFilters_ButRevenueDoesNot()
    {
        await Datos();
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal("$450.00", Valor(cut, "summary-revenue")));
        var inventory = cut.Find(".summary-inventory").TextContent;

        cut.Find("#to").Change("2000-01-01");
        await cut.FindAll("button").First(b => b.TextContent.Trim() == "Filtrar").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Equal("$0.00", Valor(cut, "summary-revenue")));
        Assert.Equal(inventory, cut.Find(".summary-inventory").TextContent);
    }

    [Fact]
    public async Task ProductFilter_OnlyAffectsProfit_NotDiscountsOrExpenses()
    {
        await Datos();
        await T.NewProduct("Otro", description: "x");
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal("$450.00", Valor(cut, "summary-revenue")));

        cut.Find("#product").Change("Otro - x");
        await cut.FindAll("button").First(b => b.TextContent.Trim() == "Filtrar").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Equal("$0.00", Valor(cut, "summary-revenue")));
        Assert.Equal("$20.00", Valor(cut, "summary-discounts"));
        Assert.Equal("$30.00", Valor(cut, "summary-expenses"));
    }

    [Fact]
    public async Task Clear_ResetsEverything()
    {
        await Datos();
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal("$450.00", Valor(cut, "summary-revenue")));
        cut.Find("#to").Change("2000-01-01");
        await cut.FindAll("button").First(b => b.TextContent.Trim() == "Filtrar").ClickAsync(new MouseEventArgs());
        cut.WaitForAssertion(() => Assert.Equal("$0.00", Valor(cut, "summary-revenue")));

        await cut.FindAll("button").First(b => b.TextContent.Trim() == "Limpiar").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Equal("$450.00", Valor(cut, "summary-revenue")));
    }
}

public class LoginPageTests : PageTest
{
    [Fact]
    public async Task Valid_LogsInAndGoesHome()
    {
        await T.NewUser("juana", password: "123");
        var cut = Render<Login>();

        cut.Find("#username").Input("  juana ");
        cut.Find("#password").Input("123");
        await cut.Find("button").ClickAsync(new MouseEventArgs());

        Assert.Equal("juana", T.Auth.CurrentUserName);
        var nav = Services.GetRequiredService<NavigationManager>();
        Assert.Equal(nav.BaseUri, nav.Uri);
    }

    [Fact]
    public async Task Wrong_ShowsErrorAndDoesNotLogIn()
    {
        await T.NewUser("juana", password: "123");
        var cut = Render<Login>();

        cut.Find("#username").Input("juana");
        cut.Find("#password").Input("mal");
        await cut.Find("button").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("Usuario o clave incorrectos", cut.Find(".alert-danger").TextContent));
        Assert.Null(T.Auth.CurrentUserName);
        Assert.False(cut.Find("button").HasAttribute("disabled"));
    }

    [Fact]
    public async Task Enter_AlsoLogsIn()
    {
        await T.NewUser("juana", password: "123");
        var cut = Render<Login>();
        cut.Find("#username").Input("juana");
        cut.Find("#password").Input("123");

        await cut.Find("#password").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal("juana", T.Auth.CurrentUserName);
    }
}

public class AccountPageTests : PageTest
{
    private static Task Cambiar(IRenderedComponent<Account> cut, string actual, string newOne, string repeat)
    {
        cut.Find("#current-password").Input(actual);
        cut.Find("#new-password").Input(newOne);
        cut.Find("#repeat-password").Input(repeat);
        return cut.Find("button").ClickAsync(new MouseEventArgs());
    }

    [Fact]
    public async Task Valid_ChangesPasswordAndClearsFields()
    {
        var u = await T.NewUser("juana", password: "vieja");
        T.Auth.SignIn(u);
        var cut = Render<Account>();

        await Cambiar(cut, "vieja", "nueva", "nueva");

        cut.WaitForAssertion(() => Assert.Contains("actualizada correctamente", cut.Find(".alert-success").TextContent));
        Assert.NotNull(await T.Users.ValidateLoginAsync("juana", "nueva"));
        Assert.Equal("", cut.Find("#new-password").GetAttribute("value"));
    }

    [Fact]
    public async Task Mismatch_DoesNotChange()
    {
        var u = await T.NewUser("juana", password: "vieja");
        T.Auth.SignIn(u);
        var cut = Render<Account>();

        await Cambiar(cut, "vieja", "nueva", "otra");

        cut.WaitForAssertion(() => Assert.Contains("no coinciden", cut.Find(".alert-danger").TextContent));
        Assert.NotNull(await T.Users.ValidateLoginAsync("juana", "vieja"));
    }

    [Fact]
    public async Task WrongCurrentPassword_ShowsError()
    {
        var u = await T.NewUser("juana", password: "vieja");
        T.Auth.SignIn(u);
        var cut = Render<Account>();

        await Cambiar(cut, "mal", "nueva", "nueva");

        cut.WaitForAssertion(() => Assert.Contains("incorrecta", cut.Find(".alert-danger").TextContent));
    }

    [Fact]
    public async Task NotLoggedIn_SaysSo()
    {
        var cut = Render<Account>();

        await Cambiar(cut, "a", "b", "b");

        cut.WaitForAssertion(() => Assert.Contains("Sesión no válida", cut.Find(".alert-danger").TextContent));
    }
}

public class ExpensesPageTests : PageTest
{
    private async Task Load(string name, decimal value) =>
        await T.Expenses.AddAsync(new Expense { Name = name, Amount = value, Date = DateTime.Now, PaymentType = PaymentType.Cash });

    [Fact]
    public async Task Create_AddsToListAndTotal()
    {
        await Load("Existente", 100);
        var cut = Render<Expenses>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("tbody tr")));

        cut.Find(".expense-form input[type=text]").Input("Luz");
        cut.Find(".expense-form input[type=number]").Input("50");
        cut.Find(".expense-form select").Change("MercadoPago");
        await cut.Find(".expense-form .btn-success").ClickAsync(new MouseEventArgs());

        var newOne = (await T.Expenses.GetAllAsync()).Single(e => e.Name == "Luz");
        Assert.Equal((50m, PaymentType.MercadoPago), (newOne.Amount, newOne.PaymentType));
        cut.WaitForAssertion(() => Assert.Contains("$150.00", cut.Find("tfoot").TextContent));
    }

    [Fact]
    public void Create_WithoutAmount_ShowsError()
    {
        var cut = Render<Expenses>();

        cut.Find(".expense-form input[type=text]").Input("Luz");
        cut.Find(".expense-form .btn-success").Click();

        cut.WaitForAssertion(() => Assert.Contains("mayor a 0", cut.Find(".alert-danger").TextContent));
    }

    [Fact]
    public async Task Filter_RecomputesTotal()
    {
        await Load("Luz", 100);
        await Load("Gas", 50);
        var cut = Render<Expenses>();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("tbody tr").Count));

        cut.Find(".expense-filter").Input("gas");

        Assert.Single(cut.FindAll("tbody tr"));
        Assert.Contains("$50.00", cut.Find("tfoot").TextContent);
    }

    [Fact]
    public async Task Edit_KeepsOriginalTime()
    {
        var hour = new DateTime(2026, 3, 10, 14, 25, 0);
        await T.Expenses.AddAsync(new Expense { Name = "Luz", Amount = 10, Date = hour });
        var cut = Render<Expenses>();
        cut.WaitForElement("button[title=Editar]").Click();

        cut.Find(".expense-form input[type=number]").Input("20");
        await cut.Find(".expense-form .btn-success").ClickAsync(new MouseEventArgs());

        var e = Assert.Single(await T.Expenses.GetAllAsync());
        Assert.Equal((20m, hour), (e.Amount, e.Date));
    }

    [Fact]
    public async Task Delete_AsksForConfirmation()
    {
        await Load("Luz", 100);
        Confirm(true);
        var cut = Render<Expenses>();

        await cut.WaitForElement("button[title=Eliminar]").ClickAsync(new MouseEventArgs());

        Assert.Empty(await T.Expenses.GetAllAsync());
    }
}

public class TodosPageTests : PageTest
{
    private async Task TodoItem(string title, Priority priority = Priority.Medium, bool completed = false, int? customer = null)
    {
        var t = new TodoItem { Title = title, Priority = priority, CustomerId = customer };
        await T.Todos.AddAsync(t);
        await Task.Delay(2); // different CreatedAt, so sorting by date is deterministic
        if (completed)
            await T.Todos.SetCompletedAsync(t.Id, true);
    }

    private static List<string> Titles(IRenderedComponent<Todos> cut) =>
        cut.FindAll("tbody tr").Select(f => f.Children[2].TextContent.Trim()).ToList();

    private IRenderedComponent<Todos> Open(int rows)
    {
        var cut = Render<Todos>();
        cut.WaitForAssertion(() => Assert.Equal(rows, cut.FindAll("tbody tr").Count));
        return cut;
    }

    [Fact]
    public async Task Default_NewestFirst_AndCompletedLast()
    {
        await TodoItem("Vieja");
        await TodoItem("Hecha", completed: true);
        await TodoItem("Nueva");

        var cut = Open(3);

        Assert.Equal(["Nueva", "Vieja", "Hecha"], Titles(cut));
    }

    [Fact]
    public async Task SortByPriority_HighFirst()
    {
        await TodoItem("Baja", Priority.Low);
        await TodoItem("Alta", Priority.High);
        await TodoItem("Media", Priority.Medium);
        var cut = Open(3);

        cut.Find(".sort-select").Change("Priority");

        Assert.Equal(["Alta", "Media", "Baja"], Titles(cut));
    }

    [Fact]
    public async Task HideCompleted()
    {
        await TodoItem("Abierta");
        await TodoItem("Hecha", completed: true);
        var cut = Open(2);

        cut.Find("#hide-completed").Change(true);

        Assert.Equal(["Abierta"], Titles(cut));
    }

    [Fact]
    public async Task Search_ByTitleDescriptionOrCustomer()
    {
        var c = (await T.Customers.AddAsync(new Customer { Name = "Marta" })).customer!;
        await TodoItem("Con cliente", customer: c.Id);
        await TodoItem("Sin cliente");
        var cut = Open(2);

        cut.Find(".todo-filter").Input("marta");

        Assert.Equal(["Con cliente"], Titles(cut));
    }

    [Fact]
    public async Task CompleteAndReopen_FromList()
    {
        await TodoItem("X");
        var cut = Open(1);

        await cut.Find("button[title='Dar por completado']").ClickAsync(new MouseEventArgs());
        Assert.True(Assert.Single(await T.Todos.GetAllAsync()).Completed);

        await cut.WaitForElement("button[title=Reabrir]").ClickAsync(new MouseEventArgs());
        Assert.False(Assert.Single(await T.Todos.GetAllAsync()).Completed);
    }

    [Fact]
    public async Task Edit_WithAnotherCustomer_ChangesCustomer()
    {
        var ana = (await T.Customers.AddAsync(new Customer { Name = "Ana" })).customer!;
        await T.Customers.AddAsync(new Customer { Name = "Beto" });
        await TodoItem("X", customer: ana.Id);
        var cut = Open(1);
        cut.Find("button[title=Editar]").Click();

        cut.FindAll(".customer-selector button").First(b => b.TextContent.Trim() == "Quitar").Click();
        cut.Find(".customer-search-wrapper input").Input("beto");
        cut.WaitForElement(".customer-search-wrapper .search-result-row").Click();
        await cut.FindAll("button").First(b => b.TextContent.Trim() == "Guardar").ClickAsync(new MouseEventArgs());

        Assert.Equal("Beto", Assert.Single(await T.Todos.GetAllAsync()).Customer!.Name);
    }
}

// Every screen opens without errors with data loaded, and its permissions.
public class NavigationAndPermissionsTests : PageTest
{
    private async Task Seed()
    {
        var u = await LogIn("admin", UserRole.Admin);
        var c = (await T.Customers.AddAsync(new Customer { Name = "Marta" })).customer!;
        var p = await T.NewProduct("Pañal", code: "A1");
        await T.Sell(p, userId: u.Id, customerId: c.Id);
        await T.Todos.AddAsync(new TodoItem { Title = "Llamar", CustomerId = c.Id });
        await T.Expenses.AddAsync(new Expense { Name = "Luz", Amount = 1 });
        await LoadCatalog(new DistributorProduct { Code = "A1", Name = "Pañal" });
    }

    [Fact]
    public async Task Customers_ShowsList()
    {
        await Seed();
        var cut = Render<Customers>();
        cut.WaitForAssertion(() => Assert.Contains("Marta", cut.Markup));
    }

    [Fact]
    public async Task Users_ShowsList()
    {
        await Seed();
        this.AddAuthorization().SetAuthorized("admin");
        var cut = Render<Users>();
        cut.WaitForAssertion(() => Assert.Contains("admin", cut.Find("table").TextContent));
    }

    [Fact]
    public async Task Audit_ShowsOperations()
    {
        await Seed();
        var cut = Render<Audit>();
        cut.WaitForAssertion(() => Assert.Contains("Se creó el producto", cut.Markup));
    }

    [Fact]
    public void Home_Opens()
    {
        Render<Home>();
    }

    public static TheoryData<Type> OperationalPages =>
    [
        typeof(Home), typeof(Products), typeof(StockCounts), typeof(Distributor), typeof(Sales),
        typeof(Expenses), typeof(Customers), typeof(Todos), typeof(Reports), typeof(Account)
    ];

    [Theory]
    [MemberData(nameof(OperationalPages))]
    public void OperationalPages_RequireLogin_NoSpecialRole(Type page)
    {
        var attr = page.GetCustomAttribute<AuthorizeAttribute>();
        if (page == typeof(Home) && attr == null)
            return; // Home is protected by the router
        Assert.NotNull(attr);
        Assert.Null(attr.Roles);
    }

    [Theory]
    [InlineData(typeof(Users))]
    [InlineData(typeof(Audit))]
    public void UsersAndAudit_AdminOnly(Type page)
    {
        Assert.Equal("Admin", page.GetCustomAttribute<AuthorizeAttribute>()?.Roles);
    }

    [Fact]
    public void Login_IsPublic()
    {
        Assert.NotNull(typeof(Login).GetCustomAttribute<AllowAnonymousAttribute>());
    }

    [Theory]
    [InlineData(typeof(Home), "/")]
    [InlineData(typeof(Products), "/products")]
    [InlineData(typeof(StockCounts), "/stock-counts")]
    [InlineData(typeof(Distributor), "/distributor")]
    [InlineData(typeof(Sales), "/sales")]
    [InlineData(typeof(Expenses), "/expenses")]
    [InlineData(typeof(Customers), "/customers")]
    [InlineData(typeof(Todos), "/todos")]
    [InlineData(typeof(Reports), "/reports")]
    [InlineData(typeof(Insights), "/insights")]
    [InlineData(typeof(InsightsAi), "/insights/ia")]
    [InlineData(typeof(Users), "/users")]
    [InlineData(typeof(Audit), "/audit")]
    [InlineData(typeof(Login), "/login")]
    [InlineData(typeof(Account), "/account")]
    public void Routes(Type page, string route)
    {
        Assert.Contains(page.GetCustomAttributes<RouteAttribute>(), r => r.Template == route);
    }

    private static List<string> Menu(IRenderedComponent<NavMenu> cut) =>
        cut.FindAll(".nav-item").Select(n => n.TextContent.Trim()).ToList();

    [Fact]
    public void Menu_Employee_InAgreedOrder_WithoutUsersOrAudit()
    {
        this.AddAuthorization().SetAuthorized("juana");

        var cut = Render<NavMenu>();

        Assert.Equal(["Productos", "Arqueo", "Distribuidor", "Ventas", "Egresos", "Clientes", "Pendientes", "Reportes", "Insights", "Errores"], Menu(cut));
    }

    [Fact]
    public void Menu_HomeIsNextToTheName()
    {
        this.AddAuthorization().SetAuthorized("juana");

        var cut = Render<NavMenu>();

        var home = cut.Find(".top-row .navbar-brand + a.nav-home");
        Assert.Equal("Inicio", home.GetAttribute("title"));
        Assert.Equal("", home.GetAttribute("href"));
    }

    [Fact]
    public void Menu_Admin_AddsUsersAndAudit()
    {
        var auth = this.AddAuthorization();
        auth.SetAuthorized("admin");
        auth.SetRoles("Admin");

        var cut = Render<NavMenu>();

        Assert.Equal(["Usuarios", "Auditoría"], Menu(cut).TakeLast(2));
    }
}

// Project rules that can be checked by reading the source code.
public class ProjectRulesTests
{
    private static string ProjectRoot([CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", ".."));

    private static IEnumerable<string> Sources() =>
        Directory.EnumerateFiles(ProjectRoot(), "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".cs" or ".razor")
            .Where(f =>
            {
                var relative = Path.GetRelativePath(ProjectRoot(), f);
                return !relative.Split(Path.DirectorySeparatorChar).Any(d => d is "bin" or "obj" or "Migrations" or "tests");
            });

    [Fact]
    public void Wording_TransferAndMercadoPagoAreTheSame_AndItIsCalledMercadoPago()
    {
        var withTransferencia = Sources()
            .Where(f => File.ReadAllText(f).Contains("transferencia", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.NotEmpty(Sources());
        Assert.Empty(withTransferencia);
    }

    [Fact]
    public void Installer_NeverTouchesSettingsOrChangesAppId()
    {
        var iss = File.ReadAllText(Path.Combine(ProjectRoot(), "Carinitos.iss"));

        Assert.Contains("AppId={{8F3B2A10-5C4D-4E9A-9B21-7A6E1C0D4F55}", iss);
        Assert.Contains("Excludes: \"appsettings.json,logs\\*\"", iss);
    }

    [Fact]
    public void TestsAreNotPartOfTheApp()
    {
        var csproj = File.ReadAllText(Path.Combine(ProjectRoot(), "panialera.csproj"));

        Assert.Contains("tests\\**", csproj);
        Assert.Null(typeof(Product).Assembly.GetType("panialera.Tests.TestDb"));
    }
}

public class InsightsPageTests : PageTest
{
    private IRenderedComponent<Insights> Open()
    {
        var cut = Render<Insights>();
        cut.WaitForElement(".insight-card");
        return cut;
    }

    [Fact]
    public async Task Cards_ShowCustomerShare_AndAskToLoadTheCustomer()
    {
        var marta = (await T.Customers.AddAsync(new Customer { Name = "Marta" })).customer!;
        var p = await T.NewProduct("PAÑAL MARCA", description: "XXG x 50", stock: 10, cost: 80, price: 100);
        await T.Sell(p, 1, customerId: marta.Id);
        await T.Sell(p, 1);
        await T.Sell(p, 1);
        await T.Sell(p, 1);

        var cut = Open();

        Assert.Equal("25%", cut.Find(".customer-share").TextContent.Trim());
        Assert.Contains("card-warning", cut.Find(".card-customers").ClassName);
        Assert.Contains("Cargalo en cada venta", cut.Find(".insights-customer-hint").TextContent);
        Assert.Contains("Marta", cut.Find(".customers-table").TextContent);
        Assert.Contains("Bebé grande", cut.Find(".customers-table").TextContent);
    }

    [Fact]
    public async Task EnoughCustomers_NoWarning()
    {
        var marta = (await T.Customers.AddAsync(new Customer { Name = "Marta" })).customer!;
        var p = await T.NewProduct("PAÑAL MARCA", stock: 10);
        await T.Sell(p, 1, customerId: marta.Id);

        var cut = Open();

        Assert.Equal("100%", cut.Find(".customer-share").TextContent.Trim());
        Assert.DoesNotContain("card-warning", cut.Find(".card-customers").ClassName);
        Assert.Empty(cut.FindAll(".insights-customer-hint"));
    }

    [Fact]
    public async Task OutOfStockSeller_IsMarkedInRed()
    {
        var p = await T.NewProduct("PAÑAL MARCA", description: "G x 60", stock: 2);
        await T.Sell(p, 2);

        var cut = Open();

        var row = cut.Find(".coverage-table tr.coverage-out");
        Assert.Contains("PAÑAL MARCA G x 60", row.TextContent);
        Assert.Contains("SIN STOCK", row.TextContent);
    }

    [Fact]
    public async Task DeadStock_AndZeroCost_AreShown()
    {
        await T.NewProduct("HUGGIES QUIETO", description: "RN x 34", stock: 3, cost: 1000);
        var body = await T.NewProduct("body bebe", stock: 5, cost: 0, price: 9000);
        await T.Sell(body, 1);

        var cut = Open();

        Assert.Contains("HUGGIES QUIETO RN x 34", cut.Find(".dead-table").TextContent);
        Assert.Contains("Nunca", cut.Find(".dead-table").TextContent);
        Assert.Contains("precio de compra $0", cut.Find(".data-quality").TextContent);
        Assert.Contains("body bebe", cut.Find(".data-quality").TextContent);
    }

    [Fact]
    public async Task DeadStockDays_CanBeChanged()
    {
        var p = await T.NewProduct("PAÑAL", stock: 3);
        await T.Sell(p, 1, date: DateTime.Now.AddDays(-20));
        var cut = Open();
        Assert.Empty(cut.FindAll(".dead-table"));

        cut.Find("#insights-dead-days").Change(10);
        await cut.Find("button.btn-primary").ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Contains("PAÑAL", cut.Find(".dead-table").TextContent));
    }

    [Fact]
    public void NoSales_ShowsEmptySections()
    {
        var cut = Open();

        Assert.Equal("0%", cut.Find(".customer-share").TextContent.Trim());
        Assert.Contains("Ninguna venta del período tiene cliente cargado", cut.Markup);
    }
}

public class ErrorsPageTests : PageTest
{
    [Fact]
    public void ShowsTheErrorsScreenWithItsButtons()
    {
        var cut = Render<panialera.Components.Pages.Errors>();

        Assert.Contains("Errores", cut.Find("h3").TextContent);
        Assert.Contains("Enviar por WhatsApp", cut.Find(".errors-whatsapp").TextContent);
        Assert.Contains("Abrir carpeta de registros", cut.Markup);
    }
}
