using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Portage.App.Reporting;
using Portage.Core;
using Updates.Core;

namespace Portage.App.ViewModels;

/// <summary>The four steps of the window and the rules for when each one is available.</summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly StringBuilder _logText = new();
    private readonly ExportLog _log = new();
    private readonly RunDiagnostics _diagnostics = new();

    // The folder the user chose; OutputFolder can differ when an earlier export already sits there.
    private string _chosenFolder;

    // False while the folder is still the dated default, which "Switch company" replaces with a fresh one.
    private bool _folderChosenByUser;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderSummary))]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    private string _outputFolder;

    /// <summary>The call QuickBooks is being waited on, such as "Now: BeginSession · waiting 14 s"; empty when none.</summary>
    [ObservableProperty]
    private string _waitingCallText = "";

    /// <summary>The latest conclusion about QuickBooks, such as "QuickBooks: has a box open: "Warning"".</summary>
    [ObservableProperty]
    private string _quickBooksStateText = "";

    private DebugWindow? _debugWindow;

    public MainViewModel(AppOptions options)
    {
        _diagnostics.StartDebugLog(AppInfo.Name, AppInfo.Version, options.Arguments);
        if (options.DebugXml) _diagnostics.CaptureRawXml = true;
        _diagnostics.WaitChanged += () => Application.Current?.Dispatcher.BeginInvoke(RefreshWait);
        RefreshWait();

        _log.LineWritten += line =>
        {
            _diagnostics.Debug("LOG", line);
            Application.Current.Dispatcher.BeginInvoke(() => AppendLog(line));
        };

        ReplayFolder = options.ReplayFolder;
        Connection = new ConnectionViewModel(options.ReplayFolder, _log, _diagnostics);
        Selection = new SelectionViewModel();
        Export = new ExportViewModel { Diagnostics = _diagnostics };
        _folderChosenByUser = options.OutputFolder is not null;
        _chosenFolder = _outputFolder = options.OutputFolder ?? DefaultFolder();
        Updates = new UpdateViewModel(options.Arguments, _diagnostics,
            () => !Export.IsRunning && !Connection.IsConnecting, Connection.Release);

        Connection.ReportActions = new ReportActionsViewModel(() => BuildReport(
            $"Could not connect{(Connection.LastError is { } e ? $" (0x{e.HResult:X8})" : "")}", Connection.Problem?.Message, Connection.LastError));
        Export.ReportActions = new ReportActionsViewModel(() => BuildReport(ExportSummary(), ExportUserMessage(), Export.LastError));
        Export.SessionLost += Connection.MarkLost;
        Updates.ReportActions = new ReportActionsViewModel(() => BuildReport(
            $"Update failed{(Updates.LastError is UpdateException u ? $" ({u.Step})" : "")}", Updates.ProblemText, Updates.LastError, "Updating"));
        UnexpectedErrors.ContextFactory = (ex, where) => BuildReport(
            $"Unexpected error: {ex.GetType().Name}", "Something went wrong (an unexpected problem).", ex, where);

        Connection.PropertyChanged += OnStepChanged;
        Selection.PropertyChanged += OnStepChanged;
        Export.PropertyChanged += OnStepChanged;
    }

    public string? ReplayFolder { get; }
    public bool IsReplay => ReplayFolder is not null;

    public ConnectionViewModel Connection { get; }
    public SelectionViewModel Selection { get; }
    public ExportViewModel Export { get; }
    public UpdateViewModel Updates { get; }

    public string LogText => _logText.ToString();

    public string VersionText => "Version " + AppInfo.Version;

    private bool _choicesReopened;

    /// <summary>
    /// While an export runs, and after it finishes until the user asks to change something, steps 2 and 3 shrink to
    /// one-line summaries so step 4's progress and results get the room.
    /// </summary>
    public bool AreChoiceStepsCollapsed => Export.IsRunning || (Export.HasFinished && !_choicesReopened);

    public string ChoiceSummary => Selection.ExportEverything
        ? "Exporting: everything"
        : $"Exporting: {Selection.SelectedTypes.Count} kind{(Selection.SelectedTypes.Count == 1 ? "" : "s")} of data";

    public string FolderSummary => "Saving to: " + OutputFolder;

    // Whichever card holds what the user does next takes the spare height: step 2 while picking types, step 4 otherwise.
    public GridLength ChoiceStepHeight => Selection.IsChoosing && !AreChoiceStepsCollapsed ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
    public GridLength ExportStepHeight => Selection.IsChoosing && !AreChoiceStepsCollapsed && !Export.HasStarted ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
    public bool AreChoiceStepsEnabled => Connection.IsConnected && !Export.IsRunning;
    public bool IsExportStepEnabled => Connection.IsConnected || Export.HasFinished;

    private bool CanExport => AreChoiceStepsEnabled && Selection.HasSelection && !string.IsNullOrWhiteSpace(OutputFolder);

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        _diagnostics.Debug("UI", "The user clicked \"Export\": " +
            (Selection.ExportEverything ? "everything" : string.Join(", ", Selection.SelectedTypes.Select(t => t.Name))) + $" into {_chosenFolder}");
        _choicesReopened = false;
        string folder;
        try
        {
            folder = await Task.Run(() => global::Portage.Core.OutputFolder.Prepare(_chosenFolder));
        }
        catch (OutputFolderException ex)
        {
            _log.Write($"Could not use the folder {ex.Path}: {ex.Message}");
            _diagnostics.Failure("Preparing the output folder", ex);
            Export.ShowCouldNotStart(ex, OutputProblems.Advice(ex.Kind));
            return;
        }
        if (folder != _chosenFolder) _log.Write($"{_chosenFolder} already holds an earlier export, so this one goes into {folder}");
        OutputFolder = folder;
        await Export.RunAsync(Connection.Exporter!, Selection.SelectedTypes, folder);
    }

    [RelayCommand]
    private void ReopenChoices()
    {
        _choicesReopened = true;
        OnStepChanged(this, new PropertyChangedEventArgs(nameof(AreChoiceStepsCollapsed)));
    }

    [RelayCommand]
    private void ChangeFolder()
    {
        var dialog = new OpenFolderDialog { Title = "Choose where to save the export" };
        var parent = Path.GetDirectoryName(OutputFolder);
        if (Directory.Exists(parent)) dialog.InitialDirectory = parent;
        if (dialog.ShowDialog() != true) return;
        _chosenFolder = OutputFolder = dialog.FolderName;
        _folderChosenByUser = true;
    }

    private bool CanSwitchCompany => Connection.IsConnected && !Export.IsRunning;

    /// <summary>
    /// Lets go of the connected company so another one can be exported. Everything shown about the last export goes, and a
    /// dated default folder is replaced with a new one, so the next company's files never land beside the last one's.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSwitchCompany))]
    private void SwitchCompany()
    {
        _diagnostics.Note("The user clicked \"Switch company\"");
        // Before disconnecting, so nothing more is written to the last export's _log.txt.
        _log.StartOver();
        _logText.Clear();
        OnPropertyChanged(nameof(LogText));
        Connection.SwitchCompany();
        Export.Reset();
        _choicesReopened = false;
        if (!_folderChosenByUser) _chosenFolder = DefaultFolder();
        OutputFolder = _chosenFolder;
        OnStepChanged(this, new PropertyChangedEventArgs(nameof(AreChoiceStepsCollapsed)));
    }

    /// <summary>The always-available "Report a problem" link.</summary>
    [RelayCommand]
    private void ReportProblem()
    {
        _diagnostics.Note("The user clicked \"Report a problem\"");
        var actions = new ReportActionsViewModel(() => BuildReport("Reported by the user", "(the user chose \"Report a problem\")",
            Export.LastError ?? Connection.LastError));
        new ProblemDialog("Report a problem",
            "Click \"Email this report\" to send the person who looks after this program a description of what it has done so far. "
            + "None of your QuickBooks records are included. Add a line about what went wrong before you send it.", actions)
        {
            Owner = Application.Current.MainWindow,
        }.ShowDialog();
    }

    /// <summary>The always-available "Debug log" link: shows the live debug log window, or brings it forward.</summary>
    [RelayCommand]
    private void OpenDebugLog()
    {
        _diagnostics.Debug("UI", "The user clicked \"Debug log\"");
        ShowDebugLog();
    }

    /// <summary>Shows the debug log window (one at a time), or brings it forward if it is already open.</summary>
    public void ShowDebugLog()
    {
        if (_debugWindow is not null)
        {
            if (_debugWindow.WindowState == WindowState.Minimized) _debugWindow.WindowState = WindowState.Normal;
            _debugWindow.Activate();
            return;
        }
        _debugWindow = new DebugWindow(new DebugLogViewModel(_diagnostics));
        _debugWindow.Closed += (_, _) => _debugWindow = null;
        _debugWindow.Show();
    }

    /// <summary>Closes the debug log window, so the program can end when the main window closes.</summary>
    public void CloseDebugLog() => _debugWindow?.Close();

    public void Dispose()
    {
        Connection.Dispose();
        _diagnostics.Dispose();
    }

    private static string DefaultFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"Books-Export-{DateTime.Now:yyyyMMdd-HHmm}");

    private ReportContext BuildReport(string summary, string? userMessage, Exception? error, string? step = null) => new()
    {
        AppName = AppInfo.Name,
        AppVersion = AppInfo.Version,
        Summary = summary,
        UserMessage = userMessage,
        FailingStep = step,
        Exception = error,
        Diagnostics = _diagnostics,
        ChoseEverything = Selection.ExportEverything,
        ChosenTypes = Selection.SelectedTypes.Select(t => t.Name).ToList(),
        OutputFolder = OutputFolder,
        Results = Export.Results.Select(r => new ReportResultRow(r.Label, r.Records, r.StatusText, r.Status)).ToList(),
        LogLines = _log.Snapshot(),
    };

    private string ExportSummary()
    {
        var failed = Export.Results.Where(r => r.Kind == ResultKind.Problem).ToList();
        return failed.Count switch
        {
            0 when Export.LastError is { } e => $"Export stopped ({e.GetType().Name})",
            0 => "Export finished with problems",
            1 => $"{failed[0].Label} failed",
            _ => $"{failed.Count} kinds of data failed",
        };
    }

    private string ExportUserMessage() => string.Join(" ", new[] { Export.FinishedMessage, Export.Advice }.Where(s => s.Length > 0));

    private void OnStepChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(AreChoiceStepsCollapsed));
        OnPropertyChanged(nameof(ChoiceSummary));
        OnPropertyChanged(nameof(ChoiceStepHeight));
        OnPropertyChanged(nameof(ExportStepHeight));
        OnPropertyChanged(nameof(AreChoiceStepsEnabled));
        OnPropertyChanged(nameof(IsExportStepEnabled));
        ExportCommand.NotifyCanExecuteChanged();
        SwitchCompanyCommand.NotifyCanExecuteChanged();
        Updates.UpdateNowCommand.NotifyCanExecuteChanged();
    }

    private void RefreshWait()
    {
        WaitingCallText = WaitText(_diagnostics.CurrentWait);
        QuickBooksStateText = StateText(_diagnostics.QuickBooksSummary);
    }

    /// <summary>"Now: BeginSession · waiting 14 s", or empty when nothing is in flight.</summary>
    public static string WaitText(WaitStatus? wait) =>
        wait is null ? "" : $"Now: {wait.Call} · waiting {(int)(DateTimeOffset.Now - wait.Started).TotalSeconds} s";

    /// <summary>"QuickBooks: ..." from a conclusion that usually starts with "QuickBooks".</summary>
    public static string StateText(string summary) =>
        "QuickBooks: " + (summary.StartsWith("QuickBooks ", StringComparison.Ordinal) ? summary["QuickBooks ".Length..] : summary);

    private void AppendLog(string line)
    {
        _logText.AppendLine(line);
        OnPropertyChanged(nameof(LogText));
    }
}
