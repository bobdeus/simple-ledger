using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.App.Diagnostics;

namespace Ledger.App.ViewModels;

/// <summary>
/// A real failure the user has been shown, with a quiet "Email this report" action beside the message. The report is
/// written when they ask for it, using what they were doing at the moment of failure.
/// </summary>
public sealed partial class FailureReport(AppServices services, string summary, string message, Exception? error, ActivitySnapshot activity)
{
    public string Message => message;
    public Exception? Error => error;

    [RelayCommand]
    private void Email() => services.EmailReport(services.Reporter.Create(summary, message, error, activity));
}

/// <summary>
/// "Something went wrong" (an unexpected error) and "Report a problem" (from Settings): the report is saved as soon as the
/// dialog opens, and can be emailed or copied from here.
/// </summary>
public sealed partial class ErrorReportViewModel : DialogViewModel
{
    public const string UnexpectedMessage =
        "Simple Ledger ran into a problem it didn't expect. Anything you had already saved is safe. " +
        "Please send this report so the problem can be fixed. You can then carry on, or close Simple Ledger and open it again if things look wrong.";

    private const string ProblemMessage =
        "If something looks wrong, you can send a report so it can be looked into. The report describes Simple Ledger, this computer " +
        "and what you did recently. It doesn't include anything you typed into your entries.";

    private readonly AppServices _services;
    private readonly string _title;

    private ErrorReportViewModel(AppServices services, SavedReport report, string title, string message)
    {
        _services = services;
        _title = title;
        Report = report;
        Message = message;
    }

    public static ErrorReportViewModel Unexpected(AppServices services, SavedReport report) =>
        new(services, report, "Something went wrong", UnexpectedMessage);

    public static ErrorReportViewModel ProblemReport(AppServices services) =>
        new(services, services.Reporter.Create("Problem reported from Settings", null, null), "Report a problem", ProblemMessage);

    public override string Title => _title;
    public override string WindowAutomationId => "ErrorReportDialog";
    public override double DialogWidth => 640;

    public SavedReport Report { get; }
    public string Message { get; }

    /// <summary>What happened after a button was pressed.</summary>
    [ObservableProperty]
    public partial string? StatusText { get; private set; }

    [RelayCommand]
    private void EmailReport()
    {
        StatusText = _services.EmailReport(Report)
            ? "Your email program should now show a message ready to send. Please add a line about what you were doing, then press Send."
            : "The email program didn't open. The report is saved, and you can copy it with the button below.";
    }

    [RelayCommand]
    private void CopyDetails() =>
        StatusText = _services.Reporter.Copy(Report)
            ? "The details have been copied. You can paste them into an email with Ctrl+V."
            : Report.FilePath is { } path
                ? $"The details couldn't be copied, but they are saved in {path}."
                : "The details couldn't be copied.";

    [RelayCommand]
    private void CloseReport() => Close(true);
}
