using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using panialera.Models;

namespace panialera.Services;

// The numbers sent to the AI: the Insights report, anonymized and trimmed.
//
// Privacy (owner's decision, 23/11/2026): customers travel as C1, C2... with no name, phone or
// id; costs and margins do go. Amounts are rounded to whole pesos and shares to percentages
// with one decimal, which is all the analysis needs and keeps the message short.
public static class AiPayload
{
    // Caps that keep the message bounded; the totals always cover everything.
    public const int MaxFamilies = 60;
    public const int MaxCoverage = 60;
    public const int MaxDeadStock = 40;
    public const int MaxCustomers = 40;
    public const int MaxZeroCost = 30;
    public const int MaxFollowUp = 30;

    private static readonly string[] Weekdays = ["lunes", "martes", "miércoles", "jueves", "viernes", "sábado", "domingo"];

    private static readonly JsonSerializerOptions Compact = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions Indented = new(Compact) { WriteIndented = true };

    // followUp: the recommendations of older analyses that the owner marked or commented on
    // (AiAnalysisService.FollowUpAsync), the latest news first.
    public static string Serialize(InsightsReport report, AiAnalysis? previous, DateTime now,
        IReadOnlyList<AiFollowUpItem>? followUp = null) =>
        JsonSerializer.Serialize(Build(report, previous, now, followUp), Compact);

