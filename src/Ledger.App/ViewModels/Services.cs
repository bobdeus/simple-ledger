using Ledger.App.Diagnostics;
using Ledger.App.Services;
using Ledger.Core;
using Ledger.Core.Settings;
using Ledger.Core.Sync;
using Updates.Core;

namespace Ledger.App.ViewModels;

public enum ButtonTone
{
    Normal,
    Primary,
    Danger,
}

public enum MessageTone
{
    Information,
    Question,
    Warning,
    Error,
    Success,
}

public sealed record DialogButton(string Text, string AutomationId, ButtonTone Tone = ButtonTone.Normal, bool IsDefault = false, bool IsCancel = false);

/// <summary>Shows modal dialogs. The WPF implementation owns them by the main window; a harness can script the answers.</summary>
public interface IDialogService
{
    /// <summary>Shows a message with one to three buttons. Returns the index of the button pressed, or -1 if the dialog was closed.</summary>
    int ShowMessage(string title, string message, MessageTone tone, params DialogButton[] buttons);

    /// <summary>Shows a dialog view model in a modal window. Returns true when the dialog closed with a positive result.</summary>
    bool ShowDialog(DialogViewModel dialog);
}

/// <summary>
/// Everything that reaches outside the app. The shell launches (files, folders, links) throw when Windows can't do them,
/// and are suppressed (along with the clipboard) when SIMPLE_LEDGER_SHELL_CAPTURE names a file, so tests never open a mail
/// program or Explorer.
/// </summary>
public interface IPlatformService
{
    string? PickFolder(string title, string? initialFolder);
    void OpenFile(string path);
    void ShowInFolder(string path);
    void OpenFolder(string path);

    /// <summary>Opens a link, such as a mailto draft, with the program Windows has for it.</summary>
    void OpenLink(string uri);

    /// <summary>Puts text on the clipboard. Returns false instead of throwing when the clipboard is unavailable.</summary>
    bool TrySetClipboard(string text);

    /// <summary>The main window's display scale (1.5 for 150%), or null when it can't be told.</summary>
    double? DisplayScale { get; }
}

/// <summary>Everything a view model needs from the outside world, passed in so a console harness can supply its own.</summary>
public sealed class AppServices
{
    private readonly Func<AppSettings, SyncService?> _syncFactory;

    public AppServices(AppPaths paths, IDialogService dialogs, IPlatformService platform, Func<AppSettings, SyncService?>? syncFactory = null)
    {
        Paths = paths;
        Dialogs = dialogs;
        Platform = platform;
        Store = new CompanyStore(paths);
        Settings = new SettingsStore(paths);
        _syncFactory = syncFactory ?? (s => s.Sync.IsConfigured ? new SyncService(paths, s.Sync) : null);
        Log = new ErrorLog(LogsFolder);
        Reporter = new ErrorReporter(this);
        SupportEmail = SupportContact.Effective(AppInfo.SupportEmail, paths.Root);
    }

    public ActivityTrail Trail { get; } = new();
    public ErrorLog Log { get; }
    public ErrorReporter Reporter { get; }

    /// <summary>
    /// Where reports are emailed: the built-in address, else the one saved in the data folder (which outlives an update to a
    /// build without one); empty when there is neither, and the draft opens with no recipient.
    /// </summary>
    public string SupportEmail { get; }

    /// <summary>The company that is open, so error reports can describe it.</summary>
    public CompanyLedger? CurrentLedger { get; set; }

    public AppPaths Paths { get; }
    public IDialogService Dialogs { get; }
    public IPlatformService Platform { get; }
    public CompanyStore Store { get; }
    public SettingsStore Settings { get; }

    /// <summary>A sync service for the saved settings (or the given unsaved ones), or null when cloud sync isn't set up.</summary>
    public SyncService? CreateSync(AppSettings? settings = null) => _syncFactory(settings ?? Settings.Load());

    public bool IsSyncConfigured => CreateSync() is not null;

    /// <summary>Why sync isn't set up, in a sentence, using the saved settings.</summary>
    public string SyncNotSetUpMessage => Settings.Load().Sync.MissingSettingMessage ?? SyncSettingsText.NotSetUp;

    public string ReportsFolder => Settings.Load().ReportsFolder is { Length: > 0 } folder ? folder : DefaultReportsFolder;

    public static string DefaultReportsFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Simple Ledger Reports");

    public string LogsFolder => Path.Combine(Paths.Root, "Logs");

    /// <summary>Shows a plain notice with a single OK button.</summary>
    public void Notify(string title, string message, MessageTone tone = MessageTone.Information) =>
        Dialogs.ShowMessage(title, message, tone, new DialogButton("OK", "MessageOkButton", ButtonTone.Primary, IsDefault: true, IsCancel: true));

    /// <summary>Asks a yes/no style question. Returns true when the first (confirming) button is pressed.</summary>
    public bool Confirm(string title, string message, string confirmText, string cancelText = "Cancel", bool dangerous = false) =>
        Dialogs.ShowMessage(title, message, MessageTone.Question,
            new DialogButton(confirmText, "MessageConfirmButton", dangerous ? ButtonTone.Danger : ButtonTone.Primary, IsDefault: !dangerous),
            new DialogButton(cancelText, "MessageCancelButton", IsDefault: dangerous, IsCancel: true)) == 0;

