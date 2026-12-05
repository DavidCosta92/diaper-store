using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using panialera.Components.Pages;
using panialera.Components.Shared;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.UI;

public class UsersPageTests : PageTest
{
    private IRenderedComponent<Users> Open(int rows)
    {
        var cut = Render<Users>();
        cut.WaitForAssertion(() => Assert.Equal(rows, cut.FindAll("tbody tr").Count));
        return cut;
    }

    private static Task Button(IRenderedComponent<Users> cut, string text) =>
        cut.FindAll("button").First(b => b.TextContent.Trim() == text).ClickAsync(new MouseEventArgs());

    [Fact]
    public async Task Create_AddsUserAndClearsForm()
    {
        await T.NewUser("admin", UserRole.Admin);
        var cut = Open(1);

        cut.Find("#username").Input(" juana ");
        cut.Find("#password").Input("123");
        cut.Find("#role").Change("Manager");
        await Button(cut, "Crear Usuario");

        cut.WaitForAssertion(() => Assert.Contains("'juana' creado", cut.Find(".alert-success").TextContent));
        var u = (await T.Users.GetAllAsync()).Single(x => x.Name == "juana");
        Assert.Equal(UserRole.Manager, u.Role);
        Assert.Equal("", cut.Find("#username").GetAttribute("value"));
        Assert.Equal(2, cut.FindAll("tbody tr").Count);
    }

    [Fact]
    public async Task Create_WithError_ShowsIt()
    {
        var cut = Render<Users>();

        await Button(cut, "Crear Usuario");

        cut.WaitForAssertion(() => Assert.Contains("obligatorio", cut.Find(".alert-danger").TextContent));
    }

    [Fact]
    public void Create_DoesNotOfferAdminRole()
    {
        var cut = Render<Users>();

        Assert.DoesNotContain(cut.FindAll("#role option"), o => o.TextContent == "Admin");
    }

    [Fact]
    public async Task Edit_NameIsLocked_ChangesRoleAndPassword()
    {
        await T.NewUser("admin", UserRole.Admin);
        await T.NewUser("juana", password: "vieja");
        var cut = Open(2);

        cut.FindAll("button[title=Editar]")[1].Click();
        Assert.True(cut.Find("#username").HasAttribute("disabled"));
        Assert.Contains("Editar Usuario: juana", cut.Find("h4").TextContent);

        cut.Find("#password").Input("nueva");
        cut.Find("#role").Change("Manager");
        await Button(cut, "Guardar");

        Assert.NotNull(await T.Users.ValidateLoginAsync("juana", "nueva"));
        Assert.Equal(UserRole.Manager, (await T.Users.GetAllAsync()).Single(x => x.Name == "juana").Role);
        cut.WaitForAssertion(() => Assert.Contains("Crear Nuevo Usuario", cut.Find("h4").TextContent));
    }

    [Fact]
    public async Task Edit_BlankPassword_DoesNotChangeIt()
    {
        await T.NewUser("juana", password: "vieja");
        var cut = Open(1);

        cut.Find("button[title=Editar]").Click();
        await Button(cut, "Guardar");

        Assert.NotNull(await T.Users.ValidateLoginAsync("juana", "vieja"));
    }

    [Fact]
    public async Task Edit_LastAdmin_ShowsError()
    {
        await T.NewUser("admin", UserRole.Admin);
        var cut = Open(1);

        cut.Find("button[title=Editar]").Click();
        cut.Find("#role").Change("Employee");
        await Button(cut, "Guardar");

        cut.WaitForAssertion(() => Assert.Contains("último administrador", cut.Find(".alert-danger").TextContent));
    }

    [Fact]
    public async Task Cancel_BackToCreateWithoutSaving()
    {
        await T.NewUser("juana");
        var cut = Open(1);
        cut.Find("button[title=Editar]").Click();

        await Button(cut, "Cancelar");

        Assert.Contains("Crear Nuevo Usuario", cut.Find("h4").TextContent);
    }

