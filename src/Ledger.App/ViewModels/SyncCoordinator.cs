using Ledger.Core;
using Ledger.Core.Sync;

namespace Ledger.App.ViewModels;

/// <summary>Runs a sync off the UI thread and, on a conflict, asks the user which copy to keep.</summary>
public sealed class SyncCoordinator(AppServices services)
{
    /// <returns>The final result; still a Conflict if the user cancelled the choice.</returns>
    public async Task<SyncResult> SyncAsync(CompanyLedger ledger, bool askOnConflict = true)
    {
        var sync = services.CreateSync();
        if (sync is null)
        {
            return new SyncResult.NotConfigured(services.SyncNotSetUpMessage);
        }

        services.Trail.Action("Sync started");
        var result = await Task.Run(() => sync.SyncAsync(ledger));
        if (result is SyncResult.Conflict conflict && askOnConflict)
        {
            var dialog = new ConflictViewModel(conflict.Details);
            if (services.Dialogs.ShowDialog(dialog) && dialog.Choice is { } choice)
            {
                services.Trail.Action($"Sync conflict: chose {choice}");
                result = await Task.Run(() => sync.SyncAsync(ledger, choice));
            }
        }
        services.Trail.Action(result is SyncResult.Failed failed ? $"Sync finished: failed ({failed.Kind})" : $"Sync finished: {result.GetType().Name}");
        return result;
    }
}
