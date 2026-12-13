using System.Globalization;

namespace Ledger.Core.Reports;

public enum PnlRowKind
{
    SectionHeader,
    Account,
    Subtotal,
    SectionTotal,
    GrandTotal,
    NetIncome,
}

/// <summary>One printable row of a Profit &amp; Loss. Amount is null for header rows (sections, and parents with sub-accounts).</summary>
public sealed record PnlRow(string Label, decimal? Amount, int Indent, PnlRowKind Kind, long? AccountId = null);

public sealed record ProfitAndLoss(
    string CompanyName,
    DateOnly? From,
    DateOnly? To,
    long? ClassId,
    string? ClassName,
    IReadOnlyList<PnlRow> Rows,
    decimal TotalIncome,
    decimal TotalExpenses,
    decimal NetIncome)
{
    public string PeriodText => ReportText.Period(From, To);
}

public sealed record MonthlyTotal(int Year, int Month, decimal Income, decimal Expenses)
{
    public decimal Net => Income - Expenses;
    public string Label => new DateTime(Year, Month, 1).ToString("MMM yyyy", ReportText.Culture);
}

public sealed record AccountTotal(long AccountId, string Name, decimal Amount);

public sealed record ClassNet(long? ClassId, string Name, decimal Income, decimal Expenses)
{
    public decimal Net => Income - Expenses;
}

public sealed record DateRange(DateOnly First, DateOnly Last);

public static class ReportText
{
    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");

    /// <summary>"January 1, 2025 through December 31, 2025", or "All dates".</summary>
    public static string Period(DateOnly? from, DateOnly? to) => (from, to) switch
    {
        (null, null) => "All dates",
        ({ } f, null) => $"From {LongDate(f)}",
        (null, { } t) => $"Through {LongDate(t)}",
        ({ } f, { } t) => $"{LongDate(f)} through {LongDate(t)}",
    };

    public static string LongDate(DateOnly date) => date.ToString("MMMM d, yyyy", Culture);

    /// <summary>Thousands separators, two decimals, negatives in parentheses.</summary>
    public static string Amount(decimal amount) => amount.ToString("#,##0.00;(#,##0.00);0.00", Culture);
}
