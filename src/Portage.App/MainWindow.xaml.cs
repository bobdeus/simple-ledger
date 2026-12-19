using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Portage.App.ViewModels;

namespace Portage.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _stopping;
    private bool _readyToClose;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        viewModel.Connection.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ConnectionViewModel.State)) ShowActiveStep(); };
        viewModel.Export.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ExportViewModel.IsRunning) or nameof(ExportViewModel.HasFinished)) ShowActiveStep();
        };
    }

    /// <summary>Backstop for small windows: scrolls whatever the user needs next into view once layout has settled.</summary>
    private void ShowActiveStep() =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            FrameworkElement target = _viewModel.Connection.IsConnected ? ExportActions : Step1Card;
            target.BringIntoView();
        });

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_readyToClose || !_viewModel.Export.IsRunning) return;

        // Never close mid-export: stop it first so the summary is written and QuickBooks is released cleanly.
        e.Cancel = true;
        if (_stopping) return;
        var answer = MessageBox.Show(this, "The export is still running. Stop it and close?", "Portage",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        _stopping = true;
        var stop = _viewModel.Export.StopAsync();
        if (stop.IsCompleted)
        {
            // The export ended while the prompt was open; let this close go ahead (Close() is not allowed in here).
            e.Cancel = false;
            return;
        }
        await stop;
        _readyToClose = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.CloseDebugLog();
        _viewModel.Dispose();
        base.OnClosed(e);
    }

    private void OnLogTextChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();
}
