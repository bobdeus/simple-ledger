using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.Core;
using Ledger.Core.Sync;

namespace Ledger.App.ViewModels;

public enum SyncIndicator
{
    NotSetUp,
    Saved,
    LocalChanges,
    CloudNewer,
    Problem,
}

/// <summary>The one-line cloud status in the top bar.</summary>
public sealed partial class SyncStatusViewModel(AppServices services, CompanyLedger ledger) : ObservableObject
{
    private DateTime? _lastSavedUtc;

    [ObservableProperty]
    public partial string Text { get; private set; } = "Cloud not set up";

    /// <summary>The core's reason when the cloud couldn't be reached, shown on hover or click.</summary>
    [ObservableProperty]
    public partial string? Detail { get; private set; }

    [ObservableProperty]
    public partial SyncIndicator Indicator { get; private set; }

    [RelayCommand]
    private void ShowDetail()
    {
        if (Detail is { Length: > 0 } detail)
        {
            services.Notify(Text, detail, Indicator == SyncIndicator.Problem ? MessageTone.Warning : MessageTone.Information);
        }
    }

    /// <summary>Updates from local facts only (no network): used after every data change.</summary>
    public void RefreshLocal()
    {
        if (!services.IsSyncConfigured)
        {
            Set(SyncIndicator.NotSetUp, "Cloud not set up");
        }
        else if (ledger.IsDirty)
        {
            Set(SyncIndicator.LocalChanges, "Changes not saved to the cloud yet");
        }
        else if (Indicator is SyncIndicator.NotSetUp or SyncIndicator.LocalChanges)
        {
            SetSaved();
        }
    }

    /// <summary>Asks the cloud where things stand.</summary>
    public async Task RefreshFromCloudAsync()
    {
        var sync = services.CreateSync();
        if (sync is null)
        {
            RefreshLocal();
            return;
        }
        Apply(await Task.Run(() => sync.GetStatusAsync(ledger)));
    }

    public void Apply(SyncStatus status)
    {
        switch (status.State)
        {
            case SyncState.NotConfigured:
                Set(SyncIndicator.NotSetUp, "Cloud not set up", status.Message);
                break;
            case SyncState.UpToDate:
                _lastSavedUtc = status.Remote?.UploadedAtUtc;
                SetSaved();
                break;
            case SyncState.CloudChanges:
                Set(SyncIndicator.CloudNewer, "The cloud has newer changes");
                break;
            case SyncState.Failed:
                if (status.Error is not null)
                {
                    services.Log.Write("Checking the cloud status", status.Error);
                }
                Set(SyncIndicator.Problem, ProblemText(status.FailureKind), status.Message);
                break;
            default:
                Set(SyncIndicator.LocalChanges, "Changes not saved to the cloud yet");
                break;
        }
    }

    public void Apply(SyncResult result)
    {
        switch (result)
        {
            case SyncResult.Uploaded uploaded:
                _lastSavedUtc = uploaded.Manifest.UploadedAtUtc;
                SetSaved();
                break;
            case SyncResult.Downloaded downloaded:
                _lastSavedUtc = downloaded.Manifest.UploadedAtUtc;
                SetSaved();
                break;
            case SyncResult.Failed failed:
                Set(SyncIndicator.Problem, ProblemText(failed.Kind), failed.Reason);
                break;
            case SyncResult.NotConfigured notConfigured:
                Set(SyncIndicator.NotSetUp, "Cloud not set up", notConfigured.Reason);
                break;
            case SyncResult.Conflict:
                Set(SyncIndicator.LocalChanges, "Changes not saved to the cloud yet");
                break;
            default:
                RefreshLocal();
                break;
        }
    }

    /// <summary>The short top-bar wording; the full sentence is in <see cref="Detail"/>.</summary>
    private static string ProblemText(SyncFailureKind? kind) => kind switch
    {
        SyncFailureKind.Connection => "Couldn't reach the cloud",
        SyncFailureKind.Settings => "Cloud sync settings need checking",
        SyncFailureKind.CloudCopy => "Problem with the cloud copy",
        SyncFailureKind.LocalFile => "Couldn't sync this company",
        _ => "Cloud sync problem",
    };

    private void SetSaved() =>
        Set(SyncIndicator.Saved, _lastSavedUtc is { } when ? $"Saved to the cloud {Formatting.Friendly(when)}" : "Saved to the cloud");

    private void Set(SyncIndicator indicator, string text, string? detail = null)
    {
        Indicator = indicator;
        Text = text;
        Detail = detail;
    }
}
