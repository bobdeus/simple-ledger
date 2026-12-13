using System.Windows;
using System.Windows.Threading;
using Portage.App.Reporting;
using Portage.App.ViewModels;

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
            new MainWindow(new MainViewModel(AppOptions.Parse(e.Args))).Show();
        }
        catch (Exception ex)
        {
            UnexpectedErrors.ReportNatively(ex, "Starting up", isTerminating: false);
            Shutdown(1);
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        UnexpectedErrors.Report(e.Exception, "In the window");
    }
}
