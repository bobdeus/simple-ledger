using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Ledger.App.Diagnostics;
using Ledger.App.Services;
using Ledger.App.ViewModels;
using Ledger.Core;
using Updates.Core;

namespace Ledger.App;

public partial class App : Application
{
    private AppServices? _services;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            await StartAsync(e.Args);
        }
        catch (Exception ex) when (MainWindow is not { IsVisible: true })
        {
            // Nothing is on screen yet to show a dialog over, so this is the native message box.
            StartupFailed("Simple Ledger couldn't start because of a problem it didn't expect.", ex);
        }
        catch (Exception ex)
        {
            _services!.ReportUnexpected(ex, "Starting up");
        }
    }

    private async Task StartAsync(string[] args)
    {
        var paths = new AppPaths(ResolveDataFolder(args));
        if (DataFolderProblem(paths) is { } problem)
        {
            StartupFailed(
                $"Simple Ledger can't use its data folder ({paths.Root}). {FailureText.ForFile(problem, "its data folder") ?? problem.Message} " +
                "If the folder is on a USB drive or a network folder, please connect it, then start Simple Ledger again.",
                problem, dataFolderBroken: true);
            return;
        }
        _ = ExeSwap.CleanUpLeftoversAsync(Environment.ProcessPath);
        SupportContact.Remember(AppInfo.SupportEmail, paths.Root);

        var dialogs = new DialogService();
        var services = new AppServices(paths, dialogs, new PlatformService());
        _services = services;
        dialogs.Trail = services.Trail;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnFatalException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            services.Log.Write("Background task (unobserved)", args.Exception);
            args.SetObserved();
        };
        EventManager.RegisterClassHandler(typeof(ButtonBase), ButtonBase.ClickEvent, new RoutedEventHandler(RecordClick));
        EventManager.RegisterClassHandler(typeof(MenuItem), MenuItem.ClickEvent, new RoutedEventHandler(RecordClick));

        // Logging off or shutting down goes through the main window's close, so unsaved entries are asked about first.
        SessionEnding += (_, sessionArgs) =>
        {
            if (Windows.OfType<Dialogs.DialogWindow>().Any(w => w.IsVisible))
            {
                sessionArgs.Cancel = true;
                MainWindow?.Close();
            }
        };

        var settingsProblem = services.Settings.CheckAtStartup();
        var shell = new ShellViewModel(services, args);
        MainWindow = new MainWindow(shell);
        MainWindow.Show();
        shell.Updates.CheckInBackground();
        if (settingsProblem is not null)
        {
            services.NotifyFailure("Your settings couldn't be read",
                "Simple Ledger's settings file couldn't be read, so it started with the standard settings. Your companies aren't affected. " +
                (settingsProblem.KeptCopyPath is { } kept ? $"The old settings file was kept as {Path.GetFileName(kept)} in the data folder. " : "") +
                "If you use cloud sync, please enter its settings again in Settings.",
                settingsProblem.Error, "Reading settings at startup");
        }
        try
        {
            await shell.StartAsync();
        }
        catch (Exception ex)
        {
            services.ReportUnexpected(ex, "Opening the last company at startup");
            shell.ShowPicker();
        }
    }

    /// <summary>The data folder: "--data &lt;folder&gt;" on the command line, else SIMPLE_LEDGER_HOME, else the default.</summary>
    internal static string ResolveDataFolder(string[] args)
    {
        var index = Array.FindIndex(args, a => string.Equals(a, "--data", StringComparison.OrdinalIgnoreCase));
        if (index >= 0 && index + 1 < args.Length && !string.IsNullOrWhiteSpace(args[index + 1]))
        {
            return Path.GetFullPath(args[index + 1]);
        }
        var fromEnvironment = Environment.GetEnvironmentVariable("SIMPLE_LEDGER_HOME");
        return string.IsNullOrWhiteSpace(fromEnvironment) ? AppPaths.Default.Root : Path.GetFullPath(fromEnvironment);
    }

    /// <summary>Creates the data folders and proves a file can be written there; returns the failure, or null when all is well.</summary>
    private static Exception? DataFolderProblem(AppPaths paths)
    {
        try
        {
            paths.EnsureFolders();
            var probe = Path.Combine(paths.TempFolder, $"write-test-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return ex;
        }
    }

    private void RecordClick(object sender, RoutedEventArgs e)
    {
        // The control's automation id names the action; its text could be data (a company name on a tile), so it isn't used.
        var id = AutomationProperties.GetAutomationId((DependencyObject)sender);
        _services?.Trail.Action(id is { Length: > 0 } ? $"Clicked {id}" : $"Clicked a {sender.GetType().Name}");
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        _services!.ReportUnexpected(e.Exception);
    }

    /// <summary>
    /// An exception on a background thread ends the process whatever happens here, so the report is saved and the user is
    /// told (with the native message box, which works from any thread) before it does.
    /// </summary>
    private void OnFatalException(object sender, UnhandledExceptionEventArgs e)
    {
        if (_services is not { } services)
        {
            return;
        }
        var error = e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString());
        services.Log.Write("Unhandled (background thread)", error);
        const string message = "Simple Ledger has to close because of a problem it didn't expect. Everything you had already saved is safe; an entry you were still typing may need to be entered again.";
        var report = services.Reporter.Create("Simple Ledger had to close", message, error);
        AskToEmail(message, report, services);
    }

    /// <summary>Startup failed before there was a window: tell the user natively, save a report somewhere, and offer to email it.</summary>
    private void StartupFailed(string message, Exception error, bool dataFolderBroken = false)
    {
        var services = dataFolderBroken ? null : _services;
        if (services is null)
        {
            try
            {
                // The data folder may be the problem, so the report goes to the temp folder.
                services = new AppServices(FallbackPaths(), new DialogService(), new PlatformService());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(message, "Simple Ledger", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }
        }
        services.Log.Write("Starting up", error);
        var report = services.Reporter.Create("Simple Ledger couldn't start", message, error);
        AskToEmail(message, report, services);
        Shutdown(1);
    }

    private static void AskToEmail(string message, SavedReport report, AppServices services)
    {
        var answer = MessageBox.Show(
            $"{message}{Environment.NewLine}{Environment.NewLine}Would you like to email a report about this problem? It helps get it fixed.",
            "Simple Ledger", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes);
        if (answer != MessageBoxResult.Yes || services.Reporter.Send(report, out var copied))
        {
            return;
        }
        var recipient = services.SupportEmail is { Length: > 0 } email ? email : "the person who looks after this program";
        MessageBox.Show(
            (copied
                ? $"Your email program couldn't be opened. The report has been copied, so you can start a new email to {recipient}, click in it and press Ctrl+V to paste the report."
                : $"Your email program couldn't be opened. Please send the report file to {recipient}.")
            + (report.FilePath is { } path ? $"{Environment.NewLine}{Environment.NewLine}The report is saved as {path}" : ""),
            "Simple Ledger", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Where a startup report goes when the data folder itself is the problem.</summary>
    private static AppPaths FallbackPaths() => new(Path.Combine(Path.GetTempPath(), "SimpleLedger"));
}
