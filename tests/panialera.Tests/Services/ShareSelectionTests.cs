using panialera.Services;

namespace panialera.Tests.Services;

public class ShareSelectionTests
{
    private static ShareLine Line(string key = "p:1", string name = "Pañal", string description = "XG",
        decimal price = 5500, int? max = 3) => new()
    {
        Key = key, Name = name, Description = description, Price = price, Max = max
    };

    [Fact]
    public void InfoMessage_IsTheSameAsThePhones()
    {
        var s = new ShareSelection();
        s.TryAdd(Line());
        s.TryAdd(Line("p:2", "Toallitas", "", 12500));

        Assert.Equal(
            "Actualmente tenemos estos productos:\r\n\r\n" +
            "• Pañal – XG – $5.500\r\n" +
            "• Toallitas – $12.500\r\n\r\n" +
            "Por favor, confirmame cuál deseas.",
            s.BuildInfoMessage().Replace(Environment.NewLine, "\r\n"));
    }

    [Fact]
    public void Messages_LeaveOutTheDistributorsPackingData()
    {
        var s = new ShareSelection();
        s.TryAdd(Line("d:1", "PAÑAL ESTRELLA G X60", "UxB: 2 | UxD: 1", 1000));
        s.TryAdd(Line("p:2", "Huggies", "M x 68 UxB: 3 | UxD: 1", 2000));

        Assert.Equal("", s.Lines[0].Description);
        Assert.Equal("M x 68", s.Lines[1].Description);
        foreach (var message in new[] { s.BuildInfoMessage(), s.BuildSaleMessage() })
        {
            Assert.DoesNotContain("UxB", message);
            Assert.Contains("• PAÑAL ESTRELLA G X60 – $1.000", message);
            Assert.Contains("• Huggies – M x 68 – $2.000", message);
        }
    }

    [Fact]
    public void Reconcile_AlsoLeavesOutThePackingData()
    {
        var s = new ShareSelection();
        s.TryAdd(Line());
        s.Reconcile(_ => Line(description: "XG UxB: 1 | UxD: 1"));
        Assert.Equal("XG", s.Lines[0].Description);
    }

    [Fact]
    public void SaleMessage_HasQuantitiesAndTotal()
    {
        var s = new ShareSelection();
        var pañal = Line();
        s.TryAdd(pañal);
        s.TryIncrease(pañal);
        s.TryAdd(Line("p:2", "Toallitas", "", 12500));

        Assert.Equal(
            "Los productos son:\r\n\r\n" +
            "• 2x Pañal – XG – $11.000 (2 x $5.500)\r\n" +
            "• Toallitas – $12.500\r\n\r\n" +
            "El total es de $23.500 (3 ítems).\r\n" +
            "¿Cómo deseas abonarlo?",
            s.BuildSaleMessage().Replace(Environment.NewLine, "\r\n"));
    }

    [Fact]
    public void WithoutStock_IsNotAdded()
    {
        var s = new ShareSelection();

        Assert.False(s.TryAdd(Line(max: 0)));
        Assert.Contains("no tiene stock", s.Message);
        Assert.Equal(0, s.Count);
    }

    [Fact]
    public void Quantity_IsCappedToTheStock_ButNotWithoutCap()
    {
        var s = new ShareSelection();
        var capped = Line(max: 1);
        var free = Line("d:1", max: null);
        s.TryAdd(capped);
        s.TryAdd(free);

        Assert.False(s.TryIncrease(capped));
        Assert.Contains("solo 1", s.Message);
        Assert.True(s.TryIncrease(free));
        Assert.Equal(2, free.Quantity);
    }

    [Fact]
    public void TheSameProduct_IsAddedOnce()
    {
        var s = new ShareSelection();
        s.TryAdd(Line());

        Assert.False(s.TryAdd(Line()));
        Assert.Equal(1, s.Count);
    }

