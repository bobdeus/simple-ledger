namespace Ledger.App.ViewModels;

public enum PeriodKind
{
    ThisMonth,
    LastMonth,
    ThisQuarter,
    ThisYear,
    LastYear,
    AllDates,
    Custom,
}

public sealed record PeriodOption(PeriodKind Kind, string Label)
{
    public override string ToString() => Label;
}

public static class Periods
{
    public static IReadOnlyList<PeriodOption> Options(bool includeQuarter) =>
    [
        new(PeriodKind.ThisMonth, "This month"),
        new(PeriodKind.LastMonth, "Last month"),
        .. includeQuarter ? [new PeriodOption(PeriodKind.ThisQuarter, "This quarter")] : Array.Empty<PeriodOption>(),
        new(PeriodKind.ThisYear, "This year"),
        new(PeriodKind.LastYear, "Last year"),
        new(PeriodKind.AllDates, "All dates"),
        new(PeriodKind.Custom, "Custom dates"),
    ];

    /// <summary>The date range for a period; null ends mean open-ended.</summary>
    public static (DateOnly? From, DateOnly? To) Resolve(PeriodKind kind, DateOnly today, DateOnly? customFrom, DateOnly? customTo)
    {
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var quarterStart = new DateOnly(today.Year, (today.Month - 1) / 3 * 3 + 1, 1);
        return kind switch
        {
            PeriodKind.ThisMonth => (monthStart, monthStart.AddMonths(1).AddDays(-1)),
            PeriodKind.LastMonth => (monthStart.AddMonths(-1), monthStart.AddDays(-1)),
            PeriodKind.ThisQuarter => (quarterStart, quarterStart.AddMonths(3).AddDays(-1)),
            PeriodKind.ThisYear => (new DateOnly(today.Year, 1, 1), new DateOnly(today.Year, 12, 31)),
            PeriodKind.LastYear => (new DateOnly(today.Year - 1, 1, 1), new DateOnly(today.Year - 1, 12, 31)),
            PeriodKind.Custom => (customFrom, customTo),
            _ => (null, null),
        };
    }

    /// <summary>A short name for the period, used in file names: "2025", "March 2026", "Q1 2026", "All dates".</summary>
    public static string FileLabel(DateOnly? from, DateOnly? to)
    {
        if (from is null && to is null)
        {
            return "All dates";
        }
        if (from is { } f && to is { } t)
        {
            if (f.Day == 1 && f.Month == 1 && t == new DateOnly(f.Year, 12, 31))
            {
                return f.Year.ToString();
            }
            if (f.Day == 1 && t == f.AddMonths(1).AddDays(-1))
            {
                return f.ToString("MMMM yyyy", Formatting.Culture);
            }
            if (f.Day == 1 && (f.Month - 1) % 3 == 0 && t == f.AddMonths(3).AddDays(-1))
            {
                return $"Q{(f.Month - 1) / 3 + 1} {f.Year}";
            }
            return $"{f:yyyy-MM-dd} to {t:yyyy-MM-dd}";
        }
        return from is { } start ? $"From {start:yyyy-MM-dd}" : $"Through {to:yyyy-MM-dd}";
    }

    public static DateOnly? ToDateOnly(DateTime? value) => value is { } v ? DateOnly.FromDateTime(v) : null;

    public static DateTime? ToDateTime(DateOnly? value) => value?.ToDateTime(TimeOnly.MinValue);
}
