using Microsoft.EntityFrameworkCore;
using panialera.Data;
using panialera.Models;

namespace panialera.Services;

// Computes the Insights screen from the sales and products. The numbers are computed here,
// never by an AI: the AI analysis (AiAnalysisService) reads these numbers, not the raw sales.
//
// Rules:
// - Only sales that are not voided count.
// - A sale's discount is shared among its items by their weight in the subtotal, so the
//   groups add up to what was actually charged.
// - Items are classified with the current product when it still exists (a corrected name
//   counts) or with the sale's snapshot when it was deleted.
// - Coverage and dead stock look back from the end of the range, using every sale up to it,
//   and use the current stock.
public class InsightsService(IDbContextFactory<PanialContext> factory)
{
    public const int DefaultDeadStockDays = 60;
    public const int DefaultCoverageDays = 60;

    // A product whose stock lasts less than this is shown as "low".
    public const int LowCoverageDays = 15;

    public async Task<InsightsReport> BuildAsync(DateTime? from = null, DateTime? to = null,
        int deadStockDays = DefaultDeadStockDays, int coverageDays = DefaultCoverageDays, DateTime? now = null)
    {
        await using var db = factory.CreateDbContext();
        var sales = await db.Sales.AsNoTracking()
            .Where(s => !s.Voided)
            .Include(s => s.Items)
            .Include(s => s.Customer)
            .ToListAsync();
        var products = await db.Products.AsNoTracking().ToListAsync();
        return Build(sales, products, from, to, deadStockDays, coverageDays, now ?? DateTime.Now);
    }

