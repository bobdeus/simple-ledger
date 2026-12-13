using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.Core;

namespace Ledger.App.ViewModels;

public interface IListRow
{
    long Id { get; }
    string Name { get; }
    bool IsActive { get; }
}

/// <summary>The shared shape of the Names, Accounts, Classes and Payment methods screens.</summary>
public abstract partial class ListPageViewModel<TRow> : PageViewModel where TRow : class, IListRow
{
    private List<TRow> _all = [];

    protected ListPageViewModel(CompanyContext context) => Context = context;

    protected CompanyContext Context { get; }

    /// <summary>"name", "account": used in messages.</summary>
    protected abstract string ItemNoun { get; }

    public ObservableCollection<TRow> Rows { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    public partial bool ShowInactive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleActiveText))]
    [NotifyCanExecuteChangedFor(nameof(EditCommand), nameof(DeleteCommand), nameof(ToggleActiveCommand))]
    public partial TRow? SelectedRow { get; set; }

    public string ToggleActiveText => SelectedRow is { IsActive: false } ? "Make active" : "Make inactive";

    public override void Reload()
    {
        var keep = SelectedRow?.Id;
        _all = Load(ShowInactive).ToList();
        ApplyFilter();
        SelectedRow = Rows.FirstOrDefault(r => r.Id == keep);
    }

    protected abstract IEnumerable<TRow> Load(bool includeInactive);
    protected abstract bool Matches(TRow row, string text);
    protected abstract DialogViewModel CreateEditor(long? id);
    protected abstract void DeleteItem(long id);
    protected abstract void SetActive(long id, bool isActive);

    protected void ApplyFilter()
    {
        var text = SearchText.Trim();
        HomeViewModel.Fill(Rows, _all.Where(r => (text.Length == 0 || Matches(r, text)) && PassesQuickFilter(r)));
    }

    protected virtual bool PassesQuickFilter(TRow row) => true;

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnShowInactiveChanged(bool value) => Reload();

    [RelayCommand]
    private void New()
    {
        if (Context.Services.Dialogs.ShowDialog(CreateEditor(null)))
        {
            Context.DataChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Edit()
    {
        if (SelectedRow is { } row && Context.Services.Dialogs.ShowDialog(CreateEditor(row.Id)))
        {
            Context.DataChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Delete()
    {
        if (SelectedRow is not { } row)
        {
            return;
        }
        if (!Context.Services.Confirm($"Delete this {ItemNoun}?", $"Delete “{row.Name}”? This can't be undone.", "Delete", dangerous: true))
        {
            return;
        }
        try
        {
            DeleteItem(row.Id);
            Context.DataChanged();
        }
        catch (InUseException ex)
        {
            var choice = Context.Services.Dialogs.ShowMessage("Can't delete this", ex.Message, MessageTone.Warning,
                new DialogButton("Make it inactive instead", "MessageMakeInactiveButton", ButtonTone.Primary, IsDefault: true),
                new DialogButton("Cancel", "MessageCancelButton", IsCancel: true));
            if (choice == 0)
            {
                SetActive(row.Id, false);
                Context.DataChanged();
            }
        }
        catch (ValidationException ex)
        {
            Context.Services.Notify("Can't delete this", ex.Message, MessageTone.Warning);
            Reload();
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ToggleActive()
    {
        if (SelectedRow is { } row)
        {
            SetActive(row.Id, !row.IsActive);
            Context.DataChanged();
        }
    }

    private bool HasSelection() => SelectedRow is not null;
}