    [Fact]
    public async Task Delete_Confirmed_Removes()
    {
        await T.NewUser("admin", UserRole.Admin);
        await T.NewUser("juana");
        Confirm(true);
        var cut = Open(2);

        await cut.FindAll("button[title=Eliminar]")[1].ClickAsync(new MouseEventArgs());

        Assert.Single(await T.Users.GetAllAsync());
        cut.WaitForAssertion(() => Assert.Contains("'juana' eliminado", cut.Find(".alert-success").TextContent));
    }

    [Fact]
    public async Task Delete_Self_ShowsError()
    {
        await LogIn("yo", UserRole.Admin);
        await T.NewUser("otro", UserRole.Admin);
        Confirm(true);
        var cut = Open(2);

        await cut.FindAll("button[title=Eliminar]")[1].ClickAsync(new MouseEventArgs()); // ordenados: other, yo

        cut.WaitForAssertion(() => Assert.Contains("tu propio usuario", cut.Find(".alert-danger").TextContent));
    }

    [Fact]
    public async Task Delete_NotConfirmed_Keeps()
    {
        await T.NewUser("juana");
        Confirm(false);
        var cut = Open(1);

        await cut.Find("button[title=Eliminar]").ClickAsync(new MouseEventArgs());

        Assert.Single(await T.Users.GetAllAsync());
    }
}

public class CustomersPageTests : PageTest
{
    private async Task<Customer> Crear(string name, string? phone = null, string? address = null) =>
        (await T.Customers.AddAsync(new Customer { Name = name, Phone = phone, Address = address })).customer!;

    private IRenderedComponent<Customers> Open(int rows)
    {
        var cut = Render<Customers>();
        cut.WaitForAssertion(() => Assert.Equal(rows, cut.FindAll(".table-responsive tbody tr").Count));
        return cut;
    }

    [Fact]
    public async Task WhatsAppButton_OpensTheChatOfACompletableNumber()
    {
        await Crear("Marta", phone: "15 412-3456");
        await Crear("Sin número");
        var cut = Open(2);

        var button = cut.Find(".whatsapp-chat");
        button.Click();

        Assert.Equal("whatsapp://send?phone=5492644123456", Assert.Single(WhatsAppLinks));
    }

    [Fact]
    public void NoCustomers_SaysSo()
    {
        var cut = Render<Customers>();
        cut.WaitForAssertion(() => Assert.Contains("No hay clientes cargados", cut.Markup));
    }

    [Fact]
    public async Task Create_AddsToList()
    {
        var cut = Render<Customers>();
        cut.WaitForAssertion(() => Assert.Contains("No hay clientes", cut.Markup));

        var fields = cut.FindAll(".customer-form input");
        fields[0].Input("Marta");
        cut.FindAll(".customer-form input")[1].Input("555");
        await cut.Find(".customer-form .btn-success").ClickAsync(new MouseEventArgs());

        var c = Assert.Single(await T.Customers.GetAllAsync());
        Assert.Equal(("Marta", "555"), (c.Name, c.Phone));
        cut.WaitForAssertion(() => Assert.Contains("Marta", cut.Find(".table-responsive").TextContent));
        Assert.False(Guard.IsDirty);
    }

    [Fact]
    public void Create_WithoutName_ShowsError()
    {
        var cut = Render<Customers>();

        cut.FindAll(".customer-form input")[1].Input("555");
        cut.Find(".customer-form .btn-success").Click();

        cut.WaitForAssertion(() => Assert.Contains("nombre es obligatorio", cut.Find(".alert-danger").TextContent));
    }

    [Fact]
    public void AddButton_DisabledUntilThereAreChanges()
    {
        var cut = Render<Customers>();

        Assert.True(cut.Find(".customer-form .btn-success").HasAttribute("disabled"));
        cut.FindAll(".customer-form input")[0].Input("x");
        Assert.False(cut.Find(".customer-form .btn-success").HasAttribute("disabled"));
        Assert.True(Guard.IsDirty);
    }

