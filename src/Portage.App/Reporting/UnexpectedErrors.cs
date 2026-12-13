using System.Windows;
using System.Windows.Threading;
using Portage.Core;

namespace Portage.App.Reporting;

/// <summary>
/// The "Something went wrong" path for failures nobody anticipated: the full detail is kept for the report, and the
/// user sees a calm dialog offering to email it. Before the window exists (or once the process is dying) a native
/// message box is used instead.
/// </summary>
public static class UnexpectedErrors
{
    private const string Heading = "Something went wrong";
    private const string Message =
        "This program ran into a problem it didn't expect. Nothing in QuickBooks was changed. "
        + "Please click \"Email this report\" so the person who looks after this program can see what happened.";

    private static bool _showing;

    /// <summary>Supplies the report context for the current window state; set once the main window exists.</summary>
    public static Func<Exception, string, ReportContext>? ContextFactory { get; set; }

    /// <summary>Records and shows an unexpected failure. Safe to call from any thread.</summary>
    public static void Report(Exception ex, string where)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || ContextFactory is null || Application.Current?.MainWindow is not { IsLoaded: true })
        {
            ReportNatively(ex, where, isTerminating: false);
            return;
        }
        dispatcher.BeginInvoke(DispatcherPriority.Normal, () => Show(ex, where));
    }

    /// <summary>For failures before the window exists or while the process is ending: save a report, offer to email it.</summary>
    public static void ReportNatively(Exception ex, string where, bool isTerminating)
    {
        var now = DateTimeOffset.Now;
        var context = new ReportContext
        {
            AppName = AppInfo.Name, AppVersion = AppInfo.Version, Summary = $"Unexpected error: {ex.GetType().Name}",
            UserMessage = isTerminating ? "The program had to close." : "The program could not start.",
            FailingStep = where, Exception = ex,
        };
        var report = ErrorReport.Build(context, now);
        var file = ReportStore.Save(report, null, now, out _);
        var text = $"{AppInfo.Name} {(isTerminating ? "had to close" : "could not start")} because of a problem it didn't expect.\n\n"
            + $"{ex.Message}\n\n"
            + (file is null ? "" : $"A report was saved here:\n{file}\n\n")
            + "Would you like to email the report to the person who looks after this program now?";
        if (!NativeMessageBox.AskYesNo(text, AppInfo.Name)) return;
        ShellLauncher.TryCopy(report);
        ShellLauncher.Open(ErrorReport.BuildMailto(context, AppInfo.SupportEmail, file, now), out _);
    }

    private static void Show(Exception ex, string where)
    {
        var context = ContextFactory!(ex, where);
        context.Diagnostics?.Failure(where, ex);
        // One dialog at a time: a failure that repeats (say, during layout) must not stack up windows.
        if (_showing) return;
        _showing = true;
        try
        {
            var dialog = new ProblemDialog(Heading, Message, new ReportActionsViewModel(() => ContextFactory!(ex, where)))
            {
                Owner = Application.Current.MainWindow,
            };
            dialog.ShowDialog();
        }
        finally
        {
            _showing = false;
        }
    }
}
