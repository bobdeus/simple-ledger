using Dapper;
using Ledger.Core.Data;
using Ledger.Core.Lists;
using Ledger.Core.Model;
using Microsoft.Data.Sqlite;

namespace Ledger.Core.Reports;

/// <summary>Reports, all read from the posting view.</summary>
public sealed class ReportService
{
    private const string NoClass = "(No class)";

    private static readonly (AccountType Type, string Title, string TotalTitle)[] Sections =
    [
        (AccountType.Income, "Income", "Total Income"),
        (AccountType.CostOfGoodsSold, "Cost of Goods Sold", "Total Cost of Goods Sold"),
        (AccountType.Expense, "Expenses", "Total Expenses"),
        (AccountType.OtherIncome, "Other Income", "Total Other Income"),
        (AccountType.OtherExpense, "Other Expenses", "Total Other Expenses"),
    ];

    private readonly CompanyLedger _ledger;

    internal ReportService(CompanyLedger ledger) => _ledger = ledger;

    /// <param name="classId">Null means all classes.</param>
    public ProfitAndLoss GetProfitAndLoss(DateOnly? from, DateOnly? to, long? classId = null) => _ledger.Database.Read(c =>
    {
        var accounts = AccountList.Load(c);
        var className = classId is { } id ? ClassList.Load(c).FirstOrDefault(x => x.Id == id)?.FullName : null;
        var sums = SumByAccount(c, from, to, classId);

        // Income-type amounts are the negated posting sum; expense types the posting sum.
        var amounts = accounts
            .Where(a => a.Type.IsProfitAndLoss())
            .ToDictionary(a => a.Id, a => a.Type.NaturalSign(Money.FromCents(sums.GetValueOrDefault(a.Id))));

        var rows = new List<PnlRow>();
        var totals = new Dictionary<AccountType, decimal>();
        foreach (var (type, title, totalTitle) in Sections)
        {
            var sectionAccounts = accounts.Where(a => a.Type == type).ToList();
            var builder = new SectionBuilder(sectionAccounts, amounts);
            var sectionRows = new List<PnlRow>();
            var total = builder.Emit(sectionRows);
            totals[type] = total;
            if (sectionRows.Count == 0)
            {
                continue;
            }

            rows.Add(new PnlRow(title, null, 0, PnlRowKind.SectionHeader));
            rows.AddRange(sectionRows);
            rows.Add(new PnlRow(totalTitle, total, 0, PnlRowKind.SectionTotal));

            if (type == AccountType.CostOfGoodsSold)
            {
                rows.Add(new PnlRow("Gross Profit", totals[AccountType.Income] - total, 0, PnlRowKind.GrandTotal));
            }
        }

        var ordinary = totals[AccountType.Income] - totals[AccountType.CostOfGoodsSold] - totals[AccountType.Expense];
        var other = totals[AccountType.OtherIncome] - totals[AccountType.OtherExpense];
        var otherIndex = rows.FindIndex(r => r.Kind == PnlRowKind.SectionHeader && r.Label is "Other Income" or "Other Expenses");
        if (otherIndex > 0)
        {
            rows.Insert(otherIndex, new PnlRow("Net Ordinary Income", ordinary, 0, PnlRowKind.GrandTotal));
        }

        var totalIncome = totals[AccountType.Income] + totals[AccountType.OtherIncome];
        var totalExpenses = totals[AccountType.CostOfGoodsSold] + totals[AccountType.Expense] + totals[AccountType.OtherExpense];
        var net = ordinary + other;
        rows.Add(new PnlRow("Net Income", net, 0, PnlRowKind.NetIncome));

        var companyName = CompanyDatabase.GetMeta(c, MetaKeys.CompanyName) ?? "";
        return new ProfitAndLoss(companyName, from, to, classId, className, rows, totalIncome, totalExpenses, net);
    });

    /// <summary>Income, expenses and net per calendar month; months without activity are included as zeros.</summary>
    public IReadOnlyList<MonthlyTotal> GetMonthlyTotals(DateOnly? from, DateOnly? to, long? classId = null) => _ledger.Database.Read(c =>
    {
        var range = DataRange(c);
        if (range is null && (from is null || to is null))
        {
            return [];
        }
        var first = from ?? range!.First;
        var last = to ?? range!.Last;

        var (where, args) = Filter(first, last, classId);
        var sums = c.Query<(string Month, string Type, long Cents)>(
                $"""
                 SELECT substr(p.date, 1, 7), a.type, SUM(p.amount_cents)
                 FROM posting p JOIN account a ON a.id = p.account_id
                 WHERE {where}
                 GROUP BY substr(p.date, 1, 7), a.type
                 """, args)
            .Select(r => (r.Month, Type: Enum.Parse<AccountType>(r.Type), r.Cents))
            .Where(r => r.Type.IsProfitAndLoss())
            .ToList();

        var result = new List<MonthlyTotal>();
        for (var month = new DateOnly(first.Year, first.Month, 1); month <= last; month = month.AddMonths(1))
        {
            var key = month.ToString("yyyy-MM");
            var inMonth = sums.Where(s => s.Month == key).ToList();
            result.Add(new MonthlyTotal(month.Year, month.Month,
                inMonth.Where(s => s.Type.IsIncome()).Sum(s => -Money.FromCents(s.Cents)),
                inMonth.Where(s => s.Type.IsExpense()).Sum(s => Money.FromCents(s.Cents))));
        }
        return result;
    });