    [Fact]
    public async Task Edit_DoubleClick_LoadsDataAndSaves()
    {
        var c = await Crear("Vieja", "111");
        var cut = Open(1);

        cut.Find(".table-responsive tbody tr").DoubleClick();
        Assert.Contains("Editar Cliente: Vieja", cut.Find(".customers-form-section h4").TextContent);

        cut.FindAll(".customer-form input")[0].Input("Nueva");
        await cut.Find(".customer-form .btn-success").ClickAsync(new MouseEventArgs());

        Assert.Equal(("Nueva", "111"), ((await T.Customers.GetByIdAsync(c.Id))!.Name, (await T.Customers.GetByIdAsync(c.Id))!.Phone));
        cut.WaitForAssertion(() => Assert.Contains("Nuevo Cliente", cut.Find(".customers-form-section h4").TextContent));
    }

    [Fact]
    public async Task Cancel_DoesNotSave()
    {
        var c = await Crear("Original");
        var cut = Open(1);
        cut.Find("button[title=Editar]").Click();
        cut.FindAll(".customer-form input")[0].Input("Cambiado");

        cut.Find(".customer-form .btn-secondary").Click();

        Assert.Equal("Original", (await T.Customers.GetByIdAsync(c.Id))!.Name);
    }

    [Theory]
    [InlineData("MARTA", "Marta")]
    [InlineData("555", "Beto")]
    [InlineData("belgrano", "Carla")]
    public async Task Filter_ByNamePhoneOrAddress(string text, string expected)
    {
        await Crear("Marta");
        await Crear("Beto", phone: "555");
        await Crear("Carla", address: "Belgrano 1");
        var cut = Open(3);

        cut.Find(".customer-filter").Input(text);

        Assert.Contains(expected, Assert.Single(cut.FindAll(".table-responsive tbody tr")).TextContent);
    }

    [Fact]
    public async Task Delete_WithSales_WarnsAndKeeps()
    {
        var c = await Crear("Marta");
        var p = await T.NewProduct();
        await T.Sell(p, customerId: c.Id);
        Confirm(true);
        var cut = Open(1);

        await cut.Find("button[title=Eliminar]").ClickAsync(new MouseEventArgs());

        Assert.NotNull(await T.Customers.GetByIdAsync(c.Id));
        Assert.Contains("ventas asociadas", (string)JSInterop.VerifyInvoke("alert").Arguments[0]!);
    }

    [Fact]
    public async Task Delete_WithoutSales_Removes()
    {
        await Crear("Marta");
        Confirm(true);
        var cut = Open(1);

        await cut.Find("button[title=Eliminar]").ClickAsync(new MouseEventArgs());

        Assert.Empty(await T.Customers.GetAllAsync());
    }

    [Fact]
    public async Task CustomerSales_ShowsDetailsPaymentSellerAndVoided()
    {
        var u = await T.NewUser("juana");
        var c = await Crear("Marta");
        var p = await T.NewProduct("Pañal", price: 100);
        var v = await T.Sell(p, 2, PaymentType.MercadoPago, userId: u.Id, customerId: c.Id);
        await T.Sales.VoidSaleAsync(v.Id);
        var cut = Open(1);

        await cut.Find("button[title='Ver ventas del cliente']").ClickAsync(new MouseEventArgs());

        var modal = cut.WaitForElement(".modal-content");
        Assert.Contains("Ventas de Marta", modal.TextContent);
        Assert.Contains("$200.00", modal.TextContent);
        Assert.Contains("Mercado Pago", modal.TextContent);
        Assert.Contains("Vendedor: juana", modal.TextContent);
        Assert.Contains("ANULADA", modal.TextContent);
        Assert.Contains("Pañal", modal.TextContent);
    }

    [Fact]
    public async Task CustomerSales_NoSales_SaysSo()
    {
        await Crear("Marta");
        var cut = Open(1);

        await cut.Find("button[title='Ver ventas del cliente']").ClickAsync(new MouseEventArgs());

        Assert.Contains("todavía no tiene ventas", cut.WaitForElement(".modal-content").TextContent);
    }

    [Fact]
    public async Task CustomerSales_TotalSubtractsDiscount()
    {
        var c = await Crear("Marta");
        var p = await T.NewProduct(price: 100);
        await T.Sell(p, 2, customerId: c.Id, discount: 30);
        var cut = Open(1);

        await cut.Find("button[title='Ver ventas del cliente']").ClickAsync(new MouseEventArgs());

        Assert.Contains("$170.00", cut.WaitForElement(".customer-sale-total").TextContent);
    }

