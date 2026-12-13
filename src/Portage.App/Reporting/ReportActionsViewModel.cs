using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Portage.Core;

namespace Portage.App.Reporting;

/// <summary>
/// "Email this report", "Copy details" and "Show the report file" for one place in the window. Each action builds a
/// fresh report, saves it in full, copies it to the clipboard, and (for email) opens a draft with the essentials.
/// </summary>
public sealed partial class ReportActionsViewModel(Func<ReportContext> buildContext) : ObservableObject
{
    private string? _reportFile;

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private bool _canShowFile;

    private static string SendTo => AppInfo.SupportEmail.Length > 0 ? AppInfo.SupportEmail : "the person who looks after this program";

    [RelayCommand]
    private void Email()
    {
        var (context, report, now) = Build();
        var copied = ShellLauncher.TryCopy(report);
        var link = ErrorReport.BuildMailto(context, AppInfo.SupportEmail, _reportFile, now);
        if (ShellLauncher.Open(link, out var error))
        {
            StatusText = copied
                ? "Your email program should now be open with a message ready. Click on the empty line at the end, "
                  + "press Ctrl+V to paste the full details, then press Send."
                : "Your email program should now be open with a message ready. Please also attach the saved report file "
                  + "(click \"Show the report file\"), then press Send.";
            CanShowFile = _reportFile is not null;
            return;
        }

        context.Diagnostics?.Note("Opening the mail program failed: " + (error is null ? "(no detail)" : RunDiagnostics.Describe(error)));
        StatusText = copied
            ? $"Your email program couldn't be opened. The report has been copied: start a new email to {SendTo}, "
              + "click in the message, press Ctrl+V to paste it, and send it."
            : $"Your email program couldn't be opened. Please email the saved report file to {SendTo} "
              + "(click \"Show the report file\" to find it).";
        CanShowFile = _reportFile is not null;
    }

    [RelayCommand]
    private void Copy()
    {
        var (_, report, _) = Build();
        StatusText = ShellLauncher.TryCopy(report)
            ? $"The details have been copied. Paste them (Ctrl+V) into an email to {SendTo}."
            : $"The details couldn't be copied. Please email the saved report file to {SendTo} "
              + "(click \"Show the report file\" to find it).";
        CanShowFile = _reportFile is not null;
    }

    [RelayCommand]
    private void ShowFile()
    {
        if (_reportFile is null || ShellLauncher.ShowInFolder(_reportFile, out _)) return;
        StatusText = "The folder couldn't be opened. The report is saved here: " + _reportFile;
    }

    private (ReportContext Context, string Report, DateTimeOffset Now) Build()
    {
        var now = DateTimeOffset.Now;
        var context = buildContext();
        var report = ErrorReport.Build(context, now);
        _reportFile = ReportStore.Save(report, context.OutputFolder, now, out var error);
        if (_reportFile is null)
            report += $"\r\n(This report could not be saved to a file: {error?.Message})\r\n";
        return (context, report, now);
    }
}