    /// <summary>Expense totals rolled up to top-level accounts, largest first.</summary>
    public IReadOnlyList<AccountTotal> GetExpensesByAccount(DateOnly? from, DateOnly? to, long? classId = null) => _ledger.Database.Read(c =>
    {
        var accounts = AccountList.Load(c).ToDictionary(a => a.Id);
        var sums = SumByAccount(c, from, to, classId);

        Account TopLevel(Account account)
        {
            var current = account;
            var guard = 0;
            while (current.ParentId is { } parentId && accounts.TryGetValue(parentId, out var parent) && guard++ < accounts.Count)
            {
                current = parent;
            }
            return current;
        }

        return sums
            .Where(s => accounts.TryGetValue(s.Key, out var a) && a.Type.IsExpense())
            .GroupBy(s => TopLevel(accounts[s.Key]))
            .Select(g => new AccountTotal(g.Key.Id, g.Key.Name, Money.FromCents(g.Sum(s => s.Value))))
            .Where(t => t.Amount != 0)
            .OrderByDescending(t => t.Amount)
            .ToList();
    });

    /// <summary>Income, expenses and net per class, with a "(No class)" bucket.</summary>
    public IReadOnlyList<ClassNet> GetNetByClass(DateOnly? from, DateOnly? to) => _ledger.Database.Read(c =>
    {
        var classes = ClassList.Load(c).ToDictionary(x => x.Id, x => x.FullName);
        var (where, args) = Filter(from, to, null);
        var rows = c.Query<(long? ClassId, string Type, long Cents)>(
                $"""
                 SELECT p.class_id, a.type, SUM(p.amount_cents)
                 FROM posting p JOIN account a ON a.id = p.account_id
                 WHERE {where}
                 GROUP BY p.class_id, a.type
                 """, args)
            .Select(r => (r.ClassId, Type: Enum.Parse<AccountType>(r.Type), r.Cents))
            .Where(r => r.Type.IsProfitAndLoss())
            .ToList();

        return rows
            .GroupBy(r => r.ClassId)
            .Select(g => new ClassNet(
                g.Key,
                g.Key is { } id ? classes.GetValueOrDefault(id, "") : NoClass,
                g.Where(r => r.Type.IsIncome()).Sum(r => -Money.FromCents(r.Cents)),
                g.Where(r => r.Type.IsExpense()).Sum(r => Money.FromCents(r.Cents))))
            .Where(x => x.Income != 0 || x.Expenses != 0)
            .OrderBy(x => x.ClassId is null)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    });

    /// <summary>The first and last transaction dates, or null when there are no transactions.</summary>
    public DateRange? GetDataDateRange() => _ledger.Database.Read(DataRange);

    private static DateRange? DataRange(SqliteConnection c)
    {
        var (first, last) = c.QuerySingle<(string? First, string? Last)>("SELECT MIN(date), MAX(date) FROM txn");
        return first is null || last is null ? null : new DateRange(DbText.ToDate(first), DbText.ToDate(last));
    }

    private static Dictionary<long, long> SumByAccount(SqliteConnection c, DateOnly? from, DateOnly? to, long? classId)
    {
        var (where, args) = Filter(from, to, classId);
        return c.Query<(long AccountId, long Cents)>($"SELECT p.account_id, SUM(p.amount_cents) FROM posting p WHERE {where} GROUP BY p.account_id", args)
            .ToDictionary(r => r.AccountId, r => r.Cents);
    }

    private static (string Where, object Args) Filter(DateOnly? from, DateOnly? to, long? classId) =>
        ("(@from IS NULL OR p.date >= @from) AND (@to IS NULL OR p.date <= @to) AND (@classId IS NULL OR p.class_id = @classId)",
            new
            {
                from = from is { } f ? DbText.Date(f) : null,
                to = to is { } t ? DbText.Date(t) : null,
                classId,
            });

    /// <summary>Emits one section's account rows: parents with active sub-accounts get a header, their children, and a total.</summary>
    private sealed class SectionBuilder(List<Account> accounts, Dictionary<long, decimal> amounts)
    {
        private readonly HashSet<long> _ids = accounts.Select(a => a.Id).ToHashSet();
        private readonly ILookup<long, Account> _children = accounts
            .Where(a => a.ParentId is { } p && accounts.Any(x => x.Id == p))
            .ToLookup(a => a.ParentId!.Value);

        public decimal Emit(List<PnlRow> rows)
        {
            var roots = accounts.Where(a => a.ParentId is not { } p || !_ids.Contains(p))
                .OrderBy(a => a.FullName, StringComparer.CurrentCultureIgnoreCase);
            return roots.Where(HasActivity).Sum(a => Emit(a, 1, a.FullName, rows));
        }

        private decimal Own(Account a) => amounts.GetValueOrDefault(a.Id);

        private bool HasActivity(Account a) => Own(a) != 0 || _children[a.Id].Any(HasActivity);

        private decimal Emit(Account account, int indent, string label, List<PnlRow> rows)
        {
            var kids = _children[account.Id].Where(HasActivity).OrderBy(k => k.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var own = Own(account);
            if (kids.Count == 0)
            {
                rows.Add(new PnlRow(label, own, indent, PnlRowKind.Account, account.Id));
                return own;
            }

            rows.Add(new PnlRow(label, null, indent, PnlRowKind.Account, account.Id));
            var total = own + kids.Sum(k => Emit(k, indent + 1, k.Name, rows));
            if (own != 0)
            {
                // QuickBooks shows a parent's own postings as "<Parent> - Other" beneath its sub-accounts.
                rows.Add(new PnlRow($"{account.Name} - Other", own, indent + 1, PnlRowKind.Account, account.Id));
            }
            rows.Add(new PnlRow($"Total {label}", total, indent, PnlRowKind.Subtotal, account.Id));
            return total;
        }
    }
}
