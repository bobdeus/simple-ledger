using System.ComponentModel;
using System.Windows;
using Ledger.App.Dialogs;
using Ledger.App.ViewModels;

namespace Ledger.App;

public partial class MainWindow : Window, IUpdateHost
{
    private readonly ShellViewModel _shell;
    private bool _exitInProgress;
    private bool _closing;

    public MainWindow(ShellViewModel shell)
    {
        InitializeComponent();
        _shell = shell;
        DataContext = shell;
        shell.Updates.Host = this;
    }

    // A close request (title bar, taskbar, Alt+F4, Windows shutdown) never closes directly: open dialogs get to ask
    // about unsaved changes first, then the company is saved to the cloud (when auto-sync is on), then the app exits.
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closing)
        {
            return;
        }
        e.Cancel = true;
        if (_exitInProgress || _shell.IsBusy)
        {
            return;
        }
        _exitInProgress = true;
        // Asked after this close request has been refused, not from inside it.
        Dispatcher.BeginInvoke(ExitAsync);
    }

    private async Task ExitAsync()
    {
        try
        {
            if (!CloseDialogs())
            {
                return;
            }
            _closing = true;
            try
            {
                await _shell.CloseCompanyAsync();
            }
            catch (Exception ex)
            {
                // Closing goes ahead regardless; the user still hears what went wrong first.
                _shell.Services.ReportUnexpected(ex, "Closing Simple Ledger");
            }
            finally
            {
                Application.Current.Shutdown();
            }
        }
        finally
        {
            _exitInProgress = false;
        }
    }

    public bool CloseDialogs()
    {
        while (Application.Current.Windows.OfType<DialogWindow>().LastOrDefault(w => w.IsVisible) is { } dialog)
        {
            if (!dialog.TryCloseForExit())
            {
                return false;
            }
        }
        return true;
    }

    public void ExitNow()
    {
        _closing = true;
        Application.Current.Shutdown();
    }
}