    public static InsightsReport Build(IReadOnlyList<Sale> allSales, IReadOnlyList<Product> products,
        DateTime? from, DateTime? to, int deadStockDays, int coverageDays, DateTime now)
    {
        deadStockDays = Math.Max(1, deadStockDays);
        coverageDays = Math.Max(1, coverageDays);
        var valid = allSales.Where(s => !s.Voided).ToList();
        var end = (to ?? now).Date.AddDays(1); // exclusive
        var start = (from?.Date) ?? (valid.Count > 0 ? valid.Min(s => s.Date).Date : end.AddDays(-1));
        if (start >= end)
            start = end.AddDays(-1);

        var productById = products.ToDictionary(p => p.Id);
        var traitsCache = new Dictionary<(int, string, string), ProductTraits>();
        ProductTraits Traits(SaleItem i)
        {
            var key = (i.ProductId, i.ProductName, i.ProductDescription);
            if (!traitsCache.TryGetValue(key, out var t))
            {
                t = productById.TryGetValue(i.ProductId, out var p)
                    ? ProductClassifier.Classify(p.Name, p.Description, p.Category)
                    : ProductClassifier.Classify(i.ProductName, i.ProductDescription);
                traitsCache[key] = t;
            }
            return t;
        }

        // Every sold item up to the end of the range (for coverage and dead stock) ...
        var upToEnd = Lines(valid.Where(s => s.Date < end), Traits).ToList();
        // ... and the ones inside the range (for everything else).
        var lines = upToEnd.Where(l => l.Date >= start).ToList();

        var revenue = lines.Sum(l => l.Revenue);
        var profit = lines.Sum(l => l.Profit);
        var units = lines.Sum(l => l.Quantity);
        var salesInRange = valid.Where(s => s.Date >= start && s.Date < end).ToList();

        var coverage = Coverage(upToEnd, products, end, coverageDays);
        var dead = DeadStock(upToEnd, products, end, deadStockDays);
        var customers = Customers(salesInRange, lines);
        var families = Group(lines, l => l.Traits.Family, profit, units, l => l.Traits.Type)
            .OrderByDescending(r => r.Revenue).ToList();

        return new InsightsReport
        {
            From = start,
            To = end.AddDays(-1),
            DeadStockDays = deadStockDays,
            CoverageDays = coverageDays,
            Summary = new InsightsSummary
            {
                Sales = salesInRange.Count,
                Units = units,
                Revenue = revenue,
                Profit = profit,
                SalesWithCustomer = salesInRange.Count(s => s.CustomerId != null),
                RecurrentCustomers = customers.Count(c => c.Purchases >= 2),
                DeadStockValue = dead.Sum(d => d.ValueAtCost),
                DeadStockProducts = dead.Count,
                OutOfStockSellers = coverage.Count(c => c.Status == CoverageStatus.OutOfStock),
                ZeroCostItems = lines.Count(l => l.Cost == 0)
            },
            ByType = Group(lines, l => l.Traits.Type, profit, units).OrderByDescending(r => r.Revenue).ToList(),
            Families = families,
            BabySizes = Group(lines.Where(l => l.Traits.IsBabyDiaper), l => l.Traits.Size ?? "?", profit,
                    lines.Where(l => l.Traits.IsBabyDiaper).Sum(l => l.Quantity), l => ProductClassifier.BabyStage(l.Traits.Size))
                .OrderBy(r => SizeOrder(r.Key)).ToList(),
            MonthMoments = MonthMoments(lines, start, end),
            UnitsByWeekday = Enumerable.Range(0, 7)
                .Select(d => lines.Where(l => Weekday(l.Date) == d).Sum(l => l.Quantity)).ToArray(),
            SalesByHour = Enumerable.Range(0, 24)
                .Select(h => salesInRange.Count(s => s.Date.Hour == h)).ToArray(),
            Months = Months(lines, salesInRange, start, end),
            FamilyMonths = FamilyMonths(lines, families.Take(TopFamiliesByMonth).Select(f => f.Key).ToHashSet()),
            TypeMonths = lines.GroupBy(l => (l.Traits.Type, Month: MonthOf(l.Date)))
                .Select(g => new TypeMonthRow
                {
                    Type = g.Key.Type,
                    Month = g.Key.Month,
                    Units = g.Sum(l => l.Quantity),
                    Revenue = g.Sum(l => l.Revenue)
                })
                .OrderBy(r => r.Type).ThenBy(r => r.Month)
                .ToList(),
            Coverage = coverage,
            DeadStock = dead,
            DeadStockByType = dead.GroupBy(d => d.Type)
                .Select(g => new InsightGroupRow { Key = g.Key, Units = g.Sum(d => d.Stock), Value = g.Sum(d => d.ValueAtCost) })
                .OrderByDescending(r => r.Value).ToList(),
            Customers = customers,
            ZeroCostProducts = lines.Where(l => l.Cost == 0).Select(l => l.Name).Distinct().Order().ToList()
        };
    }

    private sealed record Line(int SaleId, DateTime Date, int? CustomerId, int ProductId, string Name,
        ProductTraits Traits, int Quantity, decimal Revenue, decimal Cost, bool MercadoPago)
    {
        public decimal Profit => Revenue - Cost;
    }

    private static IEnumerable<Line> Lines(IEnumerable<Sale> sales, Func<SaleItem, ProductTraits> traits)
    {
        foreach (var s in sales)
        {
            var subtotal = s.Items.Sum(i => i.SalePrice * i.Quantity);
            foreach (var i in s.Items)
            {
                var gross = i.SalePrice * i.Quantity;
                var discount = subtotal == 0 ? 0 : s.DiscountAmount * gross / subtotal;
                yield return new Line(s.Id, s.Date, s.CustomerId, i.ProductId,
                    $"{i.ProductName.Trim()} {i.ProductDescription.Trim()}".Trim(), traits(i), i.Quantity,
                    gross - discount, i.PurchasePrice * i.Quantity, i.PaymentType == PaymentType.MercadoPago);
            }
        }
    }

