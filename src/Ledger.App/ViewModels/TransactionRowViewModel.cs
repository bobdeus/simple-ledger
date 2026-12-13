using Ledger.Core.Model;

namespace Ledger.App.ViewModels;

/// <summary>A register row as shown in a grid or the recent-activity list.</summary>
public sealed class TransactionRowViewModel(RegisterRow row)
{
    public long Id => row.Id;

    /// <summary>Set where a row is shown as a list item that the automation tree must find by id.</summary>
    public string? AutomationId { get; init; }
    public TransactionType Type => row.Type;
    public string TypeName => Formatting.TypeName(row.Type);
    public DateOnly Date => row.Date;
    public string DateText => Formatting.Date(row.Date);
    public string Number => row.Number ?? "";
    public string Name => row.Name;
    public string Account => row.Account;
    public string Class => row.Class;
    public string Memo => row.Memo;

    public decimal? MoneyInValue => row.SignedAmount >= 0 ? row.Amount : null;
    public decimal? MoneyOutValue => row.SignedAmount < 0 ? row.Amount : null;
    public string MoneyIn => MoneyInValue is { } amount ? Formatting.Money(amount) : "";
    public string MoneyOut => MoneyOutValue is { } amount ? Formatting.Money(amount) : "";

    /// <summary>"+$500.00" or "-$45.00", for the compact recent-activity list.</summary>
    public string SignedText => row.SignedAmount >= 0 ? "+" + Formatting.Money(row.Amount) : "-" + Formatting.Money(row.Amount);

    public bool IsMoneyIn => row.SignedAmount >= 0;

    /// <summary>"the check to City Waste Services for $45.00 dated March 3, 2026".</summary>
    public string Description => Describe(row.Type, row.Name, row.Amount, row.Date);

    public static string Describe(TransactionType type, string? name, decimal amount, DateOnly date)
    {
        var who = string.IsNullOrWhiteSpace(name) || name == "Multiple" ? "" : name;
        var party = type switch
        {
            TransactionType.Check => who.Length > 0 ? $"the check to {who}" : "the check",
            TransactionType.Deposit => who.Length > 0 ? $"the deposit from {who}" : "the deposit",
            TransactionType.CardCharge => who.Length > 0 ? $"the card charge from {who}" : "the card charge",
            _ => who.Length > 0 ? $"the card refund from {who}" : "the card refund",
        };
        return $"{party} for {Formatting.Money(amount)} dated {Formatting.LongDate(date)}";
    }
}
