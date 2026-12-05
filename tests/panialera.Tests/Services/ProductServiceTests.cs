using Microsoft.EntityFrameworkCore;
using panialera.Models;

namespace panialera.Tests.Services;

public class ProductServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task Create_StoresProductWhoAndWhen()
    {
        var u = await _t.NewUser();
        var p = await _t.Products.AddAsync(new Product { Name = "Toallitas", PurchasePrice = 1, SalePrice = 2 }, u.Id);

        var read = await _t.Products.GetByIdWithUserAsync(p.Id);
        Assert.Equal("Toallitas", read!.Name);
        Assert.Equal(u.Id, read.LastUpdatedByUserId);
        Assert.Equal(u.Name, read.LastUpdatedByUser!.Name);
        Assert.NotNull(read.LastUpdatedAt);
    }

    [Fact]
    public async Task Create_RecordsInitialPriceInHistory()
    {
        var p = await _t.NewProduct(cost: 100, price: 150);

        var history = await _t.Products.GetPriceHistoryAsync(p.Id);
        var h = Assert.Single(history);
        Assert.Equal(100m, h.PurchasePrice);
        Assert.Equal(150m, h.SalePrice);
    }

    [Fact]
    public async Task Create_WithStock_LogsCreationAndInitialStock()
    {
        var p = await _t.NewProduct(name: "Pañal", description: "Talle M", stock: 7, code: "A1", category: "Bebé");

        var created = Assert.Single(await _t.AuditLog(AuditCategory.Products));
        Assert.Equal("Crear", created.Action);
        Assert.Contains("Pañal - Talle M", created.Description);
        Assert.Contains("Código: A1", created.Details);
        Assert.Contains("Categoría: Bebé", created.Details);
        Assert.Equal((AuditEntity.Product, p.Id), (created.EntityType, created.EntityId));

        var stock = Assert.Single(await _t.AuditLog(AuditCategory.Stock));
        Assert.Equal("Stock inicial", stock.Action);
        Assert.Equal("0 → 7", stock.Details);
    }

    [Fact]
    public async Task Create_WithoutStock_LogsNoStockMovement()
    {
        await _t.NewProduct(stock: 0);
        Assert.Empty(await _t.AuditLog(AuditCategory.Stock));
    }

    [Fact]
    public async Task Edit_PriceChange_AddsToHistory()
    {
        var p = await _t.NewProduct(cost: 100, price: 150);

        p.SalePrice = 180;
        await _t.Products.UpdateAsync(p);

        var history = await _t.Products.GetPriceHistoryAsync(p.Id);
        Assert.Equal(2, history.Count);
        Assert.Contains(history, h => h.SalePrice == 180m);
    }

    [Fact]
    public async Task Edit_NoPriceChange_DoesNotAddToHistory()
    {
        var p = await _t.NewProduct();

        p.Name = "Otro nombre";
        await _t.Products.UpdateAsync(p);

        Assert.Single(await _t.Products.GetPriceHistoryAsync(p.Id));
    }

    [Fact]
    public async Task Edit_LogsEachFieldBeforeAndAfter()
    {
        var p = await _t.NewProduct(name: "Viejo", cost: 100, price: 150, minStock: 1);

        p.Name = "Nuevo";
        p.Code = "X9";
        p.Category = "Higiene";
        p.Description = "Grande";
        p.PurchasePrice = 110;
        p.SalePrice = 160;
        p.MinStock = 5;
        await _t.Products.UpdateAsync(p);

        var edit = (await _t.AuditLog(AuditCategory.Products)).Last();
        Assert.Equal("Editar", edit.Action);
        Assert.Contains("Nombre: Viejo → Nuevo", edit.Details);
        Assert.Contains("Código: (vacío) → X9", edit.Details);
        Assert.Contains("Categoría: (vacío) → Higiene", edit.Details);
        Assert.Contains("Descripción:  → Grande", edit.Details);
        Assert.Contains("Precio compra: $100.00 → $110.00", edit.Details);
        Assert.Contains("Precio venta: $150.00 → $160.00", edit.Details);
        Assert.Contains("Stock mínimo: 1 → 5", edit.Details);
    }

    [Fact]
    public async Task Edit_StockChange_IsSeparateMovementNotEdit()
    {
        var p = await _t.NewProduct(stock: 10);

        p.Stock = 8;
        await _t.Products.UpdateAsync(p);

        Assert.Single(await _t.AuditLog(AuditCategory.Products)); // only the creation
        var adjustment = (await _t.AuditLog(AuditCategory.Stock)).Last();
        Assert.Equal("Ajuste manual", adjustment.Action);
        Assert.Contains("-2", adjustment.Description);
        Assert.Equal("10 → 8", adjustment.Details);
    }

    [Fact]
    public async Task Edit_NoChanges_DoesNotWriteAuditLog()
    {
        var p = await _t.NewProduct();
        var before = (await _t.AuditLog()).Count;

        await _t.Products.UpdateAsync(p);

        Assert.Equal(before, (await _t.AuditLog()).Count);
    }

    [Fact]
    public async Task Edit_ProductFromList_StoresEditingUser()
    {
        var ana = await _t.NewUser("ana");
        var beto = await _t.NewUser("beto");
        var p = await _t.Products.AddAsync(new Product { Name = "X" }, ana.Id);

        // The list brings the product with the last editor included.
        var fromList = (await _t.Products.GetAllAsync()).Single(x => x.Id == p.Id);
        fromList.Name = "Y";
        await _t.Products.UpdateAsync(fromList, beto.Id);

        var read = await _t.Products.GetByIdWithUserAsync(p.Id);
        Assert.Equal("beto", read!.LastUpdatedByUser!.Name);
    }

    [Fact]
    public async Task Edit_ProductFromList_DoesNotOverwriteUserPassword()
    {
        var ana = await _t.NewUser("ana", password: "vieja");
        var p = await _t.Products.AddAsync(new Product { Name = "X" }, ana.Id);
        var fromList = (await _t.Products.GetAllAsync()).Single(x => x.Id == p.Id);

        // Ana changes her password while the products screen has the data loaded.
        var (ok, _) = await _t.Users.ChangePasswordAsync(ana.Id, "vieja", "nueva");
        Assert.True(ok);

        fromList.Name = "Y";
        await _t.Products.UpdateAsync(fromList, ana.Id);

        Assert.NotNull(await _t.Users.ValidateLoginAsync("ana", "nueva"));
    }

    [Fact]
    public async Task Edit_ImageReplaced_DeletesOldFile()
    {
        var old = await _t.Products.SaveImageAsync([1], ".jpg");
        var newOne = await _t.Products.SaveImageAsync([2], ".jpg");
        var p = await _t.NewProduct(image: old);

        p.ImageFile = newOne;
        await _t.Products.UpdateAsync(p);

        Assert.False(File.Exists(Path.Combine(AppImages.ProductsDir, old)));
        Assert.True(File.Exists(Path.Combine(AppImages.ProductsDir, newOne)));
        Assert.Contains("Imagen: reemplazada", (await _t.AuditLog(AuditCategory.Products)).Last().Details);
    }

    [Fact]
    public async Task Edit_ImageRemoved_DeletesFileAndLogs()
    {
        var old = await _t.Products.SaveImageAsync([1], ".jpg");
        var p = await _t.NewProduct(image: old);

        p.ImageFile = null;
        await _t.Products.UpdateAsync(p);

        Assert.False(File.Exists(Path.Combine(AppImages.ProductsDir, old)));
        Assert.Contains("Imagen: quitada", (await _t.AuditLog(AuditCategory.Products)).Last().Details);
    }

    [Fact]
    public async Task SaveImage_UniqueNameAndLowercaseExtension()
    {
        var a = await _t.Products.SaveImageAsync([1, 2, 3], ".PNG");
        var b = await _t.Products.SaveImageAsync([1, 2, 3], ".PNG");

        Assert.NotEqual(a, b);
        Assert.EndsWith(".png", a);
        Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(Path.Combine(AppImages.ProductsDir, a)));
    }

    [Fact]
    public async Task Delete_RemovesProductImageAndPriceHistory_AndLogs()
    {
        var img = await _t.Products.SaveImageAsync([1], ".jpg");
        var p = await _t.NewProduct(name: "Chau", stock: 3, image: img);

        await _t.Products.DeleteAsync(p.Id);

        Assert.Null(await _t.Products.GetByIdAsync(p.Id));
        Assert.False(File.Exists(Path.Combine(AppImages.ProductsDir, img)));
        Assert.Empty(await _t.Products.GetPriceHistoryAsync(p.Id));
        var low = (await _t.AuditLog(AuditCategory.Products)).Last();
        Assert.Equal("Eliminar", low.Action);
        Assert.Contains("Stock al eliminar: 3", low.Details);
    }

    [Fact]
    public async Task Delete_MissingProduct_DoesNothing()
    {
        await _t.Products.DeleteAsync(999);
        Assert.Empty(await _t.AuditLog());
    }

    [Fact]
    public async Task Delete_ProductHistoryStaysInAuditLog()
    {
        var p = await _t.NewProduct();
        await _t.Products.DeleteAsync(p.Id);

        var cambios = await _t.Products.GetChangesAsync(p.Id);
        Assert.Contains(cambios, c => c.Action == "Eliminar");
        Assert.Contains(cambios, c => c.Action == "Crear");
    }

    [Fact]
    public async Task DeletedProductIdsAreNotReused()
    {
        // Sales and stock counts point to the product by Id, without a foreign key: if an Id were
        // reused, voiding an old sale would add stock to the wrong product.
        var p = await _t.NewProduct();
        await _t.Products.DeleteAsync(p.Id);

        var other = await _t.NewProduct();

        Assert.True(other.Id > p.Id);
    }

    [Fact]
    public async Task Update_WithLoadedStock_KeepsASaleRegisteredDuringTheEdit()
    {
        var p = await _t.NewProduct(stock: 10);
        await _t.Sell(p, 3);

        p.Name = "Renombrado";
        await _t.Products.UpdateAsync(p, loadedStock: 10);

        Assert.Equal(7, await _t.Stock(p.Id));
    }

    [Fact]
    public async Task Update_WithLoadedStock_AppliesTheManualChangeToTheCurrentStock()
    {
        var p = await _t.NewProduct(stock: 10);
        await _t.Sell(p, 3);

        p.Stock = 15;
        var updated = await _t.Products.UpdateAsync(p, loadedStock: 10);

        Assert.Equal(12, updated.Stock);
        Assert.Equal(12, await _t.Stock(p.Id));
        var move = (await _t.AuditLog(AuditCategory.Stock)).Last();
        Assert.Equal("Ajuste manual", move.Action);
        Assert.Equal("7 → 12", move.Details);
    }

    [Theory]
    [InlineData("abc-1")]
    [InlineData("ABC-1")]
    [InlineData("  abc-1  ")]
    public async Task FindByCode_IgnoresCaseAndSpaces(string search)
    {
        var p = await _t.NewProduct(code: " Abc-1 ");
        await _t.NewProduct(code: "otro");

        var found = await _t.Products.GetByCodeAsync(search);

        Assert.Equal(p.Id, Assert.Single(found).Id);
    }

    [Fact]
    public async Task FindByCode_FindsTheRepeatsOfAnOlderDatabase()
    {
        await _t.NewProduct(code: "A");
        await using (var db = _t.Context())
        {
            db.Products.Add(new Product { Name = "Viejo", Code = "a" });
            await db.SaveChangesAsync();
        }

        Assert.Equal(2, (await _t.Products.GetByCodeAsync("a")).Count);
    }

    [Fact]
    public async Task Add_WithACodeThatExists_IsRejected()
    {
        await _t.NewProduct("Pañal", code: "A1");

        var ex = await Assert.ThrowsAsync<panialera.Services.DuplicateCodeException>(() => _t.NewProduct("Otro", code: " a1 "));

        Assert.Contains("Ya existe Pañal con el código a1", ex.Message);
        Assert.Single(await _t.Products.GetAllAsync());
    }

    [Fact]
    public async Task Update_ToTheCodeOfAnotherProduct_IsRejected()
    {
        await _t.NewProduct("Pañal", code: "A1");
        var other = await _t.NewProduct("Otro", code: "B2");

        other.Code = "A1";

        await Assert.ThrowsAsync<panialera.Services.DuplicateCodeException>(() => _t.Products.UpdateAsync(other));
        Assert.Equal("B2", (await _t.Products.GetByIdAsync(other.Id))!.Code);
    }

    [Fact]
    public async Task Update_KeepingItsOwnCode_IsFine()
    {
        var p = await _t.NewProduct("Pañal", code: "A1");
        p.Name = "Pañal XG";

        await _t.Products.UpdateAsync(p);

        Assert.Equal("Pañal XG", (await _t.Products.GetByIdAsync(p.Id))!.Name);
    }

    [Fact]
    public async Task FindByCode_WithAccentedLetters_IgnoresCase()
    {
        await _t.NewProduct(code: "ÑANDÚ-1");

        Assert.Single(await _t.Products.GetByCodeAsync("ñandú-1"));
    }

    [Fact]
    public async Task Categories_DistinctSortedAndNonEmpty()
    {
        await _t.NewProduct(category: "Zeta");
        await _t.NewProduct(category: "Alfa");
        await _t.NewProduct(category: "Alfa");
        await _t.NewProduct(category: "");
        await _t.NewProduct(category: null);

        Assert.Equal(["Alfa", "Zeta"], await _t.Products.GetCategoriesAsync());
    }

    [Fact]
    public async Task List_SortedById()
    {
        var a = await _t.NewProduct("B");
        var b = await _t.NewProduct("A");

        Assert.Equal([a.Id, b.Id], (await _t.Products.GetAllAsync()).Select(p => p.Id));
    }

    [Fact]
    public async Task DeletingUser_LeavesProductWithoutLastEditor()
    {
        var u = await _t.NewUser();
        var admin = await _t.NewUser("admin", UserRole.Admin);
        var p = await _t.Products.AddAsync(new Product { Name = "X" }, u.Id);

        var (ok, _) = await _t.Users.DeleteUserAsync(u.Id, admin.Id);

        Assert.True(ok);
        await using var db = _t.Context();
        Assert.Null((await db.Products.AsNoTracking().FirstAsync(x => x.Id == p.Id)).LastUpdatedByUserId);
    }
}
