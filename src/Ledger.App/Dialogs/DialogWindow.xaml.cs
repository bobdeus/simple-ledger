using System.Windows;
using System.Windows.Automation;
using Ledger.App.ViewModels;

namespace Ledger.App.Dialogs;

/// <summary>The one modal window every dialog is shown in; the view model decides its content, size and title.</summary>
public partial class DialogWindow : Window
{
    private readonly DialogViewModel _viewModel;
    private bool _closingFromViewModel;

    public DialogWindow(DialogViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        Title = viewModel.Title;
        AutomationProperties.SetAutomationId(this, viewModel.WindowAutomationId);

        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(viewModel.DialogWidth, workArea.Width - 40);
        MaxHeight = workArea.Height - 40;
        if (viewModel.DialogHeight is { } height)
        {
            Height = Math.Min(height, workArea.Height - 40);
            MinHeight = Math.Min(480, Height);
        }
        else
        {
            SizeToContent = SizeToContent.Height;
        }
        MinWidth = Math.Min(480, Width);

        viewModel.CloseRequested += OnCloseRequested;
        Closing += OnClosing;
    }

    /// <summary>
    /// Brings the dialog to the front and asks its own "unsaved changes" question. Closes it (as cancelled) and returns
    /// true unless the user chose to keep it open.
    /// </summary>
    public bool TryCloseForExit()
    {
        Activate();
        if (!_viewModel.ConfirmClose())
        {
            return false;
        }
        OnCloseRequested(false);
        return true;
    }

    private void OnCloseRequested(bool result)
    {
        _closingFromViewModel = true;
        _viewModel.CloseRequested -= OnCloseRequested;
        DialogResult = result;
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_closingFromViewModel && !_viewModel.ConfirmClose())
        {
            e.Cancel = true;
        }
    }
}