    private static IEnumerable<InsightGroupRow> Group(IEnumerable<Line> lines, Func<Line, string> key,
        decimal totalProfit, int totalUnits, Func<Line, string?>? detail = null) =>
        lines.GroupBy(key).Select(g =>
        {
            var revenue = g.Sum(l => l.Revenue);
            var profit = g.Sum(l => l.Profit);
            var units = g.Sum(l => l.Quantity);
            return new InsightGroupRow
            {
                Key = g.Key,
                Detail = detail?.Invoke(g.First()),
                Units = units,
                Revenue = revenue,
                Profit = profit,
                ProfitShare = totalProfit == 0 ? 0 : profit / totalProfit,
                UnitShare = totalUnits == 0 ? 0 : (decimal)units / totalUnits,
                MercadoPagoShare = revenue == 0 ? 0 : g.Where(l => l.MercadoPago).Sum(l => l.Revenue) / revenue
            };
        });

    private static readonly string[] MomentLabels = ["Principio (1 al 10)", "Mitad (11 al 20)", "Fin (21 en adelante)"];

    public static int MonthMoment(DateTime d) => d.Day <= 10 ? 0 : d.Day <= 20 ? 1 : 2;

    private static List<MonthMomentRow> MonthMoments(List<Line> lines, DateTime start, DateTime end)
    {
        var days = new int[3];
        for (var d = start; d < end; d = d.AddDays(1))
            days[MonthMoment(d)]++;

        return Enumerable.Range(0, 3).Select(m =>
        {
            var inMoment = lines.Where(l => MonthMoment(l.Date) == m).ToList();
            var revenue = inMoment.Sum(l => l.Revenue);
            return new MonthMomentRow
            {
                Label = MomentLabels[m],
                Days = days[m],
                UnitsPerDay = days[m] == 0 ? 0 : (decimal)inMoment.Sum(l => l.Quantity) / days[m],
                BabyDiaperUnitsPerDay = days[m] == 0 ? 0 : (decimal)inMoment.Where(l => l.Traits.IsBabyDiaper).Sum(l => l.Quantity) / days[m],
                MercadoPagoShare = revenue == 0 ? 0 : inMoment.Where(l => l.MercadoPago).Sum(l => l.Revenue) / revenue
            };
        }).ToList();
    }

    // Families followed month by month (the best-selling ones of the range).
    public const int TopFamiliesByMonth = 15;

    private static DateTime MonthOf(DateTime d) => new(d.Year, d.Month, 1);

    private static List<InsightMonthRow> Months(List<Line> lines, List<Sale> sales, DateTime start, DateTime end)
    {
        var rows = new List<InsightMonthRow>();
        for (var month = MonthOf(start); month < end; month = month.AddMonths(1))
        {
            var next = month.AddMonths(1);
            var from = month < start ? start : month;
            var to = next > end ? end : next;
            var inMonth = lines.Where(l => l.Date >= month && l.Date < next).ToList();
            var monthSales = sales.Where(s => s.Date >= month && s.Date < next).ToList();
            var revenue = inMonth.Sum(l => l.Revenue);
            rows.Add(new InsightMonthRow
            {
                Month = month,
                Days = (int)(to - from).TotalDays,
                Sales = monthSales.Count,
                Units = inMonth.Sum(l => l.Quantity),
                BabyDiaperUnits = inMonth.Where(l => l.Traits.IsBabyDiaper).Sum(l => l.Quantity),
                Revenue = revenue,
                Profit = inMonth.Sum(l => l.Profit),
                MercadoPagoShare = revenue == 0 ? 0 : inMonth.Where(l => l.MercadoPago).Sum(l => l.Revenue) / revenue,
                CustomerShare = monthSales.Count == 0 ? 0 : (decimal)monthSales.Count(s => s.CustomerId != null) / monthSales.Count
            });
        }
        return rows;
    }

    private static List<FamilyMonthRow> FamilyMonths(List<Line> lines, HashSet<string> families) =>
        lines.Where(l => families.Contains(l.Traits.Family))
            .GroupBy(l => (l.Traits.Family, Month: MonthOf(l.Date)))
            .Select(g => new FamilyMonthRow
            {
                Family = g.Key.Family,
                Type = g.First().Traits.Type,
                Month = g.Key.Month,
                Units = g.Sum(l => l.Quantity),
                Revenue = g.Sum(l => l.Revenue)
            })
            .OrderBy(r => r.Family).ThenBy(r => r.Month)
            .ToList();

