namespace Ledger.Core.Model;

public sealed class Transaction
{
    public long Id { get; set; }
    public TransactionType Type { get; set; }
    public DateOnly? Date { get; set; }

    /// <summary>The bank account for checks and deposits; the credit card account for card charges and refunds.</summary>
    public long? AccountId { get; set; }

    /// <summary>The payee. Null for deposits, which carry the name on each line.</summary>
    public long? ContactId { get; set; }

    public string? Number { get; set; }
    public string? Memo { get; set; }

    /// <summary>Always the sum of the lines; recomputed on save.</summary>
    public decimal Total { get; internal set; }

    public DateTime CreatedAtUtc { get; internal set; }
    public DateTime ModifiedAtUtc { get; internal set; }
    public string? SourceTxnId { get; internal set; }

    public List<TransactionLine> Lines { get; set; } = [];
}

public sealed class TransactionLine
{
    public long Id { get; set; }
    public long? AccountId { get; set; }

    /// <summary>"Received from" on deposit lines.</summary>
    public long? ContactId { get; set; }

    public long? ClassId { get; set; }
    public decimal Amount { get; set; }
    public string? Memo { get; set; }

    /// <summary>"How they paid" on deposit lines.</summary>
    public long? PaymentMethodId { get; set; }
}

/// <summary>One row of the transaction register, flattened for display.</summary>
public sealed record RegisterRow(
    long Id,
    TransactionType Type,
    DateOnly Date,
    string? Number,
    string Name,
    string Account,
    string Class,
    string Memo,
    decimal Amount,
    decimal SignedAmount)
{
    public string TypeName => Type.DisplayName();
}

public sealed record TransactionFilter
{
    /// <summary>Null or empty means every type.</summary>
    public IReadOnlyCollection<TransactionType>? Types { get; init; }

    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }

    /// <summary>Matches names, memos, check number, account names, and an amount typed as text.</summary>
    public string? Text { get; init; }

    /// <summary>Transactions that touch this account, on the header or any line.</summary>
    public long? AccountId { get; init; }

    public long? ClassId { get; init; }

    /// <summary>Transactions paid to or received from this contact.</summary>
    public long? ContactId { get; init; }

    public int Limit { get; init; } = 500;
}

public sealed record SearchResult(IReadOnlyList<RegisterRow> Rows, int TotalCount)
{
    public bool IsTruncated => TotalCount > Rows.Count;
}

/// <summary>What to pre-fill when entering a new transaction for a contact, from their most recent one of that type.</summary>
public sealed record EntrySuggestion(long? AccountId, long? ClassId, decimal Amount, string? Memo);

public sealed record AccountBalance(long AccountId, string FullName, AccountType Type, int Depth, bool IsActive, decimal Balance);
