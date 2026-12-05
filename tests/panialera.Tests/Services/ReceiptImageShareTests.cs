using System.Diagnostics;
using panialera.Services;

namespace panialera.Tests.Services;

public class ReceiptImageShareTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "panialera-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Save_WritesTheImage_AndDeletesTheOnesOlderThanAWeek()
    {
        Directory.CreateDirectory(_folder);
        var old = Path.Combine(_folder, "comprobante-venta-1.png");
        var recent = Path.Combine(_folder, "comprobante-venta-2.png");
        File.WriteAllBytes(old, [1]);
        File.WriteAllBytes(recent, [2]);
        File.SetLastWriteTime(old, DateTime.Now.AddDays(-8));
        File.SetLastWriteTime(recent, DateTime.Now.AddDays(-6));
        var share = new ReceiptImageShare(_folder, _ => true, _ => { });

        var path = share.Save([9, 9], "comprobante-venta-3.png");

        Assert.Equal(Path.Combine(_folder, "comprobante-venta-3.png"), path);
        Assert.Equal([9, 9], File.ReadAllBytes(path));
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
    }

    [Fact]
    public async Task TryCopy_CopiesOnAnSTAThread()
    {
        ApartmentState? apartment = null;
        var share = new ReceiptImageShare(_folder, _ => { apartment = Thread.CurrentThread.GetApartmentState(); return true; }, _ => { });

        Assert.True(await share.TryCopyAsync("x.png"));
        Assert.Equal(ApartmentState.STA, apartment);
    }

    [Fact]
    public async Task TryCopy_WhenTheClipboardHangs_GivesUpWithoutWaitingForIt()
    {
        using var release = new ManualResetEventSlim();
        var share = new ReceiptImageShare(_folder, _ => { release.Wait(); return true; }, _ => { }, wait: TimeSpan.FromMilliseconds(200));
        var clock = Stopwatch.StartNew();

        Assert.False(await share.TryCopyAsync("x.png"));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2));
        release.Set();
    }

    [Fact]
    public async Task TryCopy_WhenTheClipboardFails_ReturnsFalse()
    {
        var share = new ReceiptImageShare(_folder, _ => throw new System.Runtime.InteropServices.ExternalException("busy"), _ => { });

        Assert.False(await share.TryCopyAsync("x.png"));
    }

    [Fact]
    public void ShowFile_NeverThrows()
    {
        var share = new ReceiptImageShare(_folder, _ => true, _ => throw new InvalidOperationException("no explorer"));

        share.ShowFile("x.png");
    }
}
