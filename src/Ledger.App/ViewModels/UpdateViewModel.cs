using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.App.Diagnostics;
using Updates.Core;

namespace Ledger.App.ViewModels;

/// <summary>What updating needs from the main window: the same "may I close?" path as closing the program.</summary>
public interface IUpdateHost
{
    /// <summary>Asks every open dialog about unsaved changes and closes it. False when the user chose to keep one open.</summary>
    bool CloseDialogs();

    /// <summary>Ends this process straight away; the company has already been closed.</summary>
    void ExitNow();
}

/// <summary>
/// The "new version" banner, the Settings check, and installing an update: download, check, close the company the way
/// closing the program does, put the new file in place and restart it. Nothing here ever touches the data folder.
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly IReadOnlyList<string> _args;
    private readonly UpdateClient? _client;
    private readonly DispatcherTimer _recheckTimer;
    private bool _checkingInBackground;

    public UpdateViewModel(ShellViewModel shell, IReadOnlyList<string> args)
    {
        _shell = shell;
        _args = args;
        _recheckTimer = new DispatcherTimer { Interval = RecheckEvery };
        _recheckTimer.Tick += async (_, _) =>
        {
            if (!IsWorking && !IsChecking)
            {
                await CheckSilentlyAsync();
            }
        };
        if (UpdateFeed.Url(AppInfo.UpdateRepository) is { } feed)
        {
            _client = new UpdateClient(feed, "SimpleLedger");
        }
        if (ExeSwap.UpdatedFrom(args) is not null)
        {
            UpdatedNotice = $"{AppInfo.ProductName} was updated to version {AppInfo.Version}.";
        }
    }

    /// <summary>How often a program left open checks again. SIMPLE_LEDGER_UPDATE_RECHECK_SECONDS overrides it for testing.</summary>
    public static TimeSpan RecheckEvery { get; } = FromEnvironment("SIMPLE_LEDGER_UPDATE_RECHECK_SECONDS", TimeSpan.FromMinutes(30));

    public IUpdateHost? Host { get; set; }

    /// <summary>False when this build has no update source: no check, no banner, and Settings shows the version only.</summary>
    public bool IsEnabled => _client is not null;

    /// <summary>The newer version found by the last check.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BannerText), nameof(IsBannerVisible), nameof(CornerText))]
    [NotifyCanExecuteChangedFor(nameof(UpdateNowCommand))]
    public partial UpdateOffer? Offer { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBannerVisible), nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(UpdateNowCommand), nameof(CheckCommand))]
    public partial bool IsWorking { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    public partial bool IsChecking { get; private set; }

    /// <summary>"Downloading the new version… 40%" while an update is being installed.</summary>
    [ObservableProperty]
    public partial string? ProgressText { get; private set; }

    /// <summary>The line under "Check for updates" in Settings.</summary>
    [ObservableProperty]
    public partial string? StatusText { get; private set; }

    /// <summary>"Simple Ledger was updated to version 1.2.1." after a restart into a new version.</summary>
    [ObservableProperty]
    public partial string? UpdatedNotice { get; private set; }

    public string? BannerText => Offer is { } offer ? $"A new version of {AppInfo.ProductName} is ready ({offer.VersionText})." : null;

    /// <summary>"Update to version 1.2.1 now" on the button in the bottom corner, which stays while an update is waiting.</summary>
    public string? CornerText => Offer is { } offer ? $"Update to version {offer.VersionText} now" : null;

    /// <summary>The banner can't be dismissed: it stays while an update is waiting or being installed.</summary>
    public bool IsBannerVisible => IsWorking || Offer is not null;

    public bool IsIdle => !IsWorking && !IsChecking;

    private AppServices Services => _shell.Services;

    /// <summary>
    /// Checks now without holding anything up, then again every <see cref="RecheckEvery"/> while the program is open.
    /// A failure is only written to the log.
    /// </summary>
    public async void CheckInBackground()
    {
        if (_client is null)
        {
            return;
        }
        _recheckTimer.Start();
        await CheckSilentlyAsync();
    }

    /// <summary>Shows a newer version than the one already offered; anything else leaves the current offer alone.</summary>
    private async Task CheckSilentlyAsync()
    {
        if (_client is null || _checkingInBackground)
        {
            return;
        }
        _checkingInBackground = true;
        try
        {
            switch (await _client.CheckAsync(AppInfo.Version, AssetName, CancellationToken.None))
            {
                case UpdateCheck.Available available when !IsWorking && (Offer is null || available.Offer.Version > Offer.Version):
                    Show(available.Offer);
                    break;
                case UpdateCheck.Failed failed:
                    Services.Log.Write("Checking for updates in the background", failed.Error);
                    break;
            }
        }
        catch (Exception ex)
        {
            Services.Log.Write("Checking for updates in the background", ex);
        }
        finally
        {
            _checkingInBackground = false;
        }
    }

    /// <summary>A positive whole number of seconds from the environment, else the standard interval.</summary>
    private static TimeSpan FromEnvironment(string variable, TimeSpan standard) =>
        int.TryParse(Environment.GetEnvironmentVariable(variable), out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : standard;

    private bool CanCheck => IsEnabled && IsIdle;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        IsChecking = true;
        StatusText = "Checking for updates…";
        try
        {
            switch (await _client!.CheckAsync(AppInfo.Version, AssetName, CancellationToken.None))
            {
                case UpdateCheck.Available available:
                    Show(available.Offer);
                    break;
                case UpdateCheck.Failed failed:
                    Services.Log.Write("Checking for updates", failed.Error);
                    StatusText = failed.Message;
                    break;
                default:
                    Offer = null;
                    StatusText = "You have the latest version.";
                    break;
            }
        }
        finally
        {
            IsChecking = false;
        }
    }

    [RelayCommand]
    private void DismissNotice() => UpdatedNotice = null;

    private bool CanUpdate => Offer is not null && !IsWorking;

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateNowAsync()
    {
        if (Offer is not { } offer || Host is not { } host || _client is null)
        {
            return;
        }
        var exe = Environment.ProcessPath ?? "";
        if (!host.CloseDialogs())
        {
            Services.Trail.Action("Update cancelled: an open window was kept");
            return;
        }
        if (ExeSwap.FolderProblem(exe) is { } problem)
        {
            CannotReplace(offer, problem);
            return;
        }

        IsWorking = true;
        try
        {
            ProgressText = Downloading(0);
            var progress = new Progress<int>(percent => ProgressText = Downloading(percent));
            string download;
            try
            {
                download = await _client.DownloadAsync(offer, exe, AppInfo.Version, progress, CancellationToken.None);
            }
            catch (UpdateException ex)
            {
                Fail(ex, offer);
                return;
            }

            ProgressText = "Installing the new version…";
            // An entry window may have been opened while the download ran.
            if (!host.CloseDialogs())
            {
                Services.Trail.Action("Update cancelled: an open window was kept");
                TryDelete(download);
                return;
            }
            InstalledUpdate installed;
            try
            {
                installed = ExeSwap.Install(exe, download);
            }
            catch (UpdateException ex)
            {
                TryDelete(download);
                Fail(ex, offer);
                return;
            }

            // Exactly what closing the program does, including saving to the cloud when auto-sync is on.
            var openCompany = _shell.Company?.Ledger.Id;
            try
            {
                await _shell.CloseCompanyAsync();
            }
            catch (Exception ex)
            {
                Services.ReportUnexpected(ex, "Closing the company to update");
            }

            try
            {
                ExeSwap.Restart(exe, _args, AppInfo.Version);
            }
            catch (UpdateException ex)
            {
                var failure = ex;
                try
                {
                    installed.Rollback();
                }
                catch (UpdateException undo)
                {
                    failure = undo;
                }
                Fail(failure, offer);
                await ReopenAsync(openCompany);
                return;
            }
            Services.Trail.Action($"Restarting into version {offer.VersionText}");
            host.ExitNow();
        }
        finally
        {
            IsWorking = false;
            ProgressText = null;
        }
    }

    [RelayCommand]
    private void OpenDownloadPage()
    {
        if (Offer?.PageUrl is { } page)
        {
            Services.TryShell(() => Services.Platform.OpenLink(page), "Opening the download page");
        }
    }

    private const string AssetName = "SimpleLedger.exe";

    private static string Downloading(int percent) => $"Downloading the new version… {percent}%";

    private void Show(UpdateOffer offer)
    {
        Offer = offer;
        StatusText = $"Version {offer.VersionText} is ready.";
    }

    private void Fail(UpdateException error, UpdateOffer offer)
    {
        error.FeedUrl ??= _client?.FeedUrl;
        error.Offer ??= offer;
        if (error.CannotReplace)
        {
            CannotReplace(offer, error);
            return;
        }
        var message = error.Step switch
        {
            UpdateStep.Downloading =>
                $"The new version couldn't be downloaded. Check your internet connection and try again. {AppInfo.ProductName} hasn't changed.",
            UpdateStep.Preparing or UpdateStep.Verifying =>
                $"The new version that was downloaded didn't pass its safety check, so it wasn't used. {AppInfo.ProductName} hasn't changed. Please try again later.",
            _ => $"The new version couldn't be put in place, so {AppInfo.ProductName} is still on version {AppInfo.Version}. Please try again later.",
        };
        Services.NotifyFailure("The update didn't work", message, error, "Updating Simple Ledger");
    }

    /// <summary>The program's folder can't be written to: say so, and offer the release page to download it by hand.</summary>
    private void CannotReplace(UpdateOffer offer, Exception error)
    {
        Services.Log.Write("Updating Simple Ledger: the program's folder can't be written to", error);
        Services.Trail.Action("Update not possible: the program's folder can't be written to");
        var ok = new DialogButton("OK", "MessageOkButton", ButtonTone.Primary, IsDefault: true, IsCancel: true);
        var buttons = offer.PageUrl is null
            ? new[] { ok }
            : [new DialogButton("Open the download page", "UpdateOpenDownloadPageButton"), ok];
        var message = $"{AppInfo.ProductName} isn't allowed to replace itself in the folder it runs from, so it can't update itself. " +
                      (offer.PageUrl is null
                          ? "Please ask the person who looks after this program to put the new version in place."
                          : "You can download the new version from its web page and put it in place of this one.");
        if (Services.Dialogs.ShowMessage("Can't update here", message, MessageTone.Information, buttons) == 0 && offer.PageUrl is not null)
        {
            OpenDownloadPage();
        }
    }

    private async Task ReopenAsync(string? companyId)
    {
        if (_shell.Current is not null)
        {
            return;
        }
        if (companyId is not null)
        {
            await _shell.OpenCompanyAsync(companyId);
        }
        else
        {
            _shell.ShowPicker();
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Services.Log.Write("Deleting an unused update download", ex);
        }
    }
}
