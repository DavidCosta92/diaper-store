using Microsoft.EntityFrameworkCore;
using panialera.Auth;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.Services;

public class AuthServiceTests : IDisposable
{
    private readonly TestDb _t = new();
    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task Login_Valid_ReturnsUserAndLogs()
    {
        var u = await _t.NewUser("juana", password: "secreta");

        var login = await _t.Users.ValidateLoginAsync("juana", "secreta");

        Assert.Equal(u.Id, login!.Id);
        var log = Assert.Single(await _t.AuditLog(AuditCategory.Session));
        Assert.Equal("Inicio de sesión", log.Action);
        Assert.Equal((u.Id, "juana"), (log.UserId!.Value, log.UserName));
    }

    [Fact]
    public async Task Login_WrongPassword_ReturnsNullAndLogsReason()
    {
        await _t.NewUser("juana", password: "secreta");

        Assert.Null(await _t.Users.ValidateLoginAsync("juana", "mal"));

        var log = Assert.Single(await _t.AuditLog(AuditCategory.Session));
        Assert.Equal("Login fallido", log.Action);
        Assert.Equal("Contraseña incorrecta", log.Details);
    }

    [Fact]
    public async Task Login_UnknownUser_ReturnsNullAndLogsReason()
    {
        Assert.Null(await _t.Users.ValidateLoginAsync("nadie", "x"));

        var log = Assert.Single(await _t.AuditLog(AuditCategory.Session));
        Assert.Equal("Usuario inexistente", log.Details);
        Assert.Equal("nadie", log.UserName);
    }

    [Fact]
    public async Task AuditLog_NeverStoresTheAttemptedPassword()
    {
        await _t.NewUser("juana", password: "secreta");
        await _t.Users.ValidateLoginAsync("juana", "ClaveEquivocada123");

        Assert.DoesNotContain(await _t.AuditLog(), l =>
            (l.Description + l.Details).Contains("ClaveEquivocada123"));
    }

    [Fact]
    public async Task Logout_IsLoggedWithCurrentUser()
    {
        var u = await _t.NewUser("juana");
        _t.Auth.SignIn(u);

        await _t.Users.LogLogoutAsync();

        var log = Assert.Single(await _t.AuditLog(AuditCategory.Session));
        Assert.Equal("Cierre de sesión", log.Action);
        Assert.Equal("juana", log.UserName);
    }

    [Fact]
    public async Task CreateUser_TrimsNameHashesPasswordAndLogs()
    {
        var (ok, _) = await _t.Users.CreateUserAsync("  juana  ", "secreta", UserRole.Manager);

        Assert.True(ok);
        var u = Assert.Single(await _t.Users.GetAllAsync());
        Assert.Equal("juana", u.Name);
        Assert.Equal(UserRole.Manager, u.Role);
        Assert.DoesNotContain("secreta", u.PasswordHash);
        Assert.True(_t.Hasher.Verify("secreta", u.PasswordHash));
        Assert.Contains("Rol: Jefe", Assert.Single(await _t.AuditLog(AuditCategory.Users)).Details);
    }

    [Theory]
    [InlineData("   ", "clave", "nombre")]
    [InlineData("juana", "   ", "contraseña")]
    public async Task CreateUser_RequiredData(string name, string password, string error)
    {
        var r = await _t.Users.CreateUserAsync(name, password, UserRole.Employee);

        Assert.False(r.ok);
        Assert.Contains(error, r.error);
        Assert.Empty(await _t.Users.GetAllAsync());
    }

    [Fact]
    public async Task CreateUser_DuplicateName_Fails()
    {
        await _t.NewUser("juana");

        var r = await _t.Users.CreateUserAsync(" juana ", "x", UserRole.Employee);

        Assert.False(r.ok);
        Assert.Contains("Ya existe", r.error);
    }

    [Fact]
    public async Task Users_SortedByName()
    {
        await _t.NewUser("zoe");
        await _t.NewUser("ana");

        Assert.Equal(["ana", "zoe"], (await _t.Users.GetAllAsync()).Select(u => u.Name));
    }

    [Fact]
    public async Task EditUser_Missing_Fails()
    {
        Assert.False((await _t.Users.UpdateUserAsync(999, UserRole.Admin, null)).ok);
    }