    /// <summary>
    /// Shows a real failure (not something the user typed wrong) with an "Email this report" action, and logs its exception.
    /// </summary>
    public void NotifyFailure(string title, string message, Exception? error, string action, MessageTone tone = MessageTone.Warning)
    {
        var report = Failure(title, message, error, action);
        Dialogs.ShowDialog(new MessageViewModel(title, message, tone,
            [new DialogButton("OK", "MessageOkButton", ButtonTone.Primary, IsDefault: true, IsCancel: true)]) { Report = report });
    }

    /// <summary>A failure the user may want to report: logs it now and captures what they were doing for the report.</summary>
    public FailureReport Failure(string summary, string message, Exception? error, string action)
    {
        Trail.Action($"Failed: {action}");
        if (error is not null)
        {
            Log.Write(action, error);
        }
        return new FailureReport(this, summary, message, error, Trail.Capture());
    }

    /// <summary>
    /// Sends a saved report by email, and explains plainly what to do if the email program can't be opened.
    /// Returns true when the draft was opened.
    /// </summary>
    public bool EmailReport(SavedReport report)
    {
        if (Reporter.Send(report, out var copied))
        {
            return true;
        }
        var recipient = SupportEmail is { Length: > 0 } email ? email : "the person who looks after this program";
        var message = copied
            ? $"Your email program couldn't be opened. The report has been copied, so you can start a new email to {recipient}, click in it and press Ctrl+V to paste the report."
            : $"Your email program couldn't be opened. Please send the saved report file to {recipient}; the button below shows where it is.";
        if (report.FilePath is null)
        {
            message += " The report couldn't be saved as a file either.";
        }
        var buttons = report.FilePath is null
            ? new[] { new DialogButton("OK", "MessageOkButton", ButtonTone.Primary, IsDefault: true, IsCancel: true) }
            : [new DialogButton("Show the report file", "ReportShowFileButton"), new DialogButton("OK", "MessageOkButton", ButtonTone.Primary, IsDefault: true, IsCancel: true)];
        if (Dialogs.ShowMessage("Couldn't open your email program", message, MessageTone.Information, buttons) == 0 && report.FilePath is { } path)
        {
            TryShell(() => Platform.ShowInFolder(path), "Showing the report file");
        }
        return false;
    }

    /// <summary>
    /// The one place unexpected exceptions end up: logged, then shown with the full report ready to send. A database or file
    /// failure gets its own plain sentence instead of "Something went wrong".
    /// </summary>
    public void ReportUnexpected(Exception error, string? action = null)
    {
        Log.Write(action ?? "Unexpected", error);
        if (_showingUnexpected || IsRepeat(error))
        {
            return;
        }
        _showingUnexpected = true;
        try
        {
            if (FailureText.IsFileProblem(error) && FailureText.ForCompanyFile(error) is { } sentence)
            {
                NotifyFailure("There's a problem with the company file",
                    $"{sentence} The last change wasn't saved, but everything saved before it is safe.", error, action ?? Trail.LastAction ?? "Working with the company file");
                return;
            }
            Trail.Action($"Failed: {action ?? Trail.LastAction ?? "(unknown action)"}");
            var report = Reporter.Create("Something went wrong", ErrorReportViewModel.UnexpectedMessage, error);
            Dialogs.ShowDialog(ErrorReportViewModel.Unexpected(this, report));
        }
        finally
        {
            _showingUnexpected = false;
        }
    }

    /// <summary>Runs work nobody awaits (a status refresh, a debounced search); anything it throws goes to <see cref="ReportUnexpected"/>.</summary>
    public async void RunInBackground(Func<Task> work, string action)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            ReportUnexpected(ex, action);
        }
    }

    /// <summary>Opens a file, folder or link; when Windows can't, says so plainly. Returns false on failure.</summary>
    public bool TryShell(Action launch, string action)
    {
        try
        {
            launch();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            NotifyFailure("Windows couldn't open that", ShellFailureText(ex), ex, action);
            return false;
        }
    }

    private static string ShellFailureText(Exception ex) => ex switch
    {
        System.ComponentModel.Win32Exception { NativeErrorCode: 1155 } =>
            "Windows doesn't have a program set up to open this kind of file. For PDF files, installing a PDF reader (or using Microsoft Edge) fixes this.",
        System.ComponentModel.Win32Exception { NativeErrorCode: 2 or 3 } or FileNotFoundException or DirectoryNotFoundException =>
            "The file or folder can't be found. It may have been moved or deleted.",
        _ => "Windows couldn't open it. Please try again, and if it keeps happening, send a report.",
    };

    private bool _showingUnexpected;
    private (string Signature, DateTime At)? _lastUnexpected;

    /// <summary>The same failure again within a few seconds (a chart failing on every frame, say) is logged but not shown again.</summary>
    private bool IsRepeat(Exception error)
    {
        var signature = $"{error.GetType().FullName}|{error.Message}|{error.StackTrace?.Split('\n').FirstOrDefault()}";
        var now = DateTime.UtcNow;
        var repeat = _lastUnexpected is { } last && last.Signature == signature && now - last.At < TimeSpan.FromSeconds(10);
        _lastUnexpected = (signature, now);
        return repeat;
    }
}