    [Fact]
    public void CustomerSelector_NewCustomer_CreatesAndSelectsIt()
    {
        Customer? selected = null;
        var cut = Render<CustomerSelector>(ps => ps.Add(x => x.SelectedChanged, EventCallback.Factory.Create<Customer?>(this, c => selected = c)));

        cut.Find(".customer-new-btn").Click();
        cut.FindAll(".customer-form input")[0].Input("Nuevita");
        cut.Find(".customer-form .btn-success").Click();

        cut.WaitForAssertion(() => Assert.Equal("Nuevita", selected?.Name));
        Assert.Empty(cut.FindAll(".modal-content"));
    }

    [Fact]
    public async Task CustomerSelector_ClickOutsideOrEscape_ClosesList()
    {
        await Crear("Marta");
        var cut = Render<CustomerSelector>();
        var search = () => cut.Find(".customer-search-wrapper input");
        search().Input("mar");
        cut.WaitForElement(".customer-search-wrapper .search-result-row");

        search().Blur();
        Assert.Empty(cut.FindAll(".search-results-floating"));

        search().Focus();
        Assert.Single(cut.FindAll(".search-result-row"));

        search().KeyDown(new KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(cut.FindAll(".search-results-floating"));
    }

    [Fact]
    public async Task CustomerSelector_ClickOnCustomer_SelectsIt_EvenIfSearchLosesFocus()
    {
        await Crear("Marta");
        Customer? selected = null;
        var cut = Render<CustomerSelector>(p => p.Add(x => x.SelectedChanged, (Customer? c) => selected = c));
        cut.Find(".customer-search-wrapper input").Input("mar");
        cut.WaitForElement(".customer-search-wrapper .search-result-row");

        await cut.Find(".search-results-floating").TriggerEventAsync("onmouseenter", new MouseEventArgs());
        cut.Find(".customer-search-wrapper input").Blur();
        cut.Find(".search-result-row").Click();

        cut.WaitForAssertion(() => Assert.Equal("Marta", selected?.Name));
    }

    [Fact]
    public async Task CustomerSelector_SearchesByPhone_AndRemoveDeselects()
    {
        await Crear("Marta", phone: "555");
        var selection = new Customer { Id = 1, Name = "Marta" };
        Customer? selected = selection;
        var cut = Render<CustomerSelector>(ps => ps
            .Add(x => x.Selected, selection)
            .Add(x => x.SelectedChanged, EventCallback.Factory.Create<Customer?>(this, c => selected = c)));

        cut.FindAll("button").First(b => b.TextContent.Trim() == "Quitar").Click();
        Assert.Null(selected);

        cut.Render(ps => ps.Add(x => x.Selected, (Customer?)null));
        cut.Find(".customer-search-wrapper input").Input("555");
        cut.WaitForAssertion(() => Assert.Contains("Marta", cut.Find(".search-result-row").TextContent));
    }
}

public class AuditPageTests : PageTest
{
    private async Task<IRenderedComponent<Audit>> Open(int rows)
    {
        var cut = Render<Audit>();
        cut.WaitForAssertion(() => Assert.Equal(rows, cut.FindAll(".audit-table > tbody > tr").Count));
        await Task.CompletedTask;
        return cut;
    }

    private static Task Button(IRenderedComponent<Audit> cut, string text) =>
        cut.FindAll("button").First(b => b.TextContent.Trim() == text).ClickAsync(new MouseEventArgs());

    private async Task Datos()
    {
        await T.Audit.LogAsync(AuditCategory.Sales, "Registrar", "Venta de pañales", "detalle oculto");
        await T.Audit.LogAsync(AuditCategory.Errors, "Excepcion", "Se rompió algo");
        await T.Audit.LogAsync(AuditCategory.Session, "Inicio de sesión", "juana entró", userNameOverride: "juana");
    }

    [Fact]
    public void NoOperations_SaysSo()
    {
        var cut = Render<Audit>();
        cut.WaitForAssertion(() => Assert.Contains("No hay operaciones", cut.Markup));
    }

