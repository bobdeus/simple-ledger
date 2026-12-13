using Ledger.Core;
using Ledger.Core.Model;

namespace Ledger.App.ViewModels;

/// <summary>What every page of an open company shares: the ledger, the app services, and a way to say "something changed".</summary>
public sealed class CompanyContext(CompanyLedger ledger, AppServices services, Action dataChanged, Action settingsChanged)
{
    public CompanyLedger Ledger { get; } = ledger;
    public AppServices Services { get; } = services;

    /// <summary>Call after any save or delete so the sync status and the current page refresh.</summary>
    public void DataChanged() => dataChanged();

    public void SettingsChanged() => settingsChanged();

    /// <summary>Opens the editor for a new transaction. Returns true when something was saved.</summary>
    public bool NewTransaction(TransactionType type) => ShowEditor(new TransactionEditorViewModel(this, type, null));

    /// <summary>Opens the editor for an existing transaction. Returns true when it was saved or deleted.</summary>
    public bool EditTransaction(long id)
    {
        var transaction = Ledger.Transactions.Get(id);
        if (transaction is null)
        {
            Services.Notify("Not found", "That entry no longer exists. It may have been deleted.");
            DataChanged();
            return false;
        }
        return ShowEditor(new TransactionEditorViewModel(this, transaction.Type, transaction));
    }

    private bool ShowEditor(TransactionEditorViewModel editor)
    {
        Services.Dialogs.ShowDialog(editor);
        return editor.HasSavedChanges;
    }
}
