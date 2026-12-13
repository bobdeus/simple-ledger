namespace Ledger.Core.Import;

public sealed record ImportFileCount(string FileName, string Description, int Records);

public sealed record ImportPreview(string? CompanyName, IReadOnlyList<ImportFileCount> Files, IReadOnlyList<string> IgnoredFiles);

public sealed record ImportCounts
{
    public int Accounts { get; init; }
    public int Classes { get; init; }
    public int Customers { get; init; }
    public int Vendors { get; init; }
    public int Employees { get; init; }
    public int OtherNames { get; init; }

    /// <summary>Names used by transactions but missing from the name lists, created as kind Other.</summary>
    public int AutoCreatedNames { get; init; }

    public int AutoCreatedClasses { get; init; }
    public int AutoCreatedAccounts { get; init; }
    public int AutoCreatedPaymentMethods { get; init; }
    public int PaymentMethods { get; init; }
    public int Checks { get; init; }
    public int CardCharges { get; init; }
    public int CardCredits { get; init; }
    public int Deposits { get; init; }
    public int Lines { get; init; }
}

public sealed record AccountReconciliation(string AccountName, decimal ExportBalance, decimal OurBalance)
{
    public bool Matches => ExportBalance == OurBalance;
}

public sealed record ImportResult(ImportCounts Counts, IReadOnlyList<string> Warnings, IReadOnlyList<AccountReconciliation> Reconciliation)
{
    /// <summary>True when every account's balance equals the QuickBooks balance ("Everything matches QuickBooks").</summary>
    public bool AllBalancesMatch => Reconciliation.All(r => r.Matches);
}

public sealed record ImportOutcome(CompanyLedger Ledger, ImportResult Result);