    [Fact]
    public async Task List_NewestFirstWithCategoryAndUser()
    {
        await Datos();

        var cut = await Open(3);

        var rows = cut.FindAll(".audit-table > tbody > tr");
        Assert.Contains("juana entró", rows[0].TextContent);
        Assert.Contains("Sesión", rows[0].TextContent);
        Assert.Contains("juana", rows[0].Children[4].TextContent);
        Assert.Contains("3 registros", cut.Markup);
    }

    [Fact]
    public async Task ErrorsAreHighlighted()
    {
        await Datos();

        var cut = await Open(3);

        Assert.Single(cut.FindAll("tr.row-error"));
    }

    [Fact]
    public async Task Details_ToggleWithOneClick_OnlyWhenPresent()
    {
        await Datos();
        var cut = await Open(3);

        cut.FindAll(".audit-table > tbody > tr").First(f => f.TextContent.Contains("juana entró")).Click();
        Assert.Empty(cut.FindAll(".audit-detail"));

        cut.FindAll(".audit-table > tbody > tr").First(f => f.TextContent.Contains("Venta de pañales")).Click();
        Assert.Contains("detalle oculto", cut.Find(".audit-detail").TextContent);

        cut.FindAll(".audit-table > tbody > tr").First(f => f.TextContent.Contains("Venta de pañales")).Click();
        Assert.Empty(cut.FindAll(".audit-detail"));
    }

    [Fact]
    public async Task Categories_UntickFiltersRightAway_AllAndNone()
    {
        await Datos();
        var cut = await Open(3);
        var check = cut.FindAll(".cat-check").First(c => c.TextContent.Contains("Ventas")).QuerySelector("input")!;

        await check.ChangeAsync(new ChangeEventArgs { Value = false });
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".audit-table > tbody > tr").Count));

        await Button(cut, "Ninguna");
        cut.WaitForAssertion(() => Assert.Contains("No hay operaciones", cut.Markup));

        await Button(cut, "Todas");
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".audit-table > tbody > tr").Count));
    }

    [Fact]
    public async Task ThereIsAFilterPerCategory()
    {
        var cut = Render<Audit>();
        await Task.CompletedTask;

        Assert.Equal(Enum.GetValues<AuditCategory>().Length, cut.FindAll(".cat-check").Count);
    }

    [Fact]
    public async Task Search_WithEnterOrFilter_AndClear()
    {
        await Datos();
        var cut = await Open(3);

        cut.Find("input[type=text]").Input("pañales");
        await cut.Find("input[type=text]").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".audit-table > tbody > tr")));

        await Button(cut, "Limpiar");
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".audit-table > tbody > tr").Count));

        cut.Find("input[type=text]").Input("juana");
        await Button(cut, "Filtrar");
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".audit-table > tbody > tr")));
    }

    [Fact]
    public async Task Dates_FilterWhenApplied()
    {
        await Datos();
        var cut = await Open(3);

        cut.FindAll("input[type=date]")[1].Change("2000-01-01");
        await Button(cut, "Filtrar");

        cut.WaitForAssertion(() => Assert.Contains("No hay operaciones", cut.Markup));
    }
}

public class SharedComponentsTests : PageTest
{
    [Fact]
    public async Task UnsavedChangesDialog_SaveAndDontSave()
    {
        var cut = Render<UnsavedChangesDialog>();
        Assert.Empty(cut.FindAll(".modal-content"));

        var choice = cut.InvokeAsync(() => Guard.DialogHandler!());
        cut.WaitForAssertion(() => Assert.Contains("cambios sin guardar", cut.Find(".modal-content").TextContent));
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Guardar").Click();
        Assert.Equal(GuardChoice.Save, await choice);
        Assert.Empty(cut.FindAll(".modal-content"));

        choice = cut.InvokeAsync(() => Guard.DialogHandler!());
        cut.WaitForElement(".modal-content");
        cut.FindAll("button").First(b => b.TextContent.Trim() == "No guardar").Click();
        Assert.Equal(GuardChoice.Discard, await choice);
    }