    private static int Weekday(DateTime d) => ((int)d.DayOfWeek + 6) % 7;

    private static int SizeOrder(string size)
    {
        var i = ProductClassifier.BabySizeOrder.ToList().IndexOf(size);
        return i < 0 ? 99 : i;
    }

    // Products sold at least twice in the window: days their stock lasts at that pace.
    private static List<CoverageRow> Coverage(List<Line> lines, IReadOnlyList<Product> products, DateTime end, int days)
    {
        var windowStart = end.AddDays(-days);
        var sold = lines.Where(l => l.Date >= windowStart)
            .GroupBy(l => l.ProductId)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));

        return products
            .Where(p => sold.TryGetValue(p.Id, out var u) && u >= 2)
            .Select(p =>
            {
                var unitsSold = sold[p.Id];
                var daysLeft = Math.Max(0, p.Stock) / ((decimal)unitsSold / days);
                return new CoverageRow
                {
                    ProductId = p.Id,
                    Name = $"{p.Name.Trim()} {p.Description.Trim()}".Trim(),
                    Type = ProductClassifier.Classify(p.Name, p.Description, p.Category).Type,
                    UnitsInWindow = unitsSold,
                    Stock = p.Stock,
                    DaysLeft = daysLeft,
                    Status = p.Stock <= 0 ? CoverageStatus.OutOfStock
                        : daysLeft < LowCoverageDays ? CoverageStatus.Low
                        : CoverageStatus.Ok
                };
            })
            .OrderBy(c => c.Status)
            .ThenBy(c => c.DaysLeft)
            .ThenByDescending(c => c.UnitsInWindow)
            .ToList();
    }

    // Products with stock and no sale in the last N days (or never sold), valued at cost.
    private static List<DeadStockRow> DeadStock(List<Line> lines, IReadOnlyList<Product> products, DateTime end, int days)
    {
        var lastSale = lines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Max(l => l.Date));
        var limit = end.AddDays(-days);

        return products
            .Where(p => p.Stock > 0)
            .Select(p => (p, last: lastSale.TryGetValue(p.Id, out var d) ? d : (DateTime?)null))
            .Where(x => x.last == null || x.last < limit)
            .Select(x => new DeadStockRow
            {
                ProductId = x.p.Id,
                Name = $"{x.p.Name.Trim()} {x.p.Description.Trim()}".Trim(),
                Type = ProductClassifier.Classify(x.p.Name, x.p.Description, x.p.Category).Type,
                Stock = x.p.Stock,
                LastSale = x.last,
                ValueAtCost = x.p.Stock * x.p.PurchasePrice
            })
            .OrderByDescending(d => d.ValueAtCost)
            .ToList();
    }

    private static List<CustomerInsightRow> Customers(List<Sale> sales, List<Line> lines) =>
        sales.Where(s => s.CustomerId != null)
            .GroupBy(s => s.CustomerId!.Value)
            .Select(g =>
            {
                var dates = g.Select(s => s.Date).Order().ToList();
                var mine = lines.Where(l => l.CustomerId == g.Key).ToList();
                var lastDiaper = mine.Where(l => l.Traits.IsBabyDiaper && l.Traits.Size != null)
                    .OrderByDescending(l => l.Date).FirstOrDefault();
                return new CustomerInsightRow
                {
                    CustomerId = g.Key,
                    Name = g.First().Customer?.Name ?? $"Cliente #{g.Key}",
                    Purchases = dates.Count,
                    FirstPurchase = dates[0],
                    LastPurchase = dates[^1],
                    AverageDaysBetween = dates.Count < 2 ? null
                        : (decimal)(dates[^1] - dates[0]).TotalDays / (dates.Count - 1),
                    Types = string.Join(", ", mine.Select(l => l.Traits.Type).Distinct().Order()),
                    BabyStage = ProductClassifier.BabyStage(lastDiaper?.Traits.Size)
                };
            })
            .OrderByDescending(c => c.Purchases)
            .ThenByDescending(c => c.LastPurchase)
            .ToList();
}
