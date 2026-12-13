using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.Core.Sync;

namespace Ledger.App.ViewModels;

/// <summary>A message with one to three buttons. The WPF dialog service shows this for every confirmation, error and notice.</summary>
public sealed partial class MessageViewModel(string title, string message, MessageTone tone, IReadOnlyList<DialogButton> buttons) : DialogViewModel
{
    public override string Title => title;
    public override string WindowAutomationId => "MessageDialog";
    public override double DialogWidth => 600;

    public string Message => message;
    public MessageTone Tone => tone;
    public IReadOnlyList<DialogButton> Buttons => buttons;

    /// <summary>The index of the button pressed, or -1.</summary>
    public int Result { get; private set; } = -1;

    /// <summary>For a real failure: offers a quiet "Email this report" that leaves the message open.</summary>
    public FailureReport? Report { get; init; }

    [RelayCommand]
    private void Choose(DialogButton button)
    {
        Result = buttons.ToList().IndexOf(button);
        Close(true);
    }
}

/// <summary>Asks for one line of text: a new company's name, or a new name for a company.</summary>
public sealed partial class TextPromptViewModel(string title, string prompt, string help, string initial, string confirmText,
    string automationId, Func<string, string?> onConfirm) : DialogViewModel
{
    public override string Title => title;
    public override string WindowAutomationId => automationId;
    public override double DialogWidth => 560;

    public string Prompt => prompt;
    public string Help => help;
    public string ConfirmText => confirmText;

    [ObservableProperty]
    public partial string Text { get; set; } = initial;

    /// <summary>Runs the action; a returned message is shown in the banner and the dialog stays open.</summary>
    [RelayCommand]
    private void Confirm()
    {
        var error = onConfirm(Text);
        if (error is null)
        {
            Close(true);
        }
        else
        {
            ErrorText = error;
        }
    }
}

public sealed partial class ConflictViewModel(SyncConflict conflict) : DialogViewModel
{
    public override string Title => "Both copies have changes";
    public override string WindowAutomationId => "ConflictDialog";
    public override double DialogWidth => 680;

    public string Explanation =>
        "Changes were made on this computer, and different changes were saved to the cloud from another computer. " +
        "Only one copy can be kept. Please choose which one.";

    public string CloudText => $"Saved from {conflict.CloudMachineName} {Formatting.Friendly(conflict.CloudUploadedAtUtc)}.";

    public string LocalText => conflict.LocalLastChangedUtc is { } local
        ? $"Last changed on this computer {Formatting.Friendly(local)}."
        : "Changed on this computer.";

    public string Reassurance => "Don't worry: a backup copy is kept either way, so nothing is lost for good.";

    public ConflictChoice? Choice { get; private set; }

    [RelayCommand]
    private void KeepThisComputer()
    {
        Choice = ConflictChoice.KeepThisComputer;
        Close(true);
    }

    [RelayCommand]
    private void KeepCloud()
    {
        Choice = ConflictChoice.KeepCloud;
        Close(true);
    }
}

public sealed record RemoteCompanyItem(string Id, string Name, string Detail);

/// <summary>"Get a company from the cloud": the cloud's companies that aren't on this computer.</summary>
public sealed partial class CloudCompaniesViewModel : DialogViewModel
{
    private readonly AppServices _services;

    public CloudCompaniesViewModel(AppServices services)
    {
        _services = services;
        LoadTask = LoadAsync();
    }

    public override string Title => "Get a company from the cloud";
    public override string WindowAutomationId => "CloudCompaniesWindow";
    public override double DialogWidth => 640;

    public Task LoadTask { get; }

    public ObservableCollection<RemoteCompanyItem> Companies { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand))]
    public partial RemoteCompanyItem? SelectedCompany { get; set; }

    [ObservableProperty]
    public partial string? EmptyText { get; private set; }

    public string? DownloadedCompanyId { get; private set; }

    private async Task LoadAsync()
    {
        var sync = _services.CreateSync();
        if (sync is null)
        {
            ErrorText = _services.SyncNotSetUpMessage;
            return;
        }
        _services.Trail.Action("Looking for companies in the cloud");
        BusyText = "Looking in the cloud…";
        IsBusy = true;
        try
        {
            var result = await Task.Run(() => sync.ListRemoteCompaniesAsync());
            if (!result.Succeeded)
            {
                ShowFailure(_services.Failure("Couldn't list the companies in the cloud", result.Error!, result.Exception, "Get a company from the cloud"));
                return;
            }
            foreach (var company in result.Companies.Where(c => !c.IsOnThisComputer))
            {
                var m = company.Manifest;
                Companies.Add(new RemoteCompanyItem(m.CompanyId, m.CompanyName, $"Saved from {m.MachineName} {Formatting.Friendly(m.UploadedAtUtc)}"));
            }
            SelectedCompany = Companies.FirstOrDefault();
            EmptyText = Companies.Count == 0 ? "Every company in the cloud is already on this computer." : null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanDownload))]
    private async Task DownloadAsync()
    {
        if (SelectedCompany is not { } company || _services.CreateSync() is not { } sync)
        {
            return;
        }
        ErrorText = null;
        BusyText = "Downloading…";
        IsBusy = true;
        _services.Trail.Action("Downloading a company from the cloud");
        try
        {
            var result = await Task.Run(() => sync.DownloadNewAsync(company.Id));
            if (result is SyncResult.Downloaded)
            {
                DownloadedCompanyId = company.Id;
                Close(true);
            }
            else if (result is SyncResult.Failed failed)
            {
                ShowFailure(_services.Failure("Couldn't download a company", failed.Reason, failed.Error, "Downloading a company from the cloud"));
            }
            else
            {
                ErrorText = result.Message;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanDownload() => SelectedCompany is not null;
}
