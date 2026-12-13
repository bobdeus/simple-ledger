using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.Core;
using Ledger.Core.Sync;

namespace Ledger.App.ViewModels;

public abstract partial class PageViewModel : ObservableObject
{
    public abstract string Title { get; }

    /// <summary>Re-reads everything from the company file.</summary>
    public abstract void Reload();
}

public sealed record NavItem(string Label, string Glyph, string AutomationId, PageViewModel Page);

/// <summary>The main window while a company is open: top bar, navigation rail and the current page.</summary>
public sealed partial class CompanyViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;

    public CompanyViewModel(ShellViewModel shell, CompanyLedger ledger, SyncResult? openingResult)
    {
        _shell = shell;
        Ledger = ledger;
        Context = new CompanyContext(ledger, shell.Services, OnDataChanged, OnSettingsChanged);
        SyncStatus = new SyncStatusViewModel(shell.Services, ledger);

        Home = new HomeViewModel(Context);
        Transactions = new TransactionsViewModel(Context);
        Names = new NamesViewModel(Context);
        Accounts = new AccountsViewModel(Context);
        Classes = new ClassesViewModel(Context);
        Reports = new ReportsViewModel(Context);
        Settings = new SettingsViewModel(Context, shell);
        NavItems =
        [
            new("Home", "", "NavHomeButton", Home),
            new("Transactions", "", "NavTransactionsButton", Transactions),
            new("Names", "", "NavNamesButton", Names),
            new("Accounts", "", "NavAccountsButton", Accounts),
            new("Classes", "", "NavClassesButton", Classes),
            new("Reports", "", "NavReportsButton", Reports),
            new("Settings", "", "NavSettingsButton", Settings),
        ];
        CompanyName = ledger.Name;
        SelectedNav = NavItems[0];

        if (openingResult is not null)
        {
            SyncStatus.Apply(openingResult);
        }
        SyncStatus.RefreshLocal();
        if (shell.Services.IsSyncConfigured)
        {
            shell.Services.RunInBackground(SyncStatus.RefreshFromCloudAsync, "Checking the cloud status");
        }
    }

    public CompanyLedger Ledger { get; }
    public CompanyContext Context { get; }
    public SyncStatusViewModel SyncStatus { get; }

    public HomeViewModel Home { get; }
    public TransactionsViewModel Transactions { get; }
    public NamesViewModel Names { get; }
    public AccountsViewModel Accounts { get; }
    public ClassesViewModel Classes { get; }
    public ReportsViewModel Reports { get; }
    public SettingsViewModel Settings { get; }

    public IReadOnlyList<NavItem> NavItems { get; }

    [ObservableProperty]
    public partial NavItem SelectedNav { get; set; }

    [ObservableProperty]
    public partial PageViewModel? CurrentPage { get; private set; }

    [ObservableProperty]
    public partial string CompanyName { get; private set; } = "";

    /// <summary>The sentence describing the last "Sync now".</summary>
    [ObservableProperty]
    public partial string? SyncResultText { get; private set; }

    /// <summary>Set when the last "Sync now" failed for a real reason, offering "Email this report".</summary>
    [ObservableProperty]
    public partial FailureReport? SyncFailure { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SyncNowCommand))]
    public partial bool IsSyncing { get; private set; }

    partial void OnSelectedNavChanged(NavItem value)
    {
        _shell.Services.Trail.ScreenShown(value.Label);
        value.Page.Reload();
        CurrentPage = value.Page;
    }

    public void Navigate(PageViewModel page) => SelectedNav = NavItems.First(n => n.Page == page);

    [RelayCommand]
    private void ShowPage(NavItem item) => SelectedNav = item;

    [RelayCommand]
    private Task SwitchCompanyAsync() => _shell.SwitchCompanyAsync();

    [RelayCommand(CanExecute = nameof(CanSyncNow))]
    private async Task SyncNowAsync()
    {
        IsSyncing = true;
        SyncResultText = "Syncing…";
        SyncFailure = null;
        try
        {
            var result = await _shell.Sync.SyncAsync(Ledger);
            SyncResultText = result switch
            {
                SyncResult.Conflict => "Nothing was changed. You can sync again when you're ready.",
                // The usual way to get here: settings typed on the Settings page but not saved yet.
                SyncResult.NotConfigured when Settings.Sync.HasUnsavedChanges =>
                    "The sync settings you typed haven't been saved yet. Please press Save under Cloud backup and sync in Settings, then try again.",
                _ => result.Message,
            };
            if (result is SyncResult.Failed failed)
            {
                SyncFailure = _shell.Services.Failure("Sync failed", failed.Reason, failed.Error, "Sync now");
            }
            SyncStatus.Apply(result);
            if (result is SyncResult.Downloaded)
            {
                ReloadAll();
            }
            if (result is SyncResult.UpToDate)
            {
                await SyncStatus.RefreshFromCloudAsync();
            }
        }
        finally
        {
            IsSyncing = false;
        }
    }

    private bool CanSyncNow() => !IsSyncing;

    /// <summary>After a download replaces the file, every screen must show the new data.</summary>
    private void ReloadAll()
    {
        CompanyName = Ledger.Name;
        CurrentPage?.Reload();
        _shell.NotifyTitleChanged();
    }

    private void OnDataChanged()
    {
        CompanyName = Ledger.Name;
        _shell.NotifyTitleChanged();
        SyncStatus.RefreshLocal();
        SyncResultText = null;
        SyncFailure = null;
        CurrentPage?.Reload();
    }

    private void OnSettingsChanged()
    {
        SyncStatus.RefreshLocal();
        SyncResultText = null;
        SyncFailure = null;
        if (_shell.Services.IsSyncConfigured)
        {
            _shell.Services.RunInBackground(SyncStatus.RefreshFromCloudAsync, "Checking the cloud status");
        }
    }
}
