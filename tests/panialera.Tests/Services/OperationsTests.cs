using Microsoft.EntityFrameworkCore;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.Services;

public class CustomerServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    private async Task<Customer> Crear(string name = "Marta") =>
        (await _t.Customers.AddAsync(new Customer { Name = name })).customer!;

    [Fact]
    public async Task Create_TrimsNameAndLogs()
    {
        var (ok, _, c) = await _t.Customers.AddAsync(new Customer { Name = "  Marta ", Phone = "123" });

        Assert.True(ok);
        Assert.Equal("Marta", c!.Name);
        var log = Assert.Single(await _t.AuditLog(AuditCategory.Customers));
        Assert.Contains("Teléfono: 123", log.Details);
        Assert.Contains("Dirección: (vacío)", log.Details);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Create_NameRequired(string name)
    {
        var (ok, error, c) = await _t.Customers.AddAsync(new Customer { Name = name });

        Assert.False(ok);
        Assert.Contains("obligatorio", error);
        Assert.Null(c);
    }

    [Fact]
    public async Task List_SortedByName()
    {
        await Crear("Zoe");
        await Crear("Ana");

        Assert.Equal(["Ana", "Zoe"], (await _t.Customers.GetAllAsync()).Select(c => c.Name));
    }

    [Fact]
    public async Task Edit_LogsOnlyWhatChanged()
    {
        var c = await Crear();

        c.Phone = "555";
        c.Optional3 = "dato";
        var (ok, _) = await _t.Customers.UpdateAsync(c);

        Assert.True(ok);
        var log = (await _t.AuditLog(AuditCategory.Customers)).Last();
        Assert.Equal("Teléfono: (vacío) → 555\nOpcional 3: (vacío) → dato", log.Details);
    }

    [Fact]
    public async Task Edit_NoChanges_LogsNothing()
    {
        var c = await Crear();

        await _t.Customers.UpdateAsync(c);

        Assert.Single(await _t.AuditLog(AuditCategory.Customers));
    }

    [Fact]
    public async Task Edit_NameRequired()
    {
        var c = await Crear();
        c.Name = "  ";

        Assert.False((await _t.Customers.UpdateAsync(c)).ok);
        Assert.Equal("Marta", (await _t.Customers.GetByIdAsync(c.Id))!.Name);
    }

    [Fact]
    public async Task Delete_WithSales_NotAllowed()
    {
        var c = await Crear();
        var p = await _t.NewProduct();
        await _t.Sell(p, customerId: c.Id);

        var (ok, error) = await _t.Customers.DeleteAsync(c.Id);

        Assert.False(ok);
        Assert.Contains("ventas asociadas", error);
        Assert.NotNull(await _t.Customers.GetByIdAsync(c.Id));
    }

    [Fact]
    public async Task Delete_WithoutSales_TodosLoseTheCustomer()
    {
        var c = await Crear();
        await _t.Todos.AddAsync(new TodoItem { Title = "Llamar", CustomerId = c.Id });

        var (ok, _) = await _t.Customers.DeleteAsync(c.Id);

        Assert.True(ok);
        Assert.Null(Assert.Single(await _t.Todos.GetAllAsync()).CustomerId);
    }

    [Fact]
    public async Task Delete_Missing_Fails()
    {
        Assert.False((await _t.Customers.DeleteAsync(999)).ok);
    }

    [Fact]
    public async Task CustomerSales_OnlyTheirsNewestFirst()
    {
        var c = await Crear();
        var other = await Crear("Otro");
        var p = await _t.NewProduct();
        var old = await _t.Sell(p, date: new DateTime(2026, 1, 1), customerId: c.Id);
        var newOne = await _t.Sell(p, date: new DateTime(2026, 2, 1), customerId: c.Id);
        await _t.Sell(p, customerId: other.Id);

        var sales = await _t.Customers.GetSalesAsync(c.Id);

        Assert.Equal([newOne.Id, old.Id], sales.Select(v => v.Id));
        Assert.Single(sales[0].Items);
    }
}

