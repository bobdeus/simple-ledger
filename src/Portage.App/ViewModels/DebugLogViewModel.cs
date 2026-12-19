using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Portage.App.Reporting;
using Portage.Core;

namespace Portage.App.ViewModels;

/// <summary>The debug log window: the live debug stream, what is being waited on, and what QuickBooks looks like.</summary>
public sealed partial class DebugLogViewModel : ObservableObject, IDisposable
{
    /// <summary>About as many lines as the window keeps on screen.</summary>
    public const int MaxLines = 5000;

    private const long MaxCopyBytes = 5 * 1024 * 1024;

    private readonly RunDiagnostics _diagnostics;
    private readonly ConcurrentQueue<string> _pending = new();

    // Lines that arrived while the window was filling may already be in InitialLines; skipped once, on the first drain.
    private HashSet<string>? _alreadyShown;

    [ObservableProperty]
    private string _waitingCallText = "";

    [ObservableProperty]
    private string _quickBooksStateText = "";

    [ObservableProperty]
    private string _statusText = "";

    public DebugLogViewModel(RunDiagnostics diagnostics)
    {
        _diagnostics = diagnostics;
        diagnostics.LineWritten += OnLineWritten;
        diagnostics.WaitChanged += OnWaitChanged;
        InitialLines = diagnostics.RecentLines(MaxLines);
        _alreadyShown = InitialLines.TakeLast(500).ToHashSet();
        Refresh();
    }

    public IReadOnlyList<string> InitialLines { get; }

    public string LogPathText => _diagnostics.DebugLogPath ?? $"No debug log file ({_diagnostics.DebugLogError ?? "not started"}); the lines below are kept in memory only.";

    public bool HasFile => _diagnostics.DebugLogPath is not null;

    public bool CaptureRawXml
    {
        get => _diagnostics.CaptureRawXml;
        set
        {
            if (_diagnostics.CaptureRawXml == value) return;
            _diagnostics.CaptureRawXml = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Every line written since the last call, oldest first.</summary>
    public IReadOnlyList<string> TakePending()
    {
        var lines = new List<string>();
        while (_pending.TryDequeue(out var line)) lines.Add(line);
        if (_alreadyShown is { } shown && lines.Count > 0)
        {
            var skip = 0;
            while (skip < lines.Count && shown.Contains(lines[skip])) skip++;
            lines.RemoveRange(0, skip);
            _alreadyShown = null;
        }
        return lines;
    }

    [RelayCommand]
    private void CopyAll()
    {
        var text = ReadWholeFile() ?? string.Join(Environment.NewLine, _diagnostics.RecentLines(MaxLines));
        StatusText = ShellLauncher.TryCopy(text) ? "Copied." : "Could not copy: another program is using the clipboard.";
    }

    [RelayCommand(CanExecute = nameof(HasFile))]
    private void OpenFile()
    {
        StatusText = ShellLauncher.Open(_diagnostics.DebugLogPath!, out var error) ? "" : $"Could not open the file: {error?.Message}";
    }

    [RelayCommand(CanExecute = nameof(HasFile))]
    private void ShowInFolder()
    {
        StatusText = ShellLauncher.ShowInFolder(_diagnostics.DebugLogPath!, out var error) ? "" : $"Could not open the folder: {error?.Message}";
    }

    [RelayCommand]
    private async Task ProbeAsync()
    {
        _diagnostics.Debug("UI", "The user clicked \"Check QuickBooks now\"");
        StatusText = "Checking QuickBooks…";
        var snapshot = await Task.Run(() => _diagnostics.Probe("requested by the user"));
        StatusText = "Checked: " + snapshot.Summary;
    }

    public void Dispose()
    {
        _diagnostics.LineWritten -= OnLineWritten;
        _diagnostics.WaitChanged -= OnWaitChanged;
    }

    /// <summary>The log file's text, or null when it can't be read or is too big to copy.</summary>
    private string? ReadWholeFile()
    {
        if (_diagnostics.DebugLogPath is not { } path) return null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxCopyBytes) return null;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (OutputProblems.IsFileSystemFailure(ex))
        {
            return null;
        }
    }

    // Raised under the diagnostics lock on any thread: only enqueue.
    private void OnLineWritten(string line) => _pending.Enqueue(line);

    private void OnWaitChanged() => Application.Current?.Dispatcher.BeginInvoke(Refresh);

    private void Refresh()
    {
        WaitingCallText = MainViewModel.WaitText(_diagnostics.CurrentWait);
        QuickBooksStateText = MainViewModel.StateText(_diagnostics.QuickBooksSummary);
    }
}
