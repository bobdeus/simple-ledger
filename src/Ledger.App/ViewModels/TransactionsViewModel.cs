using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.Core;
using Ledger.Core.Model;
using Ledger.Core.Transactions;

namespace Ledger.App.ViewModels;

public sealed partial class TransactionsViewModel : PageViewModel
{

    private readonly CompanyContext _context;
    private CancellationTokenSource? _debounce;
    private bool _initialized;
    private bool _suspendRefresh;

    public TransactionsViewModel(CompanyContext context)
    {
        _context = context;
        TypeOptions =
        [
            new("All types", null),
            new("Checks", TransactionType.Check),
            new("Deposits", TransactionType.Deposit),
            new("Card charges", TransactionType.CardCharge),
            new("Card refunds", TransactionType.CardCredit),
        ];
        PeriodOptions = Periods.Options(includeQuarter: false);
        SelectedType = TypeOptions[0];
        SelectedPeriod = PeriodOptions.First(p => p.Kind == PeriodKind.ThisYear);
    }

    public override string Title => "Transactions";

    public IReadOnlyList<Option<TransactionType?>> TypeOptions { get; }
    public IReadOnlyList<PeriodOption> PeriodOptions { get; }

    [ObservableProperty]
    public partial IReadOnlyList<Option<long?>> AccountOptions { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<Option<long?>> ClassOptions { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<Option<long?>> NameOptions { get; private set; } = [];

    /// <summary>Every matching row: the grid virtualises, and sorting must see all of them, not a page.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<TransactionRowViewModel> Rows { get; private set; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    public partial Option<TransactionType?> SelectedType { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomPeriod))]
    public partial PeriodOption SelectedPeriod { get; set; }

    [ObservableProperty]
    public partial DateTime? CustomFrom { get; set; }

    [ObservableProperty]
    public partial DateTime? CustomTo { get; set; }

    [ObservableProperty]
    public partial bool ShowMoreFilters { get; set; }

    [ObservableProperty]
    public partial Option<long?>? SelectedAccount { get; set; }

    [ObservableProperty]
    public partial Option<long?>? SelectedClass { get; set; }

    [ObservableProperty]
    public partial Option<long?>? SelectedName { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EditCommand), nameof(DeleteCommand))]
    public partial TransactionRowViewModel? SelectedRow { get; set; }

    [ObservableProperty]
    public partial int TotalCount { get; private set; }

    [ObservableProperty]
    public partial string ShowingText { get; private set; } = "";

    public bool IsCustomPeriod => SelectedPeriod.Kind == PeriodKind.Custom;

    public override void Reload()
    {
        if (!_initialized)
        {
            _initialized = true;
            ChooseDefaultPeriod();
        }
        LoadFilterOptions();
        Refresh();
    }

    /// <summary>Runs the search now with the current filters.</summary>
    public void Refresh()
    {
        var keep = SelectedRow?.Id;
        var result = _context.Ledger.Transactions.Search(BuildFilter(int.MaxValue));
        Rows = result.Rows.Select(r => new TransactionRowViewModel(r)).ToList();
        TotalCount = result.TotalCount;
        ShowingText = result.TotalCount switch
        {
            0 => "No transactions match",
            1 => "1 transaction",
            var n => $"{n:N0} transactions",
        };
        SelectedRow = Rows.FirstOrDefault(r => r.Id == keep);
    }

    public TransactionFilter BuildFilter(int limit)
    {
        var (from, to) = Periods.Resolve(SelectedPeriod.Kind, DateOnly.FromDateTime(DateTime.Today),
            Periods.ToDateOnly(CustomFrom), Periods.ToDateOnly(CustomTo));
        return new TransactionFilter
        {
            Text = SearchText,
            Types = SelectedType.Value is { } type ? [type] : null,
            From = from,
            To = to,
            AccountId = SelectedAccount?.Value,
            ClassId = SelectedClass?.Value,
            ContactId = SelectedName?.Value,
            Limit = limit,
        };
    }

    partial void OnSearchTextChanged(string value) => _context.Services.RunInBackground(DebouncedRefreshAsync, "Searching transactions");
    partial void OnSelectedTypeChanged(Option<TransactionType?> value) => FiltersChanged();
    partial void OnSelectedPeriodChanged(PeriodOption value) => FiltersChanged();
    partial void OnCustomFromChanged(DateTime? value) => FiltersChanged();
    partial void OnCustomToChanged(DateTime? value) => FiltersChanged();
    partial void OnSelectedAccountChanged(Option<long?>? value) => FiltersChanged();
    partial void OnSelectedClassChanged(Option<long?>? value) => FiltersChanged();
    partial void OnSelectedNameChanged(Option<long?>? value) => FiltersChanged();

    [RelayCommand]
    private void New(TransactionType type) => _context.NewTransaction(type);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Edit()
    {
        if (SelectedRow is { } row)
        {
            _context.EditTransaction(row.Id);
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Delete()
    {
        if (SelectedRow is not { } row)
        {
            return;
        }
        var description = row.Description;
        if (!_context.Services.Confirm("Delete this entry?", $"Delete {description}? This can't be undone.", "Delete", dangerous: true))
        {
            return;
        }
        try
        {
            _context.Ledger.Transactions.Delete(row.Id);
        }
        catch (ValidationException ex)
        {
            _context.Services.Notify("Can't delete this", ex.Message, MessageTone.Warning);
        }
        _context.DataChanged();
    }

    private bool HasSelection() => SelectedRow is not null;

    private void FiltersChanged()
    {
        if (_suspendRefresh || !_initialized)
        {
            return;
        }
        Refresh();
    }

    private async Task DebouncedRefreshAsync()
    {
        _debounce?.Cancel();
        var cts = _debounce = new CancellationTokenSource();
        try
        {
            await Task.Delay(300, cts.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }
        FiltersChanged();
    }

    /// <summary>"This year", unless this year has no transactions yet, in which case "All dates".</summary>
    private void ChooseDefaultPeriod()
    {
        var (from, to) = Periods.Resolve(PeriodKind.ThisYear, DateOnly.FromDateTime(DateTime.Today), null, null);
        var thisYear = _context.Ledger.Transactions.Search(new TransactionFilter { From = from, To = to, Limit = 0 }).TotalCount;
        _suspendRefresh = true;
        SelectedPeriod = PeriodOptions.First(p => p.Kind == (thisYear > 0 ? PeriodKind.ThisYear : PeriodKind.AllDates));
        _suspendRefresh = false;
    }

    private void LoadFilterOptions()
    {
        var ledger = _context.Ledger;
        _suspendRefresh = true;
        var accountId = SelectedAccount?.Value;
        var classId = SelectedClass?.Value;
        var nameId = SelectedName?.Value;

        AccountOptions = [new("Any account", null), .. ledger.Accounts.List(includeInactive: true).Select(a => new Option<long?>(a.FullName, a.Id))];
        ClassOptions = [new("Any class", null), .. ledger.Classes.List(includeInactive: true).Select(c => new Option<long?>(c.FullName, c.Id))];
        NameOptions = [new("Any name", null), .. ledger.Contacts.List(includeInactive: true).Select(c => new Option<long?>(c.Name, c.Id))];

        SelectedAccount = AccountOptions.FirstOrDefault(o => o.Value == accountId) ?? AccountOptions[0];
        SelectedClass = ClassOptions.FirstOrDefault(o => o.Value == classId) ?? ClassOptions[0];
        SelectedName = NameOptions.FirstOrDefault(o => o.Value == nameId) ?? NameOptions[0];
        _suspendRefresh = false;
    }
}
