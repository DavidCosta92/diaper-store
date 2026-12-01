using Microsoft.EntityFrameworkCore;
using panialera.Data;
using panialera.Models;

namespace panialera.Services;

// Saves the daily photo of the stock (see StockSnapshot). Checked at startup and every few
// minutes while the app is open, so a day that starts with the app already open also gets one.
public class StockSnapshotService(IDbContextFactory<PanialContext> factory)
{
    // The startup check and the timer must not both save the same day.
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Takes today's photo if there is none yet. Returns how many rows it saved (0 = already taken).
    public async Task<int> TakeIfDueAsync(DateTime? now = null)
    {
        await _gate.WaitAsync();
        try
        {
            return await TakeAsync((now ?? DateTime.Now).Date);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<int> TakeAsync(DateTime today)
    {
        await using var db = factory.CreateDbContext();
        if (await db.StockSnapshots.AnyAsync(s => s.Date == today))
            return 0;

        var rows = await db.Products.AsNoTracking()
            .Select(p => new StockSnapshot
            {
                Date = today,
                ProductId = p.Id,
                Stock = p.Stock,
                PurchasePrice = p.PurchasePrice,
                SalePrice = p.SalePrice
            })
            .ToListAsync();
        db.StockSnapshots.AddRange(rows);
        await db.SaveChangesAsync();
        Logger.Info($"Stock snapshot for {today:yyyy-MM-dd}: {rows.Count} products");
        return rows.Count;
    }

    // For the timers: a failure goes through ErrorHub instead of breaking the caller.
    public async Task RunIfDueAsync()
    {
        try
        {
            await TakeIfDueAsync();
        }
        catch (Exception ex)
        {
            ErrorHub.Report(ex, "No se pudo guardar la foto diaria del stock");
        }
    }
}