    // For showing it on screen.
    public static string Pretty(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement, Indented);
        }
        catch (JsonException)
        {
            return json;
        }
    }

    public static object Build(InsightsReport r, AiAnalysis? previous, DateTime now,
        IReadOnlyList<AiFollowUpItem>? followUp = null)
    {
        var s = r.Summary;
        var coverageDays = Math.Max(1, r.CoverageDays);
        return new
        {
            generatedAt = Day(now),
            currency = "ARS",
            period = new { from = Day(r.From), to = Day(r.To), days = (int)(r.To - r.From).TotalDays + 1 },
            summary = new
            {
                sales = s.Sales,
                units = s.Units,
                revenue = Money(s.Revenue),
                profit = Money(s.Profit),
                marginPct = Pct(s.Margin),
                salesWithCustomerPct = Pct(s.CustomerShare),
                recurrentCustomers = s.RecurrentCustomers,
                deadStockValueAtCost = Money(s.DeadStockValue),
                deadStockProducts = s.DeadStockProducts,
                sellersOutOfStock = s.OutOfStockSellers,
                itemsWithZeroCost = s.ZeroCostItems
            },
            months = r.Months.Select(m => new
            {
                month = m.Month.ToString("yyyy-MM"),
                daysObserved = m.Days,
                sales = m.Sales,
                units = m.Units,
                babyDiaperUnits = m.BabyDiaperUnits,
                revenue = Money(m.Revenue),
                profit = Money(m.Profit),
                marginPct = Pct(m.Margin),
                mercadoPagoPct = Pct(m.MercadoPagoShare),
                salesWithCustomerPct = Pct(m.CustomerShare)
            }),
            byType = r.ByType.Select(Group),
            families = r.Families.Take(MaxFamilies).Select(f => new
            {
                family = f.Key,
                type = f.Detail,
                units = f.Units,
                revenue = Money(f.Revenue),
                profit = Money(f.Profit),
                marginPct = Pct(f.Margin),
                profitPerUnit = Money(f.ProfitPerUnit),
                profitSharePct = Pct(f.ProfitShare),
                unitSharePct = Pct(f.UnitShare),
                mercadoPagoPct = Pct(f.MercadoPagoShare)
            }),
            familiesNotShown = Math.Max(0, r.Families.Count - MaxFamilies),
            familyMonths = r.FamilyMonths.Select(f => new
            {
                family = f.Family,
                month = f.Month.ToString("yyyy-MM"),
                units = f.Units,
                revenue = Money(f.Revenue)
            }),
            typeMonths = r.TypeMonths.Select(t => new
            {
                type = t.Type,
                month = t.Month.ToString("yyyy-MM"),
                units = t.Units,
                revenue = Money(t.Revenue)
            }),
            babyDiaperSizes = r.BabySizes.Select(b => new
            {
                size = b.Key,
                babyStage = b.Detail,
                units = b.Units,
                unitSharePct = Pct(b.UnitShare),
                revenue = Money(b.Revenue),
                marginPct = Pct(b.Margin)
            }),
            partOfMonth = r.MonthMoments.Select(m => new
            {
                part = m.Label,
                days = m.Days,
                unitsPerDay = Round1(m.UnitsPerDay),
                babyDiaperUnitsPerDay = Round1(m.BabyDiaperUnitsPerDay),
                mercadoPagoPct = Pct(m.MercadoPagoShare)
            }),
            unitsByWeekday = Enumerable.Range(0, 7).ToDictionary(d => Weekdays[d], d => r.UnitsByWeekday[d]),
            salesByHour = Enumerable.Range(0, 24).Where(h => r.SalesByHour[h] > 0)
                .ToDictionary(h => $"{h:00}h", h => r.SalesByHour[h]),
            stockCoverage = new
            {
                windowDays = coverageDays,
                lowWhenDaysLeftUnder = InsightsService.LowCoverageDays,
                products = r.Coverage.Take(MaxCoverage).Select(c => new
                {
                    product = c.Name,
                    type = c.Type,
                    soldInWindow = c.UnitsInWindow,
                    unitsPerDay = Round1((decimal)c.UnitsInWindow / coverageDays),
                    stock = c.Stock,
                    daysLeft = Round1(c.DaysLeft),
                    status = c.Status switch
                    {
                        CoverageStatus.OutOfStock => "sin stock",
                        CoverageStatus.Low => "poco stock",
                        _ => "ok"
                    }
                }),
                productsNotShown = Math.Max(0, r.Coverage.Count - MaxCoverage)
            },
            deadStock = new
            {
                daysWithoutSales = r.DeadStockDays,
                products = r.DeadStock.Count,
                totalValueAtCost = Money(r.DeadStock.Sum(d => d.ValueAtCost)),
                byType = r.DeadStockByType.Select(t => new { type = t.Key, units = t.Units, valueAtCost = Money(t.Value) }),
                top = r.DeadStock.Take(MaxDeadStock).Select(d => new
                {
                    product = d.Name,
                    type = d.Type,
                    stock = d.Stock,
                    lastSale = d.LastSale is { } last ? Day(last) : "nunca",
                    valueAtCost = Money(d.ValueAtCost)
                })
            },
            customers = new
            {
                salesWithCustomerPct = Pct(s.CustomerShare),
                customersInPeriod = r.Customers.Count,
                recurrent = s.RecurrentCustomers,
                list = r.Customers.Take(MaxCustomers).Select((c, i) => new
                {
                    customer = $"C{i + 1}",
                    purchases = c.Purchases,
                    firstPurchase = Day(c.FirstPurchase),
                    lastPurchase = Day(c.LastPurchase),
                    daysSinceLastPurchase = (int)(r.To.Date - c.LastPurchase.Date).TotalDays,
                    averageDaysBetweenPurchases = c.AverageDaysBetween is { } avg ? Round1(avg) : (decimal?)null,
                    types = c.Types,
                    babyStage = c.BabyStage
                }),
                customersNotShown = Math.Max(0, r.Customers.Count - MaxCustomers)
            },
            dataQuality = new
            {
                productsSoldWithZeroCost = r.ZeroCostProducts.Take(MaxZeroCost),
                moreProductsWithZeroCost = Math.Max(0, r.ZeroCostProducts.Count - MaxZeroCost)
            },
            previousAnalysis = Previous(previous),
            ownerFollowUp = FollowUp(followUp)
        };
    }

    private static object Group(InsightGroupRow g) => new
    {
        type = g.Key,
        units = g.Units,
        revenue = Money(g.Revenue),
        profit = Money(g.Profit),
        marginPct = Pct(g.Margin),
        profitPerUnit = Money(g.ProfitPerUnit),
        profitSharePct = Pct(g.ProfitShare),
        unitSharePct = Pct(g.UnitShare),
        mercadoPagoPct = Pct(g.MercadoPagoShare)
    };

    // The last analysis with the owner's opinion and notes on it, so the AI does not repeat what
    // was already done or discarded and can say which trends hold.
    private static object? Previous(AiAnalysis? a) => a == null ? null : new
    {
        date = Day(a.StartedAt),
        period = new { from = Day(a.PeriodFrom), to = Day(a.PeriodTo) },
        summary = a.Summary,
        recommendations = a.Findings.Where(f => f.Kind == AiFindingKind.Recommendation).OrderBy(f => f.Position)
            .Select(f => new
            {
                category = f.Category,
                priority = f.Priority,
                title = f.Title,
                subject = f.Subject,
                ownerOpinion = Opinion(f.Feedback),
                ownerNotes = Notes(f)
            }),
        trends = a.Findings.Where(f => f.Kind == AiFindingKind.Trend).OrderBy(f => f.Position)
            .Select(f => new { subject = f.Subject, metric = f.Title, direction = f.Direction, confidence = f.Confidence })
    };

    // What happened with the recommendations of older analyses, in the owner's words: what
    // worked, what did not and why.
    private static object? FollowUp(IReadOnlyList<AiFollowUpItem>? items) => items is not { Count: > 0 } ? null : new
    {
        recommendations = items.Take(MaxFollowUp).Select(i => new
        {
            analysisDate = Day(i.AnalysisAt),
            category = i.Finding.Category,
            priority = i.Finding.Priority,
            title = i.Finding.Title,
            subject = i.Finding.Subject,
            action = i.Finding.Action,
            ownerOpinion = Opinion(i.Finding.Feedback),
            opinionDate = i.Finding.Feedback != AiFindingFeedback.None && i.Finding.FeedbackAt is { } at ? Day(at) : null,
            ownerNotes = Notes(i.Finding)
        }),
        recommendationsNotShown = Math.Max(0, items.Count - MaxFollowUp)
    };

    private static string Opinion(AiFindingFeedback feedback) => feedback switch
    {
        AiFindingFeedback.Useful => "Útil",
        AiFindingFeedback.NotUseful => "No sirve",
        AiFindingFeedback.Done => "Hecha",
        _ => "Sin opinión"
    };

    // The owner's notes, oldest first; null (left out) when there are none.
    private static object? Notes(AiFinding f) => f.Notes.Count == 0
        ? null
        : f.Notes.OrderBy(n => n.CreatedAt).Select(n => new { date = Day(n.CreatedAt), text = n.Text });

    private static string Day(DateTime d) => d.ToString("yyyy-MM-dd");
    private static decimal Money(decimal v) => Math.Round(v, 0, MidpointRounding.AwayFromZero);
    private static decimal Pct(decimal share) => Math.Round(share * 100, 1, MidpointRounding.AwayFromZero);
    private static decimal Round1(decimal v) => Math.Round(v, 1, MidpointRounding.AwayFromZero);
}