    [Fact]
    public async Task EditUser_ChangesRoleAndLogs()
    {
        var u = await _t.NewUser("juana", UserRole.Employee);

        Assert.True((await _t.Users.UpdateUserAsync(u.Id, UserRole.Manager, null)).ok);

        Assert.Equal(UserRole.Manager, Assert.Single(await _t.Users.GetAllAsync()).Role);
        Assert.Equal("Rol: Empleado → Jefe", Assert.Single(await _t.AuditLog(AuditCategory.Users)).Details);
    }

    [Fact]
    public async Task EditUser_NewPassword_WorksAndIsLoggedWithoutShowingIt()
    {
        var u = await _t.NewUser("juana", password: "vieja");

        await _t.Users.UpdateUserAsync(u.Id, u.Role, "nueva");

        Assert.NotNull(await _t.Users.ValidateLoginAsync("juana", "nueva"));
        Assert.Null(await _t.Users.ValidateLoginAsync("juana", "vieja"));
        var log = Assert.Single(await _t.AuditLog(AuditCategory.Users));
        Assert.Equal("Contraseña restablecida", log.Details);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task EditUser_WithoutNewPassword_KeepsCurrentAndLogsNothing(string? password)
    {
        var u = await _t.NewUser("juana", password: "vieja");

        await _t.Users.UpdateUserAsync(u.Id, u.Role, password);

        Assert.NotNull(await _t.Users.ValidateLoginAsync("juana", "vieja"));
        Assert.Empty(await _t.AuditLog(AuditCategory.Users));
    }

    [Fact]
    public async Task EditUser_CannotRemoveRoleFromLastAdmin()
    {
        var admin = await _t.NewUser("admin", UserRole.Admin);

        var r = await _t.Users.UpdateUserAsync(admin.Id, UserRole.Employee, null);

        Assert.False(r.ok);
        Assert.Contains("último administrador", r.error);
        Assert.Equal(UserRole.Admin, Assert.Single(await _t.Users.GetAllAsync()).Role);
    }

    [Fact]
    public async Task EditUser_WithAnotherAdmin_RoleCanBeRemoved()
    {
        var admin = await _t.NewUser("admin", UserRole.Admin);
        await _t.NewUser("admin2", UserRole.Admin);

        Assert.True((await _t.Users.UpdateUserAsync(admin.Id, UserRole.Employee, null)).ok);
    }

    [Fact]
    public async Task DeleteUser_Rules()
    {
        var admin = await _t.NewUser("admin", UserRole.Admin);
        var withSales = await _t.NewUser("vendedor");
        var free = await _t.NewUser("libre");
        var p = await _t.NewProduct();
        await _t.Sell(p, userId: withSales.Id);

        // Inexistente
        Assert.False((await _t.Users.DeleteUserAsync(999, admin.Id)).ok);
        // Oneself
        Assert.Contains("tu propio usuario", (await _t.Users.DeleteUserAsync(free.Id, free.Id)).error);
        // Last admin
        Assert.Contains("último administrador", (await _t.Users.DeleteUserAsync(admin.Id, free.Id)).error);
        // With sales: the history is kept
        Assert.Contains("ya registró ventas", (await _t.Users.DeleteUserAsync(withSales.Id, admin.Id)).error);

        Assert.Equal(3, (await _t.Users.GetAllAsync()).Count);

        // Sin impedimentos
        Assert.True((await _t.Users.DeleteUserAsync(free.Id, admin.Id)).ok);
        Assert.Equal(2, (await _t.Users.GetAllAsync()).Count);
        Assert.Contains("libre", (await _t.AuditLog(AuditCategory.Users)).Last().Description);
    }

    [Fact]
    public async Task DeletingUser_AuditLogStillShowsName()
    {
        var admin = await _t.NewUser("admin", UserRole.Admin);
        var u = await _t.NewUser("juana");
        _t.Auth.SignIn(u);
        await _t.NewProduct();
        _t.Auth.SignIn(admin);

        await _t.Users.DeleteUserAsync(u.Id, admin.Id);

        Assert.Contains(await _t.AuditLog(AuditCategory.Products), l => l.UserName == "juana");
    }

    [Fact]
    public async Task ChangePassword_Rules()
    {
        var u = await _t.NewUser("juana", password: "vieja");

        Assert.Contains("obligatoria", (await _t.Users.ChangePasswordAsync(u.Id, "vieja", "  ")).error);
        Assert.Contains("no encontrado", (await _t.Users.ChangePasswordAsync(999, "vieja", "nueva")).error);
        Assert.Contains("incorrecta", (await _t.Users.ChangePasswordAsync(u.Id, "mal", "nueva")).error);
        Assert.NotNull(await _t.Users.ValidateLoginAsync("juana", "vieja"));

        Assert.True((await _t.Users.ChangePasswordAsync(u.Id, "vieja", "nueva")).ok);
        Assert.NotNull(await _t.Users.ValidateLoginAsync("juana", "nueva"));
    }

    [Fact]
    public async Task Seed_WithoutAdmin_CreatesDefaultAdmin()
    {
        _t.Users.EnsureSeed();

        var admin = Assert.Single(await _t.Users.GetAllAsync());
        Assert.Equal(("admin", UserRole.Admin), (admin.Name, admin.Role));
        Assert.NotNull(await _t.Users.ValidateLoginAsync("admin", "123"));
    }

    [Fact]
    public async Task Seed_AdminExists_DoesNotCreateAnother()
    {
        await _t.NewUser("dueño", UserRole.Admin);

        _t.Users.EnsureSeed();
        _t.Users.EnsureSeed();

        Assert.Single(await _t.Users.GetAllAsync());
    }
}

public class AuthenticationStateProviderTests
{
    private static readonly User Juana = new() { Id = 7, Name = "juana", Role = UserRole.Manager };

