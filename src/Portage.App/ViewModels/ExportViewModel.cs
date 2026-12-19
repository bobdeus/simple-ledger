using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Portage.App.Reporting;
using Portage.Core;

namespace Portage.App.ViewModels;

/// <summary>Step 4: runs the export in the background and shows its progress and results.</summary>
public sealed partial class ExportViewModel : ObservableObject
{
    private const string SendReportAdvice =
        "Everything else was saved. Please click \"Email this report\" so the person who looks after this program can look into it.";

    private CancellationTokenSource? _cts;
    private Task? _run;
    private string _folder = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStarted))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isRunning;

    [ObservableProperty]
    private bool _isCancelling;

    [ObservableProperty]
    private int _typesFinished;

    [ObservableProperty]
    private int _typeCount = 1;

    [ObservableProperty]
    private string _currentActivity = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStarted))]
    private bool _hasFinished;

    [ObservableProperty]
    private bool _finishedWithProblems;

    [ObservableProperty]
    private string _finishedMessage = "";

    /// <summary>What went wrong and what to do about it; empty when nothing did.</summary>
    [ObservableProperty]
    private string _advice = "";

    /// <summary>The export had real problems worth reporting (not just a cancel or features that are off).</summary>
    [ObservableProperty]
    private bool _canReport;

    public ObservableCollection<ResultRow> Results { get; } = [];

    public bool HasStarted => IsRunning || HasFinished;

    /// <summary>The report buttons beside the results; set by the main view model.</summary>
    public ReportActionsViewModel? ReportActions { get; set; }

    /// <summary>Where the user's clicks are recorded; set by the main view model.</summary>
    public RunDiagnostics? Diagnostics { get; set; }

    /// <summary>The last run's outcome, for the report.</summary>
    public ExportOutcome? LastOutcome { get; private set; }

    /// <summary>An error that stopped the whole run, for the report.</summary>
    public Exception? LastError { get; private set; }

    /// <summary>Raised when QuickBooks stopped answering during the run, with the reason.</summary>
    public event Action<string>? SessionLost;

    /// <summary>Runs an export. The returned task completes only after the run's cleanup, never faulted.</summary>
    public Task RunAsync(Exporter exporter, IReadOnlyList<ExportType> types, string folder) =>
        _run = RunCoreAsync(exporter, types, folder);

    private async Task RunCoreAsync(Exporter exporter, IReadOnlyList<ExportType> types, string folder)
    {
        _folder = folder;
        _cts = new CancellationTokenSource();
        Results.Clear();
        HasFinished = false;
        Advice = "";
        CanReport = false;
        LastOutcome = null;
        LastError = null;
        if (ReportActions is not null) ReportActions.StatusText = "";
        TypesFinished = 0;
        TypeCount = types.Count;
        CurrentActivity = "Starting…";
        IsRunning = true;

        var progress = new Progress<ExportProgress>(OnProgress);
        var token = _cts.Token;
        try
        {
            var outcome = await Task.Run(() => exporter.Run(new ExportOptions { OutputFolder = folder, Types = types }, progress, token));
            LastOutcome = outcome;
            ShowFinished(outcome, token.IsCancellationRequested);
        }
        catch (OutputFolderException ex)
        {
            LastError = ex;
            ShowStopped("The export stopped: the files couldn't be saved.", OutputProblems.Advice(ex.Kind));
        }
        catch (Exception ex)
        {
            LastError = ex;
            ShowStopped("The export stopped because of a problem this program didn't expect.", SendReportAdvice);
            UnexpectedErrors.Report(ex, "Running the export");
        }
        finally
        {
            IsRunning = false;
            IsCancelling = false;
            CurrentActivity = "";
            _cts.Dispose();
            _cts = null;
        }
    }

    /// <summary>Shows that the export could not even start (for instance the folder could not be prepared).</summary>
    public void ShowCouldNotStart(Exception error, string advice)
    {
        Results.Clear();
        LastOutcome = null;
        LastError = error;
        TypesFinished = 0;
        ShowStopped("The export stopped: nothing was exported.", advice);
    }

    /// <summary>Forgets the last export's progress and results, so none of it looks like it belongs to the next company.</summary>
    public void Reset()
    {
        Results.Clear();
        HasFinished = false;
        FinishedWithProblems = false;
        FinishedMessage = "";
        Advice = "";
        CanReport = false;
        LastOutcome = null;
        LastError = null;
        TypesFinished = 0;
        CurrentActivity = "";
        if (ReportActions is not null) ReportActions.StatusText = "";
    }

    /// <summary>Cancels a running export and completes once it has written its summary and finished cleaning up.</summary>
    public Task StopAsync()
    {
        if (IsRunning && !IsCancelling) Diagnostics?.Debug("UI", "Stopping the export because the user is closing the window");
        Stop();
        return _run ?? Task.CompletedTask;
    }

    private bool CanCancel => IsRunning;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (!IsCancelling) Diagnostics?.Debug("UI", "The user clicked \"Cancel\" to stop the export");
        Stop();
    }

    private void Stop()
    {
        if (_cts is null || IsCancelling) return;
        IsCancelling = true;
        CurrentActivity = "Stopping after the current step…";
        _cts.Cancel();
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (!ShellLauncher.OpenFolder(_folder, out _))
            Advice = "The folder couldn't be opened. The files are in: " + _folder;
    }

    private void OnProgress(ExportProgress p)
    {
        if (p.Completed is { } done)
        {
            Results.Add(ResultRow.From(done, p.Type.Label));
            TypesFinished = p.TypeIndex + 1;
            return;
        }
        if (IsCancelling) return;
        CurrentActivity = p.StillWaiting
            ? $"Still waiting for QuickBooks to send {p.Type.Label}… If QuickBooks shows a message, answer it. You can also press Cancel."
            : p.RecordsSoFar == 0
                ? $"Reading {p.Type.Label}…"
                : p.Remaining is > 0
                    ? $"Reading {p.Type.Label}… {p.RecordsSoFar:N0} so far, {p.Remaining:N0} to go"
                    : $"Reading {p.Type.Label}… {p.RecordsSoFar:N0} so far";
    }

    private void ShowFinished(ExportOutcome outcome, bool cancelled)
    {
        var records = outcome.Results.Sum(r => r.Records);
        FinishedWithProblems = cancelled || outcome.HasProblems;
        FinishedMessage = cancelled
            ? $"Export cancelled. {records:N0} records saved."
            : FinishedWithProblems
                ? $"Finished with some problems. {records:N0} records saved."
                : $"Done! {records:N0} records saved.";
        Advice = AdviceFor(outcome);
        CanReport = outcome.HasProblems;
        HasFinished = true;
        if (outcome.SessionLostReason is { } lost) SessionLost?.Invoke(lost);
    }

    private void ShowStopped(string message, string advice)
    {
        FinishedWithProblems = true;
        FinishedMessage = message;
        Advice = advice;
        CanReport = true;
        HasFinished = true;
    }

    private static string AdviceFor(ExportOutcome outcome)
    {
        var failures = outcome.Results.Where(r => ExportTypeResult.IsProblem(r.Status)).ToList();
        if (outcome.SessionLostReason is not null && failures.Any(f => f.Failure == ExportFailure.SessionLost))
            return ConnectionProblem.LostDuringExport;
        if (failures.FirstOrDefault(f => f.Failure == ExportFailure.Save) is { SaveProblem: { } kind })
            return "Some files couldn't be saved. " + OutputProblems.Advice(kind);
        if (failures.Any(f => f.Failure == ExportFailure.Busy))
            return "QuickBooks had a window or message open, so some data couldn't be read. Switch to QuickBooks, close it, then export again.";
        if (failures.Count > 0)
            return $"{failures.Count} kind{(failures.Count == 1 ? "" : "s")} of data couldn't be read from QuickBooks. " + SendReportAdvice;
        if ((outcome.SummaryError ?? outcome.LogError) is OutputFolderException { Kind: var fileKind })
            return "The data was saved, but the summary or log file couldn't be written. " + OutputProblems.Advice(fileKind);
        return "";
    }
}
