namespace panialera.Models;

// Everything the Insights screen shows, computed by InsightsService from the sales, the
// products and their classification (ProductClassifier). No AI involved: plain numbers.
public sealed class InsightsReport
{
    public DateTime From { get; init; }
    public DateTime To { get; init; }
    public int DeadStockDays { get; init; }
    public int CoverageDays { get; init; }

    public InsightsSummary Summary { get; init; } = new();
    public List<InsightGroupRow> ByType { get; init; } = new();
    public List<InsightGroupRow> Families { get; init; } = new();
    public List<InsightGroupRow> BabySizes { get; init; } = new();
    public List<MonthMomentRow> MonthMoments { get; init; } = new();

    // Units sold per weekday (0 = Monday ... 6 = Sunday) and sales per hour (0..23).
    public int[] UnitsByWeekday { get; init; } = new int[7];
    public int[] SalesByHour { get; init; } = new int[24];

    // Month by month inside the range, and the units of the best-selling families per month.
    public List<InsightMonthRow> Months { get; init; } = new();
    public List<FamilyMonthRow> FamilyMonths { get; init; } = new();
    public List<TypeMonthRow> TypeMonths { get; init; } = new();

    public List<CoverageRow> Coverage { get; init; } = new();
    public List<DeadStockRow> DeadStock { get; init; } = new();
    public List<InsightGroupRow> DeadStockByType { get; init; } = new();
    public List<CustomerInsightRow> Customers { get; init; } = new();

    // Items sold with purchase price $0: their profit is not real (the cost was never loaded).
    public List<string> ZeroCostProducts { get; init; } = new();
}

public sealed class InsightsSummary
{
    public int Sales { get; init; }
    public int Units { get; init; }
    public decimal Revenue { get; init; }
    public decimal Profit { get; init; }
    public decimal Margin => Revenue == 0 ? 0 : Profit / Revenue;
    public int SalesWithCustomer { get; init; }
    public decimal CustomerShare => Sales == 0 ? 0 : (decimal)SalesWithCustomer / Sales;
    public int RecurrentCustomers { get; init; }
    public decimal DeadStockValue { get; init; }
    public int DeadStockProducts { get; init; }
    public int OutOfStockSellers { get; init; }
    public int ZeroCostItems { get; init; }
}

// A group of sold items (by type, family or size). Revenue is after the sale's discount,
// shared among its items by their weight in the subtotal.
public sealed class InsightGroupRow
{
    public string Key { get; init; } = string.Empty;
    public string? Detail { get; init; }
    public int Units { get; init; }
    public decimal Revenue { get; init; }
    public decimal Profit { get; init; }
    public decimal Margin => Revenue == 0 ? 0 : Profit / Revenue;
    public decimal ProfitPerUnit => Units == 0 ? 0 : Profit / Units;
    public decimal ProfitShare { get; init; }
    public decimal UnitShare { get; init; }
    public decimal MercadoPagoShare { get; init; }
    public decimal Value { get; init; }
}

// Part of the month. Units per calendar day observed, so incomplete months do not bias it.
public sealed class MonthMomentRow
{
    public string Label { get; init; } = string.Empty;
    public int Days { get; init; }
    public decimal UnitsPerDay { get; init; }
    public decimal BabyDiaperUnitsPerDay { get; init; }
    public decimal MercadoPagoShare { get; init; }
}

// A calendar month inside the range. Days = days of that month inside the range, so a partial
// month (the current one, or the first one) is not compared as if it were complete.
public sealed class InsightMonthRow
{
    public DateTime Month { get; init; }
    public int Days { get; init; }
    public int Sales { get; init; }
    public int Units { get; init; }
    public int BabyDiaperUnits { get; init; }
    public decimal Revenue { get; init; }
    public decimal Profit { get; init; }
    public decimal Margin => Revenue == 0 ? 0 : Profit / Revenue;
    public decimal MercadoPagoShare { get; init; }
    public decimal CustomerShare { get; init; }
}

public sealed class FamilyMonthRow
{
    public string Family { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public DateTime Month { get; init; }
    public int Units { get; init; }
    public decimal Revenue { get; init; }
}

public sealed class TypeMonthRow
{
    public string Type { get; init; } = string.Empty;
    public DateTime Month { get; init; }
    public int Units { get; init; }
    public decimal Revenue { get; init; }
}

public enum CoverageStatus { OutOfStock, Low, Ok }

// A product that sells: how many days its current stock lasts at the recent pace.
public sealed class CoverageRow
{
    public int ProductId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public int UnitsInWindow { get; init; }
    public int Stock { get; init; }
    public decimal DaysLeft { get; init; }
    public CoverageStatus Status { get; init; }
}

// Stock that does not move: units in stock and no sale in the last N days.
public sealed class DeadStockRow
{
    public int ProductId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public int Stock { get; init; }
    public DateTime? LastSale { get; init; }
    public decimal ValueAtCost { get; init; }
}

public sealed class CustomerInsightRow
{
    public int CustomerId { get; init; }
    public string Name { get; init; } = string.Empty;
    public int Purchases { get; init; }
    public DateTime FirstPurchase { get; init; }
    public DateTime LastPurchase { get; init; }
    public decimal? AverageDaysBetween { get; init; }
    public string Types { get; init; } = string.Empty;
    public string? BabyStage { get; init; }
}