    [Fact]
    public void NotLoggedIn_NoCurrentUser()
    {
        var a = new AppAuthenticationStateProvider();

        Assert.Null(a.CurrentUserId);
        Assert.Null(a.CurrentUserName);
    }

    [Fact]
    public async Task SignIn_ExposesUserAndRole()
    {
        var a = new AppAuthenticationStateProvider();

        a.SignIn(Juana);

        Assert.Equal(7, a.CurrentUserId);
        Assert.Equal("juana", a.CurrentUserName);
        var state = await a.GetAuthenticationStateAsync();
        Assert.True(state.User.Identity!.IsAuthenticated);
        Assert.True(state.User.IsInRole("Manager"));
        Assert.False(state.User.IsInRole("Admin"));
    }

    [Fact]
    public async Task SignOut_ClearsSession()
    {
        var a = new AppAuthenticationStateProvider();
        a.SignIn(Juana);

        a.SignOut();

        Assert.Null(a.CurrentUserId);
        Assert.False((await a.GetAuthenticationStateAsync()).User.Identity!.IsAuthenticated);
    }

    [Fact]
    public void SignInAndSignOut_NotifyTheUi()
    {
        var a = new AppAuthenticationStateProvider();
        var notices = 0;
        a.AuthenticationStateChanged += _ => notices++;

        a.SignIn(Juana);
        a.SignOut();

        Assert.Equal(2, notices);
    }
}

public class PasswordHasherTests
{
    private readonly PasswordHasher _h = new();

    [Fact]
    public void Verify_RightAndWrongPassword()
    {
        var hash = _h.Hash("secreta");

        Assert.True(_h.Verify("secreta", hash));
        Assert.False(_h.Verify("Secreta", hash));
        Assert.False(_h.Verify("", hash));
    }

    [Fact]
    public void Hash_SamePassword_DifferentResultBecauseOfSalt()
    {
        Assert.NotEqual(_h.Hash("x"), _h.Hash("x"));
    }

    [Fact]
    public void Hash_HasSaltDotHashFormat_SoExistingUsersKeepWorking()
    {
        var parts = _h.Hash("x").Split('.');

        Assert.Equal(2, parts.Length);
        Assert.Equal(16, Convert.FromBase64String(parts[0]).Length);
        Assert.Equal(32, Convert.FromBase64String(parts[1]).Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sinpunto")]
    [InlineData("no-es-base64!.tampoco!")]
    [InlineData("AAAA.")]
    [InlineData(".")]
    [InlineData(".AAAA")]
    public void Verificar_HashGuardadoDañado_DevuelveFalsoSinRomper(string saved)
    {
        Assert.False(_h.Verify("x", saved));
    }
}