    [Fact]
    public async Task UnsavedChangesDialog_ClosingWithXDiscards()
    {
        var cut = Render<UnsavedChangesDialog>();

        var choice = cut.InvokeAsync(() => Guard.DialogHandler!());
        cut.WaitForElement(".btn-close").Click();

        Assert.Equal(GuardChoice.Discard, await choice);
    }

    [Fact]
    public async Task UnsavedChangesDialog_UnregistersWhenDisposed()
    {
        Render<UnsavedChangesDialog>();
        Assert.NotNull(Guard.DialogHandler);

        await DisposeComponentsAsync();

        Assert.Null(Guard.DialogHandler);
    }

    [Fact]
    public void Modal_ClosedShowsNothing()
    {
        var cut = Render<Modal>(ps => ps.Add(x => x.IsOpen, false));
        Assert.Empty(cut.FindAll(".modal-content"));
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void Modal_ClickOutside_ClosesOnlyIfEnabled(bool enabled, int closes)
    {
        var times = 0;
        var cut = Render<Modal>(ps => ps
            .Add(x => x.IsOpen, true)
            .Add(x => x.CloseOnBackdropClick, enabled)
            .Add(x => x.OnClose, EventCallback.Factory.Create(this, () => times++)));

        cut.Find(".modal-overlay").Click();

        Assert.Equal(closes, times);
    }

    [Fact]
    public void Modal_EscapeAndButtons_Close()
    {
        var times = 0;
        var primary = 0;
        var cut = Render<Modal>(ps => ps
            .Add(x => x.IsOpen, true)
            .Add(x => x.Title, "Título")
            .Add(x => x.ShowPrimaryButton, true)
            .Add(x => x.PrimaryButtonText, "Dale")
            .Add(x => x.OnPrimaryAction, EventCallback.Factory.Create(this, () => primary++))
            .Add(x => x.OnClose, EventCallback.Factory.Create(this, () => times++)));

        Assert.Contains("Título", cut.Find(".modal-title").TextContent);
        cut.Find(".modal-overlay").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cut.Find(".btn-close").Click();
        cut.Find(".modal-footer .btn-secondary").Click();
        cut.Find(".modal-footer .btn-primary").Click();

        Assert.Equal(3, times);
        Assert.Equal(1, primary);
    }

    [Fact]
    public void ProductImage_NoPhoto_ShowsNothing()
    {
        var cut = Render<ProductImage>(ps => ps.Add(x => x.Src, (string?)null));
        Assert.Empty(cut.FindAll("img"));
    }

    [Fact]
    public void ProductImage_MagnifierOpensSharedViewer()
    {
        var viewer = Services.GetRequiredService<ImageViewer>();
        var host = Render<ImageViewerHost>();
        var cut = Render<ProductImage>(ps => ps.Add(x => x.Src, "https://x/a.jpg").Add(x => x.Title, "Pañal"));

        cut.Find(".pimg-zoom").Click();

        Assert.Equal("https://x/a.jpg", viewer.Src);
        host.WaitForAssertion(() =>
        {
            Assert.Equal("https://x/a.jpg", host.Find(".viewer-img").GetAttribute("src"));
            Assert.Contains("Pañal", host.Find(".modal-title").TextContent);
        });

        host.Find(".btn-close").Click();
        host.WaitForAssertion(() => Assert.Empty(host.FindAll(".viewer-img")));
    }

    [Fact]
    public void Toasts_ShowErrorsAndCanBeClosed()
    {
        var cut = Render<ToastHost>();

        ErrorHub.Report(new InvalidOperationException("se rompió"), "Al guardar");

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("se rompió", cut.Find(".app-toast-msg").TextContent);
            Assert.Contains("Al guardar", cut.Find(".app-toast-meta").TextContent);
        });

        cut.Find(".app-toast-close").Click();

        Assert.Empty(cut.FindAll(".app-toast"));
    }

    [Fact]
    public async Task Toasts_StopListeningWhenDisposed()
    {
        Render<ToastHost>();
        await DisposeComponentsAsync();

        ErrorHub.Report(new InvalidOperationException("después de cerrar"), "x"); // does not throw
    }
}
