using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Ledger.App.ViewModels;

/// <summary>One "What was it for?" line in the transaction editor.</summary>
public sealed partial class EditorLineViewModel : ObservableObject
{
    private readonly TransactionEditorViewModel _owner;

    internal EditorLineViewModel(TransactionEditorViewModel owner, int index)
    {
        _owner = owner;
        Index = index;
        AccountChoices = owner.CreateAccountChoices();
        ClassChoices = owner.CreateClassChoices();
        ContactChoices = owner.CreateContactChoices();
        PaymentChoices = owner.CreatePaymentChoices();
    }

    // Each line owns its lists: a searchable drop-down filters its list's default view, which would otherwise be shared.
    public List<PickItem> AccountChoices { get; }
    public List<PickItem> ClassChoices { get; }
    public List<PickItem> ContactChoices { get; private set; }
    public List<PickItem> PaymentChoices { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccountId), nameof(ClassId), nameof(AmountId), nameof(NoteId), nameof(ReceivedFromId),
        nameof(AddNameId), nameof(HowPaidId), nameof(RemoveId), nameof(Number))]
    public partial int Index { get; set; }

    public int Number => Index + 1;
    public string AccountId => $"TxnEditorLine{Index}Account";
    public string ClassId => $"TxnEditorLine{Index}Class";
    public string AmountId => $"TxnEditorLine{Index}Amount";
    public string NoteId => $"TxnEditorLine{Index}Note";
    public string ReceivedFromId => $"TxnEditorLine{Index}ReceivedFrom";
    public string AddNameId => $"TxnEditorLine{Index}AddNameButton";
    public string HowPaidId => $"TxnEditorLine{Index}HowPaid";
    public string RemoveId => $"TxnEditorLine{Index}RemoveButton";

    [ObservableProperty]
    public partial PickItem? SelectedAccount { get; set; }

    [ObservableProperty]
    public partial PickItem? SelectedClass { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddContact), nameof(AddContactText))]
    public partial PickItem? SelectedContact { get; set; }

    /// <summary>What is typed in the "Received from" box.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddContact), nameof(AddContactText))]
    public partial string? ContactText { get; set; }

    [ObservableProperty]
    public partial PickItem? SelectedPaymentMethod { get; set; }

    [ObservableProperty]
    public partial string AmountText { get; set; } = "";

    [ObservableProperty]
    public partial bool AmountError { get; private set; }

    [ObservableProperty]
    public partial string? Note { get; set; }

    [ObservableProperty]
    public partial bool CanRemove { get; internal set; }

    public decimal Amount => Formatting.TryParseAmount(AmountText, out var amount) ? amount : 0m;

    public bool IsBlank => SelectedAccount is null && Amount == 0 && string.IsNullOrWhiteSpace(Note);

    public bool CanAddContact => SelectedContact is null && TransactionEditorViewModel.IsNewName(ContactText, ContactChoices);

    public string AddContactText => $"Add “{ContactText?.Trim()}” as a new name";

    partial void OnSelectedAccountChanged(PickItem? value) => _owner.LineEdited();
    partial void OnSelectedClassChanged(PickItem? value) => _owner.LineEdited();
    partial void OnSelectedPaymentMethodChanged(PickItem? value) => _owner.LineEdited();
    partial void OnNoteChanged(string? value) => _owner.LineEdited();

    partial void OnSelectedContactChanged(PickItem? value)
    {
        _owner.LineEdited();
        if (value is not null)
        {
            _owner.SuggestForDepositLine(this, value.Id);
        }
    }

    partial void OnAmountTextChanged(string value)
    {
        AmountError = !Formatting.TryParseAmount(value, out _);
        _owner.LineEdited();
        _owner.UpdateTotal();
    }

    /// <summary>Rewrites the amount as 1,234.50 when the box is left (an unparseable entry is left alone and flagged).</summary>
    [RelayCommand]
    public void FormatAmount()
    {
        if (!string.IsNullOrWhiteSpace(AmountText) && Formatting.TryParseAmount(AmountText, out var amount))
        {
            AmountText = Formatting.AmountBox(amount);
        }
    }

    [RelayCommand]
    private void Remove() => _owner.RemoveLine(this);

    [RelayCommand]
    private void AddContact() => _owner.AddNameForLine(this);

    internal void ReplaceContactChoices(List<PickItem> choices)
    {
        ContactChoices = choices;
        OnPropertyChanged(nameof(ContactChoices));
    }

    internal void SetAmount(decimal amount) => AmountText = Formatting.AmountBox(amount);
}
