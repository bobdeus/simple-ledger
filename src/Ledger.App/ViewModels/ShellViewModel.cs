using CommunityToolkit.Mvvm.ComponentModel;
using Ledger.App.Diagnostics;
using Ledger.Core;
using Ledger.Core.Sync;

namespace Ledger.App.ViewModels;

/// <summary>The root: shows either the company picker or the open company, and owns opening and closing companies.</summary>
/// <param name="args">The command line, handed on to the new version when it restarts after an update.</param>
public sealed partial class ShellViewModel(AppServices services, IReadOnlyList<string>? args = null) : ObservableObject
{
    private readonly SyncCoordinator _sync = new(services);
    private UpdateViewModel? _updates;

    public AppServices Services { get; } = services;

    /// <summary>The "new version" banner and update checks, shared by the window and Settings.</summary>
    public UpdateViewModel Updates => _updates ??= new UpdateViewModel(this, args ?? []);

    /// <summary>A <see cref="CompanyPickerViewModel"/> or a <see cref="CompanyViewModel"/>.</summary>
    [ObservableProperty]
    public partial ObservableObject? Current { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string? BusyText { get; private set; }

    public CompanyViewModel? Company => Current as CompanyViewModel;

    public string WindowTitle => Company is { } company ? $"{company.CompanyName} - Simple Ledger" : "Simple Ledger";

    /// <summary>Shown in the corner of the window on every screen.</summary>
    public string VersionText => "Version " + AppInfo.Version;

    partial void OnCurrentChanged(ObservableObject? value) => NotifyTitleChanged();

    internal void NotifyTitleChanged() => OnPropertyChanged(nameof(WindowTitle));

    /// <summary>Opens the last company if it still exists; otherwise shows the picker.</summary>
    public async Task StartAsync()
    {
        var last = Services.Store.LastOpenedCompanyId;
        if (last is not null && Services.Store.Exists(last))
        {
            await OpenCompanyAsync(last);
        }
        else
        {
            ShowPicker();
        }
    }

    public void ShowPicker()
    {
        Services.Trail.ScreenShown("Company list");
        Current = new CompanyPickerViewModel(this);
    }

    public async Task OpenCompanyAsync(string companyId)
    {
        if (Company is { } open)
        {
            if (open.Ledger.Id == companyId)
            {
                return;
            }
            await CloseCompanyAsync();
        }

        CompanyLedger ledger;
        Services.Trail.Action("Opening a company");
        try
        {
            ledger = Services.Store.Open(companyId);
        }
        catch (ValidationException ex)
        {
            Services.NotifyFailure("Can't open this company", ex.Message, ex.InnerException ?? ex, "Opening a company", MessageTone.Error);
            ShowPicker();
            return;
        }
        catch (Exception ex) when (FailureText.IsFileProblem(ex))
        {
            Services.NotifyFailure("Can't open this company", FailureText.ForCompanyFile(ex)!, ex, "Opening a company", MessageTone.Error);
            ShowPicker();
            return;
        }
        Services.CurrentLedger = ledger;
        if (Services.Store.LastOpenWarning is { } warning)
        {
            Services.NotifyFailure("Please note", warning.Message, warning.Error, "Opening a company", MessageTone.Information);
        }
        try
        {
            Services.Store.LastOpenedCompanyId = companyId;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only costs reopening this company by hand next time; the user is told nothing they can act on.
            Services.Log.Write("Remembering the last company", ex);
        }

        SyncResult? opening = null;
        if (AutoSync)
        {
            opening = await RunBusyAsync("Checking the cloud for newer changes…", () => _sync.SyncAsync(ledger));
            if (opening is SyncResult.Failed failed)
            {
                Services.NotifyFailure("Couldn't check the cloud",
                    $"{failed.Reason} Your data is safe on this computer, and you can keep working.", failed.Error, "Syncing when opening a company");
            }
        }
        Current = new CompanyViewModel(this, ledger, opening);
    }

    /// <summary>Closes the open company, saving it to the cloud first when auto-sync is on.</summary>
    public async Task CloseCompanyAsync()
    {
        if (Company is not { } company)
        {
            return;
        }
        if (AutoSync && company.Ledger.IsDirty)
        {
            var result = await RunBusyAsync("Saving to the cloud…", () => _sync.SyncAsync(company.Ledger));
            if (result is SyncResult.Failed failed)
            {
                Services.NotifyFailure("Couldn't save to the cloud",
                    $"{failed.Reason} Your data is safe on this computer and will be saved to the cloud next time.", failed.Error, "Syncing when closing a company");
            }
        }
        Current = null;
        Services.CurrentLedger = null;
    }

    public async Task SwitchCompanyAsync()
    {
        await CloseCompanyAsync();
        ShowPicker();
    }

    /// <summary>Runs the import wizard; on success, opens the new company.</summary>
    public async Task RunImportWizardAsync()
    {
        var wizard = new ImportWizardViewModel(Services);
        if (Services.Dialogs.ShowDialog(wizard) && wizard.ImportedCompanyId is { } id)
        {
            await OpenCompanyAsync(id);
        }
    }

    internal SyncCoordinator Sync => _sync;

    internal bool AutoSync => Services.Settings.Load().Sync.AutoSync && Services.IsSyncConfigured;

    internal async Task<T> RunBusyAsync<T>(string text, Func<Task<T>> work)
    {
        BusyText = text;
        IsBusy = true;
        try
        {
            return await work();
        }
        finally
        {
            IsBusy = false;
            BusyText = null;
        }
    }
}