public class ExpenseServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    private static Expense Light(decimal value = 100, DateTime? date = null) => new()
    {
        Name = "Luz",
        Amount = value,
        Date = date ?? new DateTime(2026, 3, 10),
        PaymentType = PaymentType.MercadoPago,
        Description = "Marzo"
    };

    [Fact]
    public async Task Create_TrimsNameAndLogsWithMercadoPagoWording()
    {
        var e = Light();
        e.Name = "  Luz ";

        Assert.True((await _t.Expenses.AddAsync(e)).ok);

        Assert.Equal("Luz", Assert.Single(await _t.Expenses.GetAllAsync()).Name);
        var log = Assert.Single(await _t.AuditLog(AuditCategory.Expenses));
        Assert.Contains("por $100.00", log.Description);
        Assert.Contains("Pago: Mercado Pago", log.Details);
        Assert.Contains("Descripción: Marzo", log.Details);
    }

    [Theory]
    [InlineData("", 100, "nombre")]
    [InlineData("  ", 100, "nombre")]
    [InlineData("Luz", 0, "mayor a 0")]
    [InlineData("Luz", -5, "mayor a 0")]
    public async Task Validation_OnCreateAndEdit(string name, int value, string error)
    {
        var e = Light(value);
        e.Name = name;

        Assert.Contains(error, (await _t.Expenses.AddAsync(e)).error);
        Assert.Contains(error, (await _t.Expenses.UpdateAsync(e)).error);
        Assert.Empty(await _t.Expenses.GetAllAsync());
    }

    [Fact]
    public async Task Edit_LogsChanges()
    {
        var e = Light();
        await _t.Expenses.AddAsync(e);

        e.Amount = 250;
        e.PaymentType = PaymentType.Cash;
        e.Date = new DateTime(2026, 3, 11);
        await _t.Expenses.UpdateAsync(e);

        var log = (await _t.AuditLog(AuditCategory.Expenses)).Last();
        Assert.Contains("Valor: $100.00 → $250.00", log.Details);
        Assert.Contains("Fecha: 10/03/2026 → 11/03/2026", log.Details);
        Assert.Contains("Pago: Mercado Pago → Efectivo", log.Details);
    }

    [Fact]
    public async Task Delete_RemovesAndLogs()
    {
        var e = Light();
        await _t.Expenses.AddAsync(e);

        await _t.Expenses.DeleteAsync(e.Id);
        await _t.Expenses.DeleteAsync(999);

        Assert.Empty(await _t.Expenses.GetAllAsync());
        Assert.Equal("Eliminar", (await _t.AuditLog(AuditCategory.Expenses)).Last().Action);
    }

    [Fact]
    public async Task ByRange_IncludesWholeDayAndSortsNewestFirst()
    {
        await _t.Expenses.AddAsync(Light(1, new DateTime(2026, 3, 9, 23, 59, 0)));
        await _t.Expenses.AddAsync(Light(2, new DateTime(2026, 3, 10, 0, 0, 0)));
        await _t.Expenses.AddAsync(Light(3, new DateTime(2026, 3, 11, 23, 59, 0)));
        await _t.Expenses.AddAsync(Light(4, new DateTime(2026, 3, 12, 0, 0, 0)));

        var r = await _t.Expenses.GetByRangeAsync(new DateTime(2026, 3, 10), new DateTime(2026, 3, 11));

        Assert.Equal([3m, 2m], r.Select(e => e.Amount));
        Assert.Equal(4, (await _t.Expenses.GetByRangeAsync(null, null)).Count);
    }
}

