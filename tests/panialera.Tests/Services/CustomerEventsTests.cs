using Microsoft.EntityFrameworkCore;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.Services;

public class PhoneNumbersTests
{
    [Theory]
    [InlineData("+54 9 264 412-3456", "2644123456")]
    [InlineData("+54 264 412 3456", "2644123456")]
    [InlineData("549 264 4123456", "2644123456")]
    [InlineData("0264 15 412 3456", "2644123456")]
    [InlineData("264 15 4123456", "2644123456")]
    [InlineData("(0264) 412-3456", "2644123456")]
    [InlineData("15 412-3456", "2644123456")]
    [InlineData("412-3456", "2644123456")]
    [InlineData("011 15 1234-5678", "1112345678")]
    [InlineData("+54 9 11 1234-5678", "1112345678")]
    [InlineData("0294 4123456", "2944123456")]
    public void National_CompletesArgentineNumbers(string written, string expected) =>
        Assert.Equal(expected, PhoneNumbers.National(written, "264"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("123")]
    [InlineData("+1 415 555 0100")]
    public void National_IsNullWhenItCannotBeCompleted(string? written) =>
        Assert.Null(PhoneNumbers.National(written, "264"));

    [Fact]
    public void ForWhatsApp_AddsTheCountryCodeAndThe9()
    {
        Assert.Equal("5492644123456", PhoneNumbers.ForWhatsApp("15 412-3456", "264"));
        Assert.Equal("5493814123456", PhoneNumbers.ForWhatsApp("412-3456", "0381"));
    }

    [Fact]
    public void Same_ComparesDifferentWayOfWritingTheSameNumber()
    {
        Assert.True(PhoneNumbers.Same("+54 9 264 412-3456", "0264 15 412 3456"));
        Assert.False(PhoneNumbers.Same("2644123456", "2644123457"));
        Assert.False(PhoneNumbers.Same(null, null));
    }
}

public class CustomerEventsTests : IDisposable
{
    private readonly TestDb _t = new();
    private readonly FakeEventLog _log = new();
    private readonly EventImportService _import;

    public CustomerEventsTests() => _import = new EventImportService(_t.Sales, _t.Products, _t.Customers, _t.Audit, _log);

    public void Dispose() => _t.Dispose();

    private async Task<Customer> NewCustomer(string name = "Marta", string? phone = null) =>
        (await _t.Customers.AddAsync(new Customer { Name = name, Phone = phone })).customer!;

    [Fact]
    public async Task Create_AddsTheCustomer()
    {
        var user = await _t.NewUser();
        var stored = _log.Add(new
        {
            formatVersion = 1, name = " Marta Gómez ", phone = "264 412-3456", address = "", userId = user.Id, fromContacts = true
        }, type: "customer");

        var run = await _import.RunOnceAsync();

        Assert.Equal(new ImportRun(1, 0, true, null), run);
        var c = Assert.Single(await _t.Customers.GetAllAsync());
        Assert.Equal(("Marta Gómez", "264 412-3456", (string?)null), (c.Name, c.Phone, c.Address));
        Assert.Equal(c.Id.ToString(), stored.ResultId);
        var entry = Assert.Single(await _t.AuditLog(AuditCategory.Customers), a => a.Action == "Crear desde el celular");
        Assert.Contains("agenda", entry.Details);
        Assert.Equal("juana", entry.UserName);
    }

    [Fact]
    public async Task Create_WithoutName_IsAnError()
    {
        var stored = _log.Add(new { formatVersion = 1, name = " " }, type: "customer");

        await _import.RunOnceAsync();

        Assert.Equal("Error", stored.Status);
        Assert.Empty(await _t.Customers.GetAllAsync());
    }

    [Fact]
    public async Task Create_IsNotAppliedTwice()
    {
        var stored = _log.Add(new { formatVersion = 1, name = "Marta" }, type: "customer");
        _log.FailOnMarkApplied = new HttpRequestException("sin red");

        await _import.RunOnceAsync();
        _log.FailOnMarkApplied = null;
        await _import.RunOnceAsync();

        Assert.Single(await _t.Customers.GetAllAsync());
        Assert.Equal("Aplicada", stored.Status);
    }

    [Fact]
    public async Task Edit_AppliesWhenTheSeenValuesMatch()
    {
        var c = await NewCustomer(phone: null);
        _log.Add(new
        {
            formatVersion = 1, customerId = c.Id, name = c.Name,
            changes = new { phone = new { seen = (string?)null, @new = "264 412-3456" }, optional1 = new { seen = "", @new = "Mamá de Lola" } }
        }, type: "customerEdit");

        var run = await _import.RunOnceAsync();

        Assert.Equal(new ImportRun(1, 0, true, null), run);
        var read = (await _t.Customers.GetByIdAsync(c.Id))!;
        Assert.Equal(("264 412-3456", "Mamá de Lola"), (read.Phone, read.Optional1));
        Assert.Contains(await _t.AuditLog(AuditCategory.Customers), a => a.Action == "Editar desde el celular");
    }

    [Fact]
    public async Task Edit_WhenTheDesktopChangedTheField_TheDesktopWins()
    {
        var c = await NewCustomer(phone: "111");
        c.Phone = "222";
        await _t.Customers.UpdateAsync(c);
        var stored = _log.Add(new
        {
            formatVersion = 1, customerId = c.Id, name = c.Name, changes = new { phone = new { seen = "111", @new = "333" } }
        }, type: "customerEdit");

        await _import.RunOnceAsync();

        Assert.Equal("Error", stored.Status);
        Assert.Contains("111", stored.Error);
        Assert.Contains("222", stored.Error);
        Assert.Equal("222", (await _t.Customers.GetByIdAsync(c.Id))!.Phone);
    }

    [Fact]
    public async Task DesktopForm_KeepsAPhoneEditToAnotherField()
    {
        var loaded = await NewCustomer(phone: "111");
        var phone = (await _t.Customers.GetByIdAsync(loaded.Id))!;
        phone.Address = "Calle 1";
        await _t.Customers.UpdateAsync(phone);

        var edited = new Customer { Id = loaded.Id, Name = "Marta G.", Phone = "111", CreatedAt = loaded.CreatedAt };
        await _t.Customers.UpdateAsync(edited, loaded);

        var read = (await _t.Customers.GetByIdAsync(loaded.Id))!;
        Assert.Equal(("Marta G.", "Calle 1"), (read.Name, read.Address));
    }

    [Fact]
    public void SyncedNotice_ForCustomers() =>
        Assert.Equal("Clientes sincronizados", EventImportService.SyncedNotice(0, 0, 0, 1));

    [Fact]
    public async Task PhoneSettings_PublishTheAreaCodeForThePhone()
    {
        await new PhoneSettings("264").PublishAsync(_t.Factory);
        await new PhoneSettings("381").PublishAsync(_t.Factory);

        await using var db = _t.Context();
        var setting = await db.AppSettings.SingleAsync();
        Assert.Equal((AppSettingKeys.DefaultAreaCode, "381"), (setting.Key, setting.Value));
    }

    [Theory]
    [InlineData("264", "264")]
    [InlineData(" 0381 ", "381")]
    [InlineData("", "264")]
    [InlineData(null, "264")]
    public void AreaCode_FromConfiguration(string? configured, string expected) =>
        Assert.Equal(expected, new AppConfig { DefaultAreaCode = configured }.ResolveAreaCode());
}
