using System.Windows;
using System.Windows.Threading;
using Portage.App.Reporting;
using Portage.App.ViewModels;
using Portage.Core;
using Updates.Core;

namespace Portage.App;

public partial class App : Application
{
    // Hooked before anything else runs (App.xaml is parsed after this), so no failure can end the program silently.
    static App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                UnexpectedErrors.ReportNatively(ex, "Unhandled exception on a background thread", e.IsTerminating);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            e.SetObserved();
            var ex = e.Exception.InnerExceptions.Count == 1 ? e.Exception.InnerExceptions[0] : e.Exception;
            UnexpectedErrors.Report(ex, "A background task failed");
        };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            _ = ExeSwap.CleanUpLeftoversAsync(Environment.ProcessPath);
            RememberSupportContact();
            var options = AppOptions.Parse(e.Args);
            var viewModel = new MainViewModel(options);
            new MainWindow(viewModel).Show();
            if (options.Debug) viewModel.ShowDebugLog();
            viewModel.Updates.CheckInBackground();
        }
        catch (Exception ex)
        {
            UnexpectedErrors.ReportNatively(ex, "Starting up", isTerminating: false);
            Shutdown(1);
        }
    }

    /// <summary>Saves this build's support address where a later version (perhaps built without one) will find it.</summary>
    private static void RememberSupportContact()
    {
        try
        {
            SupportContact.Remember(AppInfo.BuiltInSupportEmail, ReportStore.DataHome);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or System.IO.IOException)
        {
            // SIMPLE_LEDGER_HOME isn't a usable path; reports still go to the built-in address.
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        UnexpectedErrors.Report(e.Exception, "In the window");
    }
}
