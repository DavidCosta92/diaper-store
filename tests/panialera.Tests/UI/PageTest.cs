using Bunit;
using Microsoft.Extensions.DependencyInjection;
using panialera.Models;
using panialera.Services;

namespace panialera.Tests.UI;

// Base for the screen tests: renders the real component (bUnit) against a real SQLite
// database, without a browser. JS is mocked: each test sets up confirm() as needed.
public abstract class PageTest : BunitContext
{
    protected readonly TestDb T = new();
    protected readonly DistributorService Distributor;
    protected readonly UnsavedGuard Guard = new();
    protected readonly FakeEventLog EventLog = new();
    protected readonly SimpleMode Simple = new();

    // Links handed to WhatsApp by the share buttons (nothing is opened in the tests).
    protected readonly List<string> WhatsAppLinks = new();

    // Receipt images: where they are saved, the ones put on the clipboard and the ones shown in
    // their folder. ClipboardWorks = false simulates a clipboard that fails.
    protected readonly string ReceiptFolder = Path.Combine(Path.GetTempPath(), "panialera-tests", Guid.NewGuid().ToString("N"));
    protected readonly List<string> CopiedImages = new();
    protected readonly List<string> ShownImages = new();
    protected bool ClipboardWorks = true;
    protected static readonly byte[] DrawnImage = "fake png"u8.ToArray();

    protected PageTest()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Distributor = T.Distributor();

        Services.AddSingleton(T.Auth);
        Services.AddSingleton(T.Audit);
        Services.AddSingleton(T.Products);
        Services.AddSingleton(T.Sales);
        Services.AddSingleton(T.Users);
        Services.AddSingleton(T.Customers);
        Services.AddSingleton(T.Expenses);
        Services.AddSingleton(T.Todos);
        Services.AddSingleton(T.StockCounts);
        Services.AddSingleton(T.Insights);
        Services.AddSingleton(T.Ai);
        Services.AddSingleton(new EventImportService(T.Sales, T.Products, T.Customers, T.Audit, EventLog));
        Services.AddSingleton(Distributor);
        Services.AddSingleton(Guard);
        Services.AddSingleton(Simple);
        Services.AddSingleton(new ImageViewer());
        Services.AddSingleton(new WhatsAppShare(link =>
        {
            WhatsAppLinks.Add(link);
            return true;
        }, appInstalled: () => true));
        Services.AddSingleton(new PhoneSettings(PhoneNumbers.DefaultAreaCode));
        Services.AddSingleton(new ReceiptImageShare(ReceiptFolder, path =>
        {
            if (ClipboardWorks)
                CopiedImages.Add(path);
            return ClipboardWorks;
        }, showFile: ShownImages.Add));
        JSInterop.Setup<string>("carinitosReceipt.render", _ => true).SetResult(Convert.ToBase64String(DrawnImage));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            T.Dispose();
            if (Directory.Exists(ReceiptFolder))
                Directory.Delete(ReceiptFolder, recursive: true);
        }
    }

    // Turns simple mode on as if the switch had been touched (localStorage is mocked).
    protected Task TurnOnSimpleMode() => Simple.SetAsync(JSInterop.JSRuntime, true);

    protected void Confirm(bool answer) => JSInterop.Setup<bool>("confirm", _ => true).SetResult(answer);

    protected async Task<User> LogIn(string name = "juana", UserRole role = UserRole.Employee)
    {
        var u = await T.NewUser(name, role);
        T.Auth.SignIn(u);
        return u;
    }

    protected async Task LoadCatalog(params DistributorProduct[] products)
    {
        await using var db = T.Context();
        db.DistributorProducts.AddRange(products);
        await db.SaveChangesAsync();
    }
}
