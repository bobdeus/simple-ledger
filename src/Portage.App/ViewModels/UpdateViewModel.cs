using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Portage.App.Reporting;
using Portage.Core;
using Updates.Core;

namespace Portage.App.ViewModels;

/// <summary>
/// The "new version" banner and the footer's "Check for updates": downloads and checks a newer version, lets go of
/// QuickBooks, puts the new file in place and restarts it.
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    private const string AssetName = "Portage.exe";

    private readonly UpdateClient? _client;
    private readonly IReadOnlyList<string> _args;
    private readonly RunDiagnostics _diagnostics;
    private readonly Func<bool> _mayUpdate;
    private readonly Action _releaseQuickBooks;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BannerText), nameof(IsBannerVisible), nameof(HasOffer))]
    [NotifyCanExecuteChangedFor(nameof(UpdateNowCommand))]
    private UpdateOffer? _offer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBannerVisible))]
    private bool _isDismissed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBannerVisible))]
    [NotifyCanExecuteChangedFor(nameof(UpdateNowCommand), nameof(LaterCommand), nameof(CheckCommand))]
    private bool _isWorking;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    private bool _isChecking;

    [ObservableProperty]
    private string _progressText = "";

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private string _updatedNotice = "";

    /// <summary>Why the last update didn't work, in plain words; shown in the banner with the report buttons.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBannerVisible), nameof(CanReport))]
    private string _problemText = "";

    /// <summary>The program's folder can't be written to; the banner offers the download page instead of the report.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReport))]
    private bool _cannotReplace;

    /// <param name="mayUpdate">False while an export runs or a connection is being made.</param>
    /// <param name="releaseQuickBooks">Ends the QuickBooks session before the program's file is replaced.</param>
    public UpdateViewModel(IReadOnlyList<string> args, RunDiagnostics diagnostics, Func<bool> mayUpdate, Action releaseQuickBooks)
    {
        _args = args;
        _diagnostics = diagnostics;
        _mayUpdate = mayUpdate;
        _releaseQuickBooks = releaseQuickBooks;
        if (UpdateFeed.Url(AppInfo.UpdateRepository) is { } feed) _client = new UpdateClient(feed, AppInfo.Name);
        if (ExeSwap.UpdatedFrom(args) is not null) UpdatedNotice = $"{AppInfo.Name} was updated to version {AppInfo.Version}.";
    }

    /// <summary>False when this build has no update source: no check, no banner, and the footer shows the version only.</summary>
    public bool IsEnabled => _client is not null;

    public string BannerText => Offer is { } offer ? $"A new version of {AppInfo.Name} is ready ({offer.VersionText})." : "";

    public bool IsBannerVisible => IsWorking || ProblemText.Length > 0 || (Offer is not null && !IsDismissed);

    public bool HasOffer => Offer is not null;

    public bool CanReport => ProblemText.Length > 0 && !CannotReplace;

    /// <summary>The error behind <see cref="ProblemText"/>, for the report.</summary>
    public Exception? LastError { get; private set; }

    /// <summary>The report buttons under a failed update; set by the main view model.</summary>
    public ReportActionsViewModel? ReportActions { get; set; }

    /// <summary>Checks once without holding anything up; a failure is only noted for problem reports.</summary>
    public async void CheckInBackground()
    {
        if (_client is null) return;
        try
        {
            switch (await _client.CheckAsync(AppInfo.Version, AssetName, CancellationToken.None))
            {
                case UpdateCheck.Available available:
                    Show(available.Offer);
                    break;
                case UpdateCheck.Failed failed:
                    _diagnostics.Note("Background update check failed: " + RunDiagnostics.Describe(failed.Error));
                    break;
            }
        }
        catch (Exception ex)
        {
            _diagnostics.Note("Background update check failed: " + RunDiagnostics.Describe(ex));
        }
    }

    private bool CanCheck => IsEnabled && !IsChecking && !IsWorking;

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
                    IsDismissed = false;
                    Show(available.Offer);
                    break;
                case UpdateCheck.Failed failed:
                    _diagnostics.Note("Update check failed: " + RunDiagnostics.Describe(failed.Error));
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

    private bool CanLater => !IsWorking;

    [RelayCommand(CanExecute = nameof(CanLater))]
    private void Later()
    {
        IsDismissed = true;
        ProblemText = "";
        CannotReplace = false;
    }

    [RelayCommand]
    private void DismissNotice() => UpdatedNotice = "";

    private bool CanUpdate => Offer is not null && !IsWorking && _mayUpdate();

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateNowAsync()
    {
        if (Offer is not { } offer || _client is null || !_mayUpdate()) return;
        _diagnostics.Note($"The user clicked \"Update now\" (version {offer.VersionText})");
        ProblemText = "";
        CannotReplace = false;
        LastError = null;
        var exe = Environment.ProcessPath ?? "";
        if (ExeSwap.FolderProblem(exe) is { } problem)
        {
            ShowCannotReplace(problem);
            return;
        }

        IsWorking = true;
        try
        {
            ProgressText = Downloading(0);
            string download;
            try
            {
                download = await _client.DownloadAsync(offer, exe, AppInfo.Version, new Progress<int>(p => ProgressText = Downloading(p)), CancellationToken.None);
            }
            catch (UpdateException ex)
            {
                Fail(ex, offer);
                return;
            }

            ProgressText = "Installing the new version…";
            _releaseQuickBooks();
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
            try
            {
                ExeSwap.Restart(exe, _args, AppInfo.Version);
            }
            catch (UpdateException ex)
            {
                var failure = ex;
                try { installed.Rollback(); }
                catch (UpdateException undo) { failure = undo; }
                Fail(failure, offer);
                return;
            }
            _diagnostics.Note($"Restarting into version {offer.VersionText}");
            Application.Current.Shutdown();
        }
        finally
        {
            IsWorking = false;
            ProgressText = "";
        }
    }

    [RelayCommand]
    private void OpenDownloadPage()
    {
        if (Offer?.PageUrl is not { } page) return;
        if (!ShellLauncher.Open(page, out _)) ProblemText = "The web page couldn't be opened. Its address is " + page;
    }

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
        _diagnostics.Failure("Updating", error);
        if (error.CannotReplace)
        {
            ShowCannotReplace(error);
            return;
        }
        LastError = error;
        if (ReportActions is not null) ReportActions.StatusText = "";
        ProblemText = error.Step switch
        {
            UpdateStep.Downloading =>
                $"The new version couldn't be downloaded. Check your internet connection and try again. {AppInfo.Name} hasn't changed.",
            UpdateStep.Preparing or UpdateStep.Verifying =>
                $"The new version that was downloaded didn't pass its safety check, so it wasn't used. {AppInfo.Name} hasn't changed. Please try again later.",
            _ => $"The new version couldn't be put in place, so {AppInfo.Name} is still on version {AppInfo.Version}. Please try again later.",
        };
    }

    private void ShowCannotReplace(Exception error)
    {
        _diagnostics.Note("Update not possible, the program's folder can't be written to: " + RunDiagnostics.Describe(error));
        LastError = error;
        CannotReplace = true;
        ProblemText = $"{AppInfo.Name} isn't allowed to replace itself in the folder it runs from, so it can't update itself. "
            + (Offer?.PageUrl is null
                ? "Please ask the person who looks after this program to put the new version in place."
                : "You can download the new version from its web page and put it in place of this one.");
    }

    private void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _diagnostics.Note("An unused update download couldn't be deleted: " + RunDiagnostics.Describe(ex));
        }
    }
}
