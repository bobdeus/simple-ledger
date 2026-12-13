using Dapper;
using Ledger.Core.Data;
using Ledger.Core.Lists;
using Ledger.Core.Model;
using Ledger.Core.Reports;
using Ledger.Core.Transactions;

namespace Ledger.Core;

/// <summary>One open company. Holds no database handle: each call opens and closes its own connection.</summary>
public sealed class CompanyLedger
{
    internal CompanyLedger(string filePath, string companyId)
    {
        Database = new CompanyDatabase(filePath);
        Id = companyId;
        Accounts = new AccountList(Database);
        Classes = new ClassList(Database);
        Contacts = new ContactList(Database);
        PaymentMethods = new PaymentMethodList(Database);
        Transactions = new TransactionBook(Database);
        Reports = new ReportService(this);
    }

    internal CompanyDatabase Database { get; }

    public string Id { get; }
    public string FilePath => Database.FilePath;

    public string Name => Database.GetMeta(MetaKeys.CompanyName) ?? "";

    /// <summary>Increases on every data change.</summary>
    public long Revision => long.Parse(Database.GetMeta(MetaKeys.Revision) ?? "0");

    /// <summary>Changed since the last sync.</summary>
    public bool IsDirty => Database.GetMeta(MetaKeys.Dirty) == "1";

    public DateTime? LastModifiedUtc =>
        Database.GetMeta(MetaKeys.LastModifiedAt) is { Length: > 0 } text ? DbText.ToTimestamp(text) : null;

    public AccountList Accounts { get; }
    public ClassList Classes { get; }
    public ContactList Contacts { get; }
    public PaymentMethodList PaymentMethods { get; }
    public TransactionBook Transactions { get; }
    public ReportService Reports { get; }

    /// <summary>Counts and sizes that describe the company without revealing any of its contents, for error reports.</summary>
    public CompanyDiagnostics GetDiagnostics() => Database.Read(c => new CompanyDiagnostics(
        c.ExecuteScalar<int>("SELECT COUNT(*) FROM account"),
        c.ExecuteScalar<int>("SELECT COUNT(*) FROM contact"),
        c.ExecuteScalar<int>("SELECT COUNT(*) FROM class"),
        c.ExecuteScalar<int>("SELECT COUNT(*) FROM txn"),
        c.ExecuteScalar<int>("SELECT COUNT(*) FROM txn_line"),
        int.TryParse(CompanyDatabase.GetMeta(c, MetaKeys.SchemaVersion), out var version) ? version : 0,
        Schema.CurrentVersion,
        new FileInfo(FilePath).Length,
        long.TryParse(CompanyDatabase.GetMeta(c, MetaKeys.Revision), out var revision) ? revision : 0,
        CompanyDatabase.GetMeta(c, MetaKeys.Dirty) == "1"));

    public void Rename(string newName)
    {
        var name = ListRules.RequireName(newName, "company");
        Database.Write((c, tx) => CompanyDatabase.SetMeta(c, MetaKeys.CompanyName, name, tx));
    }

    /// <summary>The natural balance of every account (debit-normal types as is, the others negated), optionally as of a date.</summary>
    public IReadOnlyList<AccountBalance> GetAccountBalances(DateOnly? asOf = null) => Database.Read(c =>
    {
        var sums = c.Query<(long AccountId, long Cents)>(
                "SELECT account_id, SUM(amount_cents) FROM posting WHERE @asOf IS NULL OR date <= @asOf GROUP BY account_id",
                new { asOf = asOf is { } d ? DbText.Date(d) : null })
            .ToDictionary(r => r.AccountId, r => r.Cents);
        return AccountList.Load(c)
            .Select(a => new AccountBalance(a.Id, a.FullName, a.Type, a.Depth, a.IsActive,
                a.Type.NaturalSign(Money.FromCents(sums.GetValueOrDefault(a.Id)))))
            .ToList();
    });
}

public sealed record CompanyDiagnostics(int Accounts, int Names, int Classes, int Transactions, int TransactionLines,
    int SchemaVersion, int AppSchemaVersion, long FileBytes, long Revision, bool HasUnsyncedChanges);
