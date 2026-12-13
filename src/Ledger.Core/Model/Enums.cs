namespace Ledger.Core.Model;

/// <summary>The QuickBooks account types. Stored by name.</summary>
public enum AccountType
{
    Bank,
    AccountsReceivable,
    OtherCurrentAsset,
    FixedAsset,
    OtherAsset,
    AccountsPayable,
    CreditCard,
    OtherCurrentLiability,
    LongTermLiability,
    Equity,
    Income,
    CostOfGoodsSold,
    Expense,
    OtherIncome,
    OtherExpense,
    NonPosting,
}

public enum TransactionType
{
    Check,
    CardCharge,
    CardCredit,
    Deposit,
}

public enum ContactKind
{
    Customer,
    Vendor,
    Employee,
    Other,
}

public static class AccountTypeExtensions
{
    /// <summary>Debit-normal accounts show the posting sum as is; the others show it negated.</summary>
    public static bool IsDebitNormal(this AccountType type) => type is
        AccountType.Bank or AccountType.AccountsReceivable or AccountType.OtherCurrentAsset or
        AccountType.FixedAsset or AccountType.OtherAsset or AccountType.CostOfGoodsSold or
        AccountType.Expense or AccountType.OtherExpense;

    public static bool IsIncome(this AccountType type) => type is AccountType.Income or AccountType.OtherIncome;

    public static bool IsExpense(this AccountType type) =>
        type is AccountType.CostOfGoodsSold or AccountType.Expense or AccountType.OtherExpense;

    public static bool IsProfitAndLoss(this AccountType type) => type.IsIncome() || type.IsExpense();

    public static string DisplayName(this AccountType type) => type switch
    {
        AccountType.Bank => "Bank",
        AccountType.AccountsReceivable => "Accounts Receivable",
        AccountType.OtherCurrentAsset => "Other Current Asset",
        AccountType.FixedAsset => "Fixed Asset",
        AccountType.OtherAsset => "Other Asset",
        AccountType.AccountsPayable => "Accounts Payable",
        AccountType.CreditCard => "Credit Card",
        AccountType.OtherCurrentLiability => "Other Current Liability",
        AccountType.LongTermLiability => "Long Term Liability",
        AccountType.Equity => "Equity",
        AccountType.Income => "Income",
        AccountType.CostOfGoodsSold => "Cost of Goods Sold",
        AccountType.Expense => "Expense",
        AccountType.OtherIncome => "Other Income",
        AccountType.OtherExpense => "Other Expense",
        AccountType.NonPosting => "Non-Posting",
        _ => type.ToString(),
    };

    internal static decimal NaturalSign(this AccountType type, decimal postingSum) =>
        type.IsDebitNormal() ? postingSum : -postingSum;
}

public static class TransactionTypeExtensions
{
    public static string DisplayName(this TransactionType type) => type switch
    {
        TransactionType.Check => "Check",
        TransactionType.CardCharge => "Credit Card Charge",
        TransactionType.CardCredit => "Credit Card Refund",
        TransactionType.Deposit => "Deposit",
        _ => type.ToString(),
    };

    /// <summary>Money in is positive (deposits, card refunds); money out is negative (checks, card charges).</summary>
    public static decimal Signed(this TransactionType type, decimal amount) =>
        type is TransactionType.Deposit or TransactionType.CardCredit ? amount : -amount;

    /// <summary>The kind of account the header of this transaction type must use.</summary>
    public static AccountType HeaderAccountType(this TransactionType type) =>
        type is TransactionType.Check or TransactionType.Deposit ? AccountType.Bank : AccountType.CreditCard;

    public static bool RequiresPayee(this TransactionType type) => type != TransactionType.Deposit;
}
