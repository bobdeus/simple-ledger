using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ledger.App.ViewModels;

/// <summary>Base for anything shown in a modal dialog window.</summary>
public abstract partial class DialogViewModel : ObservableObject
{
    public abstract string Title { get; }

    /// <summary>Colour key for the band across the top: a transaction type name, or "Neutral".</summary>
    public virtual string Accent => "Neutral";

    public virtual double DialogWidth => 560;

    /// <summary>Null sizes the dialog to its content.</summary>
    public virtual double? DialogHeight => null;

    /// <summary>The automation id given to the dialog window itself.</summary>
    public abstract string WindowAutomationId { get; }

    public event Action<bool>? CloseRequested;

    /// <summary>A problem to show in the red banner at the top, in the core's own words.</summary>
    [ObservableProperty]
    public partial string? ErrorText { get; set; }

    /// <summary>Set alongside <see cref="ErrorText"/> when the problem is a real failure, so the banner offers "Email this report".</summary>
    [ObservableProperty]
    public partial FailureReport? Failure { get; private set; }

    partial void OnErrorTextChanged(string? value)
    {
        if (value != Failure?.Message)
        {
            Failure = null;
        }
    }

    /// <summary>Shows a real failure in the banner, with the "Email this report" action.</summary>
    protected void ShowFailure(FailureReport failure)
    {
        Failure = failure;
        ErrorText = failure.Message;
    }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? BusyText { get; set; }

    /// <summary>Asked when the user closes the window themselves (Escape, the X). Return false to keep it open.</summary>
    public virtual bool ConfirmClose() => true;

    [RelayCommand]
    private void Cancel()
    {
        if (ConfirmClose())
        {
            Close(false);
        }
    }

    protected void Close(bool result) => CloseRequested?.Invoke(result);
}
