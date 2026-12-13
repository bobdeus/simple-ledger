using System.Windows;
using Ledger.App.Diagnostics;
using Ledger.App.Dialogs;
using Ledger.App.ViewModels;

namespace Ledger.App.Services;

/// <summary>Shows dialogs modally, owned by the main window (or by the dialog already open on top of it) and centred on it.</summary>
public sealed class DialogService : IDialogService
{
    public int ShowMessage(string title, string message, MessageTone tone, params DialogButton[] buttons)
    {
        var dialog = new MessageViewModel(title, message, tone, buttons);
        ShowDialog(dialog);
        return dialog.Result;
    }

    /// <summary>Where opened and closed dialogs are recorded for error reports.</summary>
    public ActivityTrail? Trail { get; set; }

    public bool ShowDialog(DialogViewModel dialog)
    {
        var window = new DialogWindow(dialog) { Owner = CurrentOwner() };
        var name = $"{dialog.WindowAutomationId} ({dialog.Title})";
        Trail?.DialogOpened(name);
        try
        {
            return window.ShowDialog() == true;
        }
        finally
        {
            Trail?.DialogClosed(name);
        }
    }

    private static Window? CurrentOwner()
    {
        var app = Application.Current;
        var dialogs = app.Windows.OfType<DialogWindow>().Where(w => w.IsVisible).ToList();
        var owner = dialogs.LastOrDefault() as Window ?? app.MainWindow;
        return owner is { IsVisible: true } ? owner : null;
    }
}