    [Fact]
    public void Reconcile_UpdatesPrices_CapsQuantities_AndRemovesWhatIsGone()
    {
        var s = new ShareSelection();
        var a = Line("p:1", max: 5);
        s.TryAdd(a);
        a.Quantity = 4;
        s.TryAdd(Line("p:2"));

        s.Reconcile(key => key == "p:1" ? Line("p:1", price: 6000, max: 2) : null);

        var only = Assert.Single(s.Lines);
        Assert.Equal((6000m, 2), (only.Price, only.Quantity));
        Assert.Contains("se ajustó", s.Message);
    }

    [Fact]
    public async Task WithTheApp_OpensWhatsAppDesktopWithTheEncodedText()
    {
        var opened = new List<string>();
        var share = new WhatsAppShare(link => { opened.Add(link); return true; }, appInstalled: () => true);

        Assert.Equal(WhatsAppTarget.App, await share.TryOpenAsync("Hola $5.500\n¿Sí?"));
        Assert.Equal("whatsapp://send?text=Hola%20%245.500%0A%C2%BFS%C3%AD%3F", Assert.Single(opened));
    }

    [Fact]
    public async Task WithoutTheApp_OpensWhatsAppWeb()
    {
        var opened = new List<string>();
        var share = new WhatsAppShare(link => { opened.Add(link); return true; }, appInstalled: () => false);

        Assert.Equal(WhatsAppTarget.Web, await share.TryOpenAsync("Hola"));
        Assert.Equal("https://web.whatsapp.com/send?text=Hola", Assert.Single(opened));
    }

    [Fact]
    public async Task WhenTheAppFailsToOpen_FallsBackToWhatsAppWeb()
    {
        var opened = new List<string>();
        var share = new WhatsAppShare(link => { opened.Add(link); return link.StartsWith("https"); }, appInstalled: () => true);

        Assert.Equal(WhatsAppTarget.Web, await share.TryOpenAsync("Hola"));
        Assert.Equal(2, opened.Count);
    }

    [Fact]
    public async Task WhenNothingOpens_SaysSo()
    {
        var share = new WhatsAppShare(_ => false, appInstalled: () => false);

        Assert.Equal(WhatsAppTarget.None, await share.TryOpenAsync("Hola"));
    }

    [Fact]
    public async Task WhenOpeningThrows_SaysNothingOpened()
    {
        var share = new WhatsAppShare(_ => throw new InvalidCastException("boom"), appInstalled: () => true);

        Assert.Equal(WhatsAppTarget.None, await share.TryOpenAsync("Hola"));
    }

    [Fact]
    public async Task OpensOnItsOwnThread_NotTheCallers()
    {
        var caller = Environment.CurrentManagedThreadId;
        var opener = 0;
        var share = new WhatsAppShare(_ => { opener = Environment.CurrentManagedThreadId; return true; }, appInstalled: () => true);

        await share.TryOpenAsync("Hola");

        Assert.NotEqual(0, opener);
        Assert.NotEqual(caller, opener);
    }

    // 2026-12-02: with WhatsApp Desktop not answering, Windows never returned and the app froze.
    [Fact]
    public async Task WhenWindowsNeverAnswers_GoesOnAfterTheWait_AndDoesNotPileUpLinks()
    {
        using var windows = new ManualResetEventSlim(false);
        var opened = new List<string>();
        var share = new WhatsAppShare(link =>
        {
            lock (opened) opened.Add(link);
            windows.Wait(TimeSpan.FromSeconds(30));
            return true;
        }, appInstalled: () => true, wait: TimeSpan.FromMilliseconds(200));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(WhatsAppTarget.NoAnswer, await share.TryOpenAsync("Hola"));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");

        // A second click while Windows is still stuck: no second link.
        Assert.Equal(WhatsAppTarget.NoAnswer, await share.TryOpenChatAsync("5492644123456"));
        lock (opened) Assert.Single(opened);

        // Once Windows answers, sharing works again.
        windows.Set();
        await Task.Delay(100);
        Assert.Equal(WhatsAppTarget.App, await share.TryOpenAsync("Otra vez"));
        lock (opened) Assert.Equal(2, opened.Count);
    }
}
