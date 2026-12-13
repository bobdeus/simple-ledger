using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.Core.Model;
using Ledger.Core.Transactions;

namespace Ledger.App.ViewModels;

/// <summary>
/// One Home balance card. A class, not a record: after a refresh with unchanged figures, value-equal items make WPF reuse
/// the old item's automation peer, whose container is gone, and the card drops out of the automation tree.
/// </summary>
public sealed class BalanceCard(string accountName, string caption, string amountText, decimal amount, string automationId)
{
    public string AccountName { get; } = accountName;
    public string Caption { get; } = caption;
    public string AmountText { get; } = amountText;
    public decimal Amount { get; } = amount;
    public string AutomationId { get; } = automationId;
}

public sealed record PeriodSummary(string Title, string IncomeText, string ExpensesText, string NetText, bool IsNetPositive, decimal Income, decimal Expenses, decimal Net);

public sealed partial class HomeViewModel(CompanyContext context) : PageViewModel
{
    public override string Title => "Home";

    public ObservableCollection<BalanceCard> BankCards { get; } = [];
    public ObservableCollection<BalanceCard> CardCards { get; } = [];
    public ObservableCollection<TransactionRowViewModel> Recent { get; } = [];

    [ObservableProperty]
    public partial PeriodSummary? ThisMonth { get; private set; }

    [ObservableProperty]
    public partial PeriodSummary? ThisYear { get; private set; }

    [ObservableProperty]
    public partial bool HasRecent { get; private set; }

    public override void Reload()
    {
        var ledger = context.Ledger;
        var balances = ledger.GetAccountBalances().Where(b => b.IsActive || b.Balance != 0).ToList();
        // Automation ids come from here rather than from the item containers, so they exist as soon as the cards do.
        Fill(BankCards, balances.Where(b => b.Type == AccountType.Bank)
            .Select((b, i) => new BalanceCard(b.FullName, "In the bank", Formatting.Money(b.Balance), b.Balance, $"HomeBankBalance{i}")));
        Fill(CardCards, balances.Where(b => b.Type == AccountType.CreditCard)
            .Select((b, i) => new BalanceCard(b.FullName, "Owed on the card", Formatting.Money(b.Balance), b.Balance, $"HomeCardBalance{i}")));

        var today = DateOnly.FromDateTime(DateTime.Today);
        ThisMonth = Summarize("This month", Periods.Resolve(PeriodKind.ThisMonth, today, null, null));
        ThisYear = Summarize("This year", Periods.Resolve(PeriodKind.ThisYear, today, null, null));

        Fill(Recent, ledger.Transactions.Search(new TransactionFilter { Limit = 10 }).Rows
            .Select((r, i) => new TransactionRowViewModel(r) { AutomationId = $"HomeRecentItem{i}" }));
        HasRecent = Recent.Count > 0;
    }

    [RelayCommand]
    private void WriteCheck() => context.NewTransaction(TransactionType.Check);

    [RelayCommand]
    private void RecordDeposit() => context.NewTransaction(TransactionType.Deposit);

    [RelayCommand]
    private void EnterCardCharge() => context.NewTransaction(TransactionType.CardCharge);

    [RelayCommand]
    private void EnterCardRefund() => context.NewTransaction(TransactionType.CardCredit);

    [RelayCommand]
    private void OpenRecent(TransactionRowViewModel? row)
    {
        if (row is not null)
        {
            context.EditTransaction(row.Id);
        }
    }

    private PeriodSummary Summarize(string title, (DateOnly? From, DateOnly? To) range)
    {
        var pnl = context.Ledger.Reports.GetProfitAndLoss(range.From, range.To);
        return new PeriodSummary(title, Formatting.Money(pnl.TotalIncome), Formatting.Money(pnl.TotalExpenses), Formatting.Money(pnl.NetIncome),
            pnl.NetIncome >= 0, pnl.TotalIncome, pnl.TotalExpenses, pnl.NetIncome);
    }

    internal static void Fill<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}