public class TodoServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    private async Task<TodoItem> Crear(string title = "Llamar", int? customerId = null)
    {
        var todo = new TodoItem { Title = title, CustomerId = customerId };
        Assert.True((await _t.Todos.AddAsync(todo)).ok);
        return todo;
    }

    [Fact]
    public async Task Create_TrimsTitleAndLogs()
    {
        var c = (await _t.Customers.AddAsync(new Customer { Name = "Marta" })).customer!;
        var todo = await Crear("  Llamar ", c.Id);

        Assert.Equal("Llamar", todo.Title);
        Assert.Equal(Priority.Medium, todo.Priority);
        var log = Assert.Single(await _t.AuditLog(AuditCategory.Todos));
        Assert.Contains("Prioridad: Media", log.Details);
        Assert.Contains("Cliente: Marta", log.Details);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TitleRequired_OnCreateAndEdit(string title)
    {
        var todo = new TodoItem { Title = title };

        Assert.Contains("obligatorio", (await _t.Todos.AddAsync(todo)).error);
        Assert.Contains("obligatorio", (await _t.Todos.UpdateAsync(todo)).error);
    }

    [Fact]
    public async Task Edit_LogsChangesWithCustomerName()
    {
        var a = (await _t.Customers.AddAsync(new Customer { Name = "Ana" })).customer!;
        var todo = await Crear(customerId: a.Id);
        var b = (await _t.Customers.AddAsync(new Customer { Name = "Beto" })).customer!;

        // Like the form does: a copy is edited without the customer loaded.
        await _t.Todos.UpdateAsync(new TodoItem
        {
            Id = todo.Id,
            CreatedAt = todo.CreatedAt,
            Title = "Visitar",
            Priority = Priority.High,
            CustomerId = b.Id
        });

        var log = (await _t.AuditLog(AuditCategory.Todos)).Last();
        Assert.Contains("Título: Llamar → Visitar", log.Details);
        Assert.Contains("Prioridad: Media → Alta", log.Details);
        Assert.Contains("Cliente: Ana → Beto", log.Details);
    }

    [Fact]
    public async Task Complete_StoresDate_AndReopen_ClearsIt()
    {
        var todo = await Crear();

        await _t.Todos.SetCompletedAsync(todo.Id, true);
        var completed = Assert.Single(await _t.Todos.GetAllAsync());
        Assert.True(completed.Completed);
        Assert.NotNull(completed.CompletedAt);
        Assert.Equal("Completar", (await _t.AuditLog(AuditCategory.Todos)).Last().Action);

        await _t.Todos.SetCompletedAsync(todo.Id, false);
        var open = Assert.Single(await _t.Todos.GetAllAsync());
        Assert.False(open.Completed);
        Assert.Null(open.CompletedAt);
        Assert.Equal("Reabrir", (await _t.AuditLog(AuditCategory.Todos)).Last().Action);
    }

    [Fact]
    public async Task Edit_DoesNotReopenWhatWasCompletedMeanwhile()
    {
        var todo = await Crear();
        var copyBeingEdited = new TodoItem { Id = todo.Id, CreatedAt = todo.CreatedAt, Title = "Llamar a Ana" };

        // The sticky note completes it while the Pendientes page has it open for editing.
        await _t.Todos.SetCompletedAsync(todo.Id, true);
        await _t.Todos.UpdateAsync(copyBeingEdited);

        var stored = Assert.Single(await _t.Todos.GetAllAsync());
        Assert.Equal("Llamar a Ana", stored.Title);
        Assert.True(stored.Completed);
        Assert.NotNull(stored.CompletedAt);
    }

    [Fact]
    public async Task Open_OnlyPending_HighestPriorityFirst()
    {
        var low = await Crear("Baja");
        low.Priority = Priority.Low;
        await _t.Todos.UpdateAsync(low);
        var high = await Crear("Alta");
        high.Priority = Priority.High;
        await _t.Todos.UpdateAsync(high);
        var done = await Crear("Hecha");
        await _t.Todos.SetCompletedAsync(done.Id, true);

        Assert.Equal(["Alta", "Baja"], (await _t.Todos.GetOpenAsync()).Select(t => t.Title));
    }

    [Fact]
    public async Task EveryChange_IsAnnounced()
    {
        var count = 0;
        _t.Todos.Changed += () => count++;

        var todo = await Crear();
        await _t.Todos.UpdateAsync(todo);
        await _t.Todos.SetCompletedAsync(todo.Id, true);
        await _t.Todos.DeleteAsync(todo.Id);

        Assert.Equal(4, count);
    }

    [Fact]
    public async Task Complete_Missing_DoesNothing()
    {
        await _t.Todos.SetCompletedAsync(999, true);
        Assert.Empty(await _t.AuditLog());
    }

    [Fact]
    public async Task Delete_RemovesAndLogs()
    {
        var todo = await Crear();

        await _t.Todos.DeleteAsync(todo.Id);
        await _t.Todos.DeleteAsync(999);

        Assert.Empty(await _t.Todos.GetAllAsync());
        Assert.Equal("Eliminar", (await _t.AuditLog(AuditCategory.Todos)).Last().Action);
    }

    [Fact]
    public async Task Cleanup_OnlyDeletesCompletedOver60DaysAgo()
    {
        await using (var db = _t.Context())
        {
            db.TodoItems.AddRange(
                new TodoItem { Title = "Vieja", Completed = true, CompletedAt = DateTime.Now.AddDays(-61) },
                new TodoItem { Title = "Reciente", Completed = true, CompletedAt = DateTime.Now.AddDays(-59) },
                new TodoItem { Title = "Abierta y antigua", CreatedAt = DateTime.Now.AddDays(-500) },
                new TodoItem { Title = "Completada sin fecha", Completed = true });
            await db.SaveChangesAsync();
        }

        var deleted = await _t.Todos.CleanupCompletedAsync();

        Assert.Equal(1, deleted);
        Assert.DoesNotContain(await _t.Todos.GetAllAsync(), t => t.Title == "Vieja");
        Assert.Equal(3, (await _t.Todos.GetAllAsync()).Count);
    }

    [Fact]
    public void Priority_EnumOrderIsHighMediumLow()
    {
        Assert.True(Priority.High < Priority.Medium && Priority.Medium < Priority.Low);
    }
}

