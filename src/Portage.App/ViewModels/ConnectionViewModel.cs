using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Portage.App.Reporting;
using Portage.Core;

namespace Portage.App.ViewModels;

public enum ConnectionState { NotConnected, Connecting, Connected, Failed }

/// <summary>Step 1: connects to QuickBooks (or the replay folder) and runs the two safety checks.</summary>
public sealed partial class ConnectionViewModel(string? replayFolder, ExportLog log, RunDiagnostics diagnostics) : ObservableObject, IDisposable
{
    private ICompanySession? _session;
    private CancellationTokenSource? _connecting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(IsConnected), nameof(IsConnecting), nameof(IsFailed), nameof(CanConnect))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(StopWaitingCommand))]
    private ConnectionState _state;

    [ObservableProperty]
    private string _companyFilePath = "";

    [ObservableProperty]
    private string _companyName = "";

    [ObservableProperty]
    private string _firstAccountName = "";

    [ObservableProperty]
    private ConnectionProblem? _problem;

    /// <summary>The user switched company: tell them how to open the other one in QuickBooks until they are connected again.</summary>
    [ObservableProperty]
    private bool _showSwitchHint;

    public Exporter? Exporter { get; private set; }

    /// <summary>The error behind <see cref="Problem"/>, for the report.</summary>
    public Exception? LastError { get; private set; }

    /// <summary>The report buttons shown under a connection problem; set by the main view model.</summary>
    public ReportActionsViewModel? ReportActions { get; set; }

    public bool IsIdle => State == ConnectionState.NotConnected;
    public bool IsConnected => State == ConnectionState.Connected;
    public bool IsConnecting => State == ConnectionState.Connecting;
    public bool IsFailed => State == ConnectionState.Failed;
    public bool CanConnect => State is ConnectionState.NotConnected or ConnectionState.Failed;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        diagnostics.Debug("UI", "The user clicked \"Connect to QuickBooks\" (company file: " +
            (string.IsNullOrWhiteSpace(CompanyFilePath) ? "the one open in QuickBooks" : CompanyFilePath.Trim()) + ")");
        State = ConnectionState.Connecting;
        Problem = null;
        LastError = null;
        if (ReportActions is not null) ReportActions.StatusText = "";
        using var connecting = _connecting = new CancellationTokenSource();
        try
        {
            _session = replayFolder is not null
                ? new CsvReplaySession(replayFolder)
                : await ComCompanySession.OpenAsync(string.IsNullOrWhiteSpace(CompanyFilePath) ? null : CompanyFilePath.Trim(), log, diagnostics, connecting.Token);
            var exporter = new Exporter(_session, log, diagnostics);
            // WaitAsync so "Stop waiting" also works while QuickBooks sits on one of the checks.
            CompanyName = await Task.Run(exporter.GetCompanyName).WaitAsync(connecting.Token);
            FirstAccountName = await Task.Run(exporter.GetFirstAccountName).WaitAsync(connecting.Token);
            await Task.Run(exporter.ReadHostInfo).WaitAsync(connecting.Token);
            Exporter = exporter;
            ShowSwitchHint = false;
            State = ConnectionState.Connected;
        }
        catch (Exception ex)
        {
            log.Write($"STOPPED: {ex.Message} (code 0x{ex.HResult:X8})");
            diagnostics.Failure(diagnostics.CurrentStep, ex);
            Disconnect();
            Fail(ConnectionProblem.From(ex), ex);
            if (!ConnectionProblem.IsExpected(ex)) UnexpectedErrors.Report(ex, "Connecting to QuickBooks");
        }
        finally
        {
            _connecting = null;
        }
    }

    private bool CanStopWaiting => IsConnecting;

    /// <summary>Gives up waiting for QuickBooks (for instance when its permission box never appeared).</summary>
    [RelayCommand(CanExecute = nameof(CanStopWaiting))]
    private void StopWaiting()
    {
        diagnostics.Debug("UI", "The user clicked \"Stop waiting\"");
        _connecting?.Cancel();
    }

    /// <summary>QuickBooks went away during an export: drop the session and ask the user to reconnect.</summary>
    public void MarkLost(string reason)
    {
        diagnostics.Note("Connection marked lost: " + reason);
        Disconnect();
        Fail(new ConnectionProblem(ConnectionProblem.LostDuringExport, reason), new SessionLostException(reason));
    }

    [RelayCommand]
    private void BrowseCompanyFile()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose the QuickBooks company file",
            Filter = "QuickBooks company files (*.qbw)|*.qbw",
        };
        if (dialog.ShowDialog() == true) CompanyFilePath = dialog.FileName;
    }

    /// <summary>"Switch company": lets go of this company so another one can be connected.</summary>
    public void SwitchCompany()
    {
        Release();
        ShowSwitchHint = true;
    }

    /// <summary>Ends the QuickBooks session and goes back to "not connected", forgetting everything about the company.</summary>
    public void Release()
    {
        Disconnect();
        CompanyName = "";
        FirstAccountName = "";
        Problem = null;
        LastError = null;
        if (ReportActions is not null) ReportActions.StatusText = "";
        State = ConnectionState.NotConnected;
    }

    public void Dispose() => Disconnect();

    private void Fail(ConnectionProblem problem, Exception error)
    {
        LastError = error;
        Problem = problem;
        State = ConnectionState.Failed;
    }

    private void Disconnect()
    {
        Exporter = null;
        _session?.Dispose();
        _session = null;
    }
}
