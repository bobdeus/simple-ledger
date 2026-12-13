using System.Globalization;
using Ledger.Core.Model;

namespace Ledger.App.ViewModels;

/// <summary>How money, dates and names are written on screen.</summary>
public static class Formatting
{
    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");

    public static string Money(decimal amount) => amount.ToString("$#,##0.00;-$#,##0.00;$0.00", Culture);

    /// <summary>Plain number for an amount box: 1,234.50.</summary>
    public static string AmountBox(decimal amount) => amount.ToString("#,##0.00", Culture);

    public static string Date(DateOnly date) => date.ToString("MMM d, yyyy", Culture);

    public static string LongDate(DateOnly date) => date.ToString("MMMM d, yyyy", Culture);

    /// <summary>"today at 3:04 PM", "yesterday at 9:12 AM", or "on March 3, 2026".</summary>
    public static string Friendly(DateTime when, DateTime? now = null)
    {
        var local = when.Kind == DateTimeKind.Utc ? when.ToLocalTime() : when;
        var today = (now ?? DateTime.Now).Date;
        var time = local.ToString("h:mm tt", Culture);
        if (local.Date == today)
        {
            return $"today at {time}";
        }
        if (local.Date == today.AddDays(-1))
        {
            return $"yesterday at {time}";
        }
        return $"on {local.ToString("MMMM d, yyyy", Culture)}";
    }

    /// <summary>Accepts 1234.5, 1,234.50, $12, -5 and (5.00). Blank is zero.</summary>
    public static bool TryParseAmount(string? text, out decimal amount)
    {
        var cleaned = (text ?? "").Trim().Replace("$", "").Replace(",", "").Replace(" ", "");
        if (cleaned.Length == 0)
        {
            amount = 0;
            return true;
        }
        var negative = false;
        if (cleaned.StartsWith('(') && cleaned.EndsWith(')'))
        {
            negative = true;
            cleaned = cleaned[1..^1];
        }
        if (decimal.TryParse(cleaned, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amount))
        {
            amount = Math.Round(negative ? -amount : amount, 2, MidpointRounding.AwayFromZero);
            return true;
        }
        return false;
    }

    public static string TypeName(TransactionType type) => type switch
    {
        TransactionType.Check => "Check",
        TransactionType.Deposit => "Deposit",
        TransactionType.CardCharge => "Card charge",
        TransactionType.CardCredit => "Card refund",
        _ => type.ToString(),
    };

    public static string KindName(ContactKind kind) => kind switch
    {
        ContactKind.Customer => "Customer",
        ContactKind.Vendor => "Vendor",
        ContactKind.Employee => "Employee",
        _ => "Other",
    };
}