public class AuditServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    private static readonly IReadOnlyCollection<AuditCategory> Todas = Enum.GetValues<AuditCategory>();

    private async Task<AuditLog> Agregar(string description, AuditCategory cat = AuditCategory.System,
        DateTime? date = null, string? details = null, string? user = null)
    {
        await using var db = _t.Context();
        var log = new AuditLog
        {
            Description = description,
            Category = cat,
            Date = date ?? DateTime.Now,
            Details = details,
            UserName = user,
            Action = "Acción"
        };
        db.AuditLogs.Add(log);
        await db.SaveChangesAsync();
        return log;
    }

    [Fact]
    public async Task Log_StoresEverythingWithCurrentUser()
    {
        _t.Auth.SignIn(new User { Id = 5, Name = "juana" });

        await _t.Audit.LogAsync(AuditCategory.Stock, "Ajuste", "desc", "det", AuditEntity.Product, 9);

        var log = Assert.Single(await _t.AuditLog());
        Assert.Equal((AuditCategory.Stock, "Ajuste", "desc", "det"), (log.Category, log.Action, log.Description, log.Details));
        Assert.Equal((AuditEntity.Product, 9), (log.EntityType, log.EntityId!.Value));
        Assert.Equal((5, "juana"), (log.UserId!.Value, log.UserName));
    }

    [Fact]
    public async Task Log_GivenUserWinsOverCurrent()
    {
        _t.Auth.SignIn(new User { Id = 5, Name = "juana" });

        await _t.Audit.LogAsync(AuditCategory.Session, "a", "d", userIdOverride: 1, userNameOverride: "Sistema");

        var log = Assert.Single(await _t.AuditLog());
        Assert.Equal((1, "Sistema"), (log.UserId!.Value, log.UserName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Log_BlankDetails_BecomesNull(string? details)
    {
        await _t.Audit.LogAsync(AuditCategory.System, "a", "d", details);
        Assert.Null(Assert.Single(await _t.AuditLog()).Details);
    }

    [Fact]
    public async Task Log_NeverThrowsEvenIfDatabaseFails()
    {
        await using (var db = _t.Context())
            await db.Database.ExecuteSqlRawAsync("DROP TABLE AuditLogs");

        await _t.Audit.LogAsync(AuditCategory.System, "a", "d"); // does not throw
    }

    [Fact]
    public async Task CategoryIsStoredAsText_AddingCategoriesDoesNotBreakOldData()
    {
        await _t.Audit.LogAsync(AuditCategory.StockCounts, "a", "d");

        await using var db = _t.Context();
        var raw = await db.Database.SqlQueryRaw<string>("SELECT Category AS Value FROM AuditLogs").SingleAsync();
        Assert.Equal("StockCounts", raw);
    }

    [Fact]
    public async Task Search_ByCategories()
    {
        await Agregar("venta", AuditCategory.Sales);
        await Agregar("stock", AuditCategory.Stock);
        await Agregar("error", AuditCategory.Errors);

        var r = await _t.Audit.SearchAsync(null, null, [AuditCategory.Sales, AuditCategory.Errors], null, 100);

        Assert.Equal(["error", "venta"], r.Select(a => a.Description));
        Assert.Empty(await _t.Audit.SearchAsync(null, null, [], null, 100));
    }

    [Fact]
    public async Task Search_ByDates_IncludesWholeDay()
    {
        await Agregar("antes", date: new DateTime(2026, 3, 9, 23, 59, 0));
        await Agregar("dentro1", date: new DateTime(2026, 3, 10, 0, 0, 0));
        await Agregar("dentro2", date: new DateTime(2026, 3, 11, 23, 59, 0));
        await Agregar("despues", date: new DateTime(2026, 3, 12, 0, 0, 0));

        var r = await _t.Audit.SearchAsync(new DateTime(2026, 3, 10), new DateTime(2026, 3, 11), Todas, null, 100);

        Assert.Equal(["dentro2", "dentro1"], r.Select(a => a.Description));
    }

    [Theory]
    [InlineData("pañal")]
    [InlineData("detalle secreto")]
    [InlineData("juana")]
    [InlineData("Acción")]
    public async Task Search_ByText_InDescriptionDetailsUserAndAction(string text)
    {
        await Agregar("Se vendió pañal", details: "detalle secreto", user: "juana");

        Assert.Single(await _t.Audit.SearchAsync(null, null, Todas, $"  {text} ", 100));
    }

    [Fact]
    public async Task Search_MissingText_ReturnsNothing()
    {
        await Agregar("algo");
        Assert.Empty(await _t.Audit.SearchAsync(null, null, Todas, "otra cosa", 100));
    }

    [Fact]
    public async Task Search_RespectsMaxAndReturnsNewest()
    {
        for (var i = 1; i <= 5; i++)
            await Agregar($"e{i}", date: new DateTime(2026, 1, i));

        var r = await _t.Audit.SearchAsync(null, null, Todas, null, 2);

        Assert.Equal(["e5", "e4"], r.Select(a => a.Description));
    }

    [Fact]
    public async Task EntityHistory_OnlyThatEntity()
    {
        await _t.Audit.LogAsync(AuditCategory.Stock, "a", "uno", null, AuditEntity.Product, 1);
        await _t.Audit.LogAsync(AuditCategory.Stock, "a", "dos", null, AuditEntity.Product, 1);
        await _t.Audit.LogAsync(AuditCategory.Stock, "a", "otro id", null, AuditEntity.Product, 2);
        await _t.Audit.LogAsync(AuditCategory.Sales, "a", "otra entidad", null, AuditEntity.Sale, 1);

        var r = await _t.Audit.GetForEntityAsync(AuditEntity.Product, 1);

        Assert.Equal(["dos", "uno"], r.Select(a => a.Description));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Cleanup_WithZeroOrNegative_KeepsEverything(int days)
    {
        await Agregar("vieja", date: DateTime.Now.AddYears(-10));

        Assert.Equal(0, await _t.Audit.CleanupAsync(days));
        Assert.Single(await _t.AuditLog());
    }

    [Fact]
    public async Task Cleanup_DeletesOnlyOlderThanLimit()
    {
        await Agregar("vieja", date: DateTime.Now.AddDays(-31));
        await Agregar("nueva", date: DateTime.Now.AddDays(-29));

        Assert.Equal(1, await _t.Audit.CleanupAsync(30));
        Assert.Equal("nueva", Assert.Single(await _t.AuditLog()).Description);
    }

    [Fact]
    public async Task BackgroundLog_EventuallyWrites()
    {
        _t.Audit.LogFireAndForget(AuditCategory.System, "a", "en segundo plano");

        for (var i = 0; i < 100 && (await _t.AuditLog()).Count == 0; i++)
            await Task.Delay(20);

        Assert.Single(await _t.AuditLog());
    }

    [Fact]
    public void CategoryName_SessionHasAccent()
    {
        Assert.Equal("Sesión", AuditCategory.Session.DisplayName());
        Assert.Equal("Arqueos", AuditCategory.StockCounts.DisplayName());
    }
}

public class AuditDiffTests
{
    [Fact]
    public void NoChanges_Nothing()
    {
        var d = new AuditDiff().Track("A", "x", "x").Track("B", 1, 1).Track("C", null, null);

        Assert.False(d.HasChanges);
        Assert.Equal("", d.ToString());
    }

    [Fact]
    public void Changes_OneLinePerField()
    {
        var d = new AuditDiff().Track("A", "x", "y").Track("B", "z", "z").Track("C", 1, 2);

        Assert.True(d.HasChanges);
        Assert.Equal("A: x → y\nC: 1 → 2", d.ToString());
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(null, "   ")]
    [InlineData("", null)]
    public void NullAndEmpty_AreTheSame(string? before, string? after)
    {
        Assert.False(new AuditDiff().Track("A", before, after).HasChanges);
    }

    [Fact]
    public void Formats_EmptyAmountAndDate()
    {
        Assert.Equal("A: (vacío) → x", new AuditDiff().Track("A", null, "x").ToString());
        Assert.Equal("A: $1.50 → $2.00", new AuditDiff().Track("A", 1.5m, 2m).ToString());
        Assert.Equal("A: 09/03/2026 → 10/03/2026",
            new AuditDiff().Track("A", new DateTime(2026, 3, 9), new DateTime(2026, 3, 10)).ToString());
    }
}

public class UnsavedGuardTests
{
    private static Func<Task<GuardChoice>> Elegir(GuardChoice c) => () => Task.FromResult(c);

    [Fact]
    public async Task NoRegisteredForms_CanLeave()
    {
        var g = new UnsavedGuard();

        Assert.False(g.IsDirty);
        Assert.True(await g.TryLeaveAsync());
    }

    [Fact]
    public async Task CleanForm_DoesNotAsk()
    {
        var g = new UnsavedGuard { DialogHandler = () => throw new InvalidOperationException("No debía preguntar") };
        g.Register(() => false, () => Task.FromResult(true), () => { });

        Assert.True(await g.TryLeaveAsync());
    }

    [Fact]
    public async Task Discard_CallsDiscardAndLetsLeave()
    {
        var discarded = false;
        var g = new UnsavedGuard { DialogHandler = Elegir(GuardChoice.Discard) };
        g.Register(() => true, () => Task.FromResult(false), () => discarded = true);

        Assert.True(await g.TryLeaveAsync());
        Assert.True(discarded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Save_OnlyLeavesIfSaveWorked(bool savedOk)
    {
        var g = new UnsavedGuard { DialogHandler = Elegir(GuardChoice.Save) };
        g.Register(() => true, () => Task.FromResult(savedOk), () => { });

        Assert.Equal(savedOk, await g.TryLeaveAsync());
    }

    [Fact]
    public void LastRegistered_IsActive_AndClosingRestoresPrevious()
    {
        var g = new UnsavedGuard();
        g.Register(() => true, () => Task.FromResult(true), () => { });
        var modal = g.Register(() => false, () => Task.FromResult(true), () => { });

        Assert.False(g.IsDirty); // the modal is in charge, and it is clean

        modal.Dispose();

        Assert.True(g.IsDirty);
    }
}

public class ImageViewerTests
{
    [Fact]
    public void ShowAndClose_NotifyAndUpdate()
    {
        var v = new ImageViewer();
        var notices = 0;
        v.Changed += () => notices++;

        v.Show("https://x/a.jpg", "Título");
        Assert.Equal(("https://x/a.jpg", "Título"), (v.Src, v.Title));

        v.Close();
        Assert.Null(v.Src);
        Assert.Null(v.Title);
        Assert.Equal(2, notices);
    }
}

public class ModelTests
{
    [Fact]
    public void Sale_SubtotalAndTotalWithDiscount()
    {
        var v = new Sale
        {
            DiscountAmount = 30,
            Items =
            [
                new SaleItem { SalePrice = 100, Quantity = 2 },
                new SaleItem { SalePrice = 50, Quantity = 1 }
            ]
        };

        Assert.Equal(250m, v.Subtotal);
        Assert.Equal(220m, v.Total);
    }

    [Fact]
    public void ProfitRow_Calculations()
    {
        var f = new ProfitReportRow { UnitsSold = 4, TotalCost = 100, TotalRevenue = 180 };

        Assert.Equal(80m, f.TotalProfit);
        Assert.Equal(25m, f.AvgPurchasePrice);
        Assert.Equal(45m, f.AvgSalePrice);
        Assert.Equal(20m, f.ProfitPerUnit);
    }

    [Fact]
    public void ProfitRow_WithoutItems_DoesNotDivideByZero()
    {
        var f = new ProfitReportRow();

        Assert.Equal(0m, f.AvgPurchasePrice);
        Assert.Equal(0m, f.AvgSalePrice);
        Assert.Equal(0m, f.ProfitPerUnit);
    }

    [Fact]
    public void OnlyTwoPaymentMethodsExist()
    {
        Assert.Equal([PaymentType.Cash, PaymentType.MercadoPago], Enum.GetValues<PaymentType>());
        Assert.Equal(0, (int)PaymentType.Cash);
        Assert.Equal(1, (int)PaymentType.MercadoPago);
    }
}
