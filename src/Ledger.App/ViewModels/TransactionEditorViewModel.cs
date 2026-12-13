using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.Core;
using Ledger.Core.Model;
using Ledger.Core.Transactions;

namespace Ledger.App.ViewModels;

/// <summary>Writes or edits a check, deposit, card charge or card refund. One dialog that adapts to the type.</summary>
public sealed partial class TransactionEditorViewModel : DialogViewModel
{
    private readonly CompanyContext _context;
    private readonly long _id;
    private readonly HashSet<long> _keepAccounts = [];
    private readonly HashSet<long> _keepClasses = [];
    private readonly HashSet<long> _keepContacts = [];
    private readonly HashSet<long> _keepPaymentMethods = [];
    private List<Account> _accounts = [];
    private List<LedgerClass> _classes = [];
    private List<Contact> _contacts = [];
    private List<PaymentMethod> _paymentMethods = [];
    private string? _headerMemo;
    private bool _loading = true;
    private bool _dirty;

    public TransactionEditorViewModel(CompanyContext context, TransactionType type, Transaction? existing)
    {
        _context = context;
        Type = type;
        _id = existing?.Id ?? 0;
        if (existing is not null)
        {
            _keepAccounts.Add(existing.AccountId ?? 0);
            _keepContacts.Add(existing.ContactId ?? 0);
            foreach (var line in existing.Lines)
            {
                _keepAccounts.Add(line.AccountId ?? 0);
                _keepClasses.Add(line.ClassId ?? 0);
                _keepContacts.Add(line.ContactId ?? 0);
                _keepPaymentMethods.Add(line.PaymentMethodId ?? 0);
            }
        }
        LoadLists();

        if (existing is null)
        {
            ResetForNewEntry(DateTime.Today, PreferredHeaderAccount());
        }
        else
        {
            Load(existing);
        }
        _loading = false;
    }

    public TransactionType Type { get; }
    public bool IsNew => _id == 0;
    public bool IsDeposit => Type == TransactionType.Deposit;
    public bool HasPayee => Type != TransactionType.Deposit;
    public bool HasNumber => Type == TransactionType.Check;

    /// <summary>True once anything was saved or deleted, so the caller knows to refresh.</summary>
    public bool HasSavedChanges { get; private set; }

    public override string Title => (Type, IsNew) switch
    {
        (TransactionType.Check, true) => "Write a Check",
        (TransactionType.Deposit, true) => "Record a Deposit",
        (TransactionType.CardCharge, true) => "Enter a Card Charge",
        (TransactionType.CardCredit, true) => "Enter a Card Refund",
        (TransactionType.Check, false) => "Edit Check",
        (TransactionType.Deposit, false) => "Edit Deposit",
        (TransactionType.CardCharge, false) => "Edit Card Charge",
        _ => "Edit Card Refund",
    };

    public override string Accent => Type.ToString();
    public override double DialogWidth => IsDeposit ? 1180 : 1040;
    public override double? DialogHeight => 780;
    public override string WindowAutomationId => "TxnEditorWindow";

    public string HeaderAccountLabel => Type switch
    {
        TransactionType.Check => "Bank account",
        TransactionType.Deposit => "Deposit into",
        _ => "Credit card",
    };

    public string HeaderAccountHelp => Type switch
    {
        TransactionType.Check => "Which bank account the check was written from",
        TransactionType.Deposit => "Which bank account the money went into",
        _ => "Which credit card was used",
    };

    public string PayeeLabel => Type switch
    {
        TransactionType.Check => "Pay to",
        TransactionType.CardCharge => "Bought from",
        _ => "Refund from",
    };

    public string PayeeHelp => Type switch
    {
        TransactionType.Check => "Who the check was written to",
        TransactionType.CardCharge => "The store or person you paid",
        _ => "The store or person who gave the money back",
    };

    public List<PickItem> HeaderAccounts { get; private set; } = [];
    public List<PickItem> PayeeChoices { get; private set; } = [];

    public ObservableCollection<EditorLineViewModel> Lines { get; } = [];

    [ObservableProperty]
    public partial PickItem? SelectedHeaderAccount { get; set; }

    [ObservableProperty]
    public partial DateTime? Date { get; set; }

    [ObservableProperty]
    public partial string? Number { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddPayee), nameof(AddPayeeText))]
    public partial PickItem? SelectedPayee { get; set; }

    /// <summary>What is typed in the payee box.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddPayee), nameof(AddPayeeText))]
    public partial string? PayeeText { get; set; }

    [ObservableProperty]
    public partial string? Memo { get; set; }

    [ObservableProperty]
    public partial string TotalText { get; private set; } = "Total $0.00";

    [ObservableProperty]
    public partial decimal Total { get; private set; }

    /// <summary>The automation id of the field that should get focus (set after a validation problem).</summary>
    [ObservableProperty]
    public partial string? FocusTarget { get; private set; }

    public bool CanAddPayee => SelectedPayee is null && IsNewName(PayeeText, PayeeChoices);
    public string AddPayeeText => $"Add “{PayeeText?.Trim()}” as a new name";

    partial void OnSelectedHeaderAccountChanged(PickItem? value) => MarkDirty();
    partial void OnDateChanged(DateTime? value) => MarkDirty();
    partial void OnNumberChanged(string? value) => MarkDirty();
    partial void OnMemoChanged(string? value) => MarkDirty();

    partial void OnSelectedPayeeChanged(PickItem? value)
    {
        MarkDirty();
        if (value is not null && IsNew && !_loading && Lines.Count == 1 && Lines[0].IsBlank)
        {
            ApplySuggestion(Lines[0], _context.Ledger.Transactions.SuggestFor(value.Id, Type));
        }
    }

    [RelayCommand]
    private void AddLine()
    {
        Lines.Add(new EditorLineViewModel(this, Lines.Count));
        RenumberLines();
        MarkDirty();
        FocusTarget = null;
        FocusTarget = Lines[^1].AccountId;
    }

    [RelayCommand]
    private void AddPayee()
    {
        var created = CreateName(PayeeText, IsDeposit ? ContactKind.Customer : ContactKind.Vendor);
        if (created is not null)
        {
            SelectedPayee = PayeeChoices.First(p => p.Id == created.Value);
        }
    }

    [RelayCommand]
    private void Save()
    {
        if (TrySave())
        {
            Close(true);
        }
    }

    [RelayCommand]
    private void SaveAndAddAnother()
    {
        if (TrySave())
        {
            _loading = true;
            ResetForNewEntry(Date ?? DateTime.Today, SelectedHeaderAccount);
            _loading = false;
            _dirty = false;
        }
    }

    [RelayCommand]
    private void Delete()
    {
        if (IsNew)
        {
            return;
        }
        var description = TransactionRowViewModel.Describe(Type,
            HasPayee ? SelectedPayee?.Name : DistinctLineName(), Total, Periods.ToDateOnly(Date) ?? DateOnly.FromDateTime(DateTime.Today));
        if (!_context.Services.Confirm("Delete this entry?", $"Delete {description}? This can't be undone.", "Delete", dangerous: true))
        {
            return;
        }
        try
        {
            _context.Ledger.Transactions.Delete(_id);
        }
        catch (ValidationException ex)
        {
            ErrorText = ex.Message;
            return;
        }
        HasSavedChanges = true;
        _context.DataChanged();
        Close(true);
    }

    public override bool ConfirmClose() =>
        !_dirty || _context.Services.Confirm("Close without saving?",
            "You have changes that aren't saved yet. If you close now, they will be lost.", "Close without saving", "Keep editing", dangerous: true);

    /// <summary>Validates and saves. On a problem, shows it in the banner and points focus at the field.</summary>
    public bool TrySave()
    {
        ErrorText = null;
        FocusTarget = null;

        var badAmount = Lines.FirstOrDefault(l => l.AmountError);
        if (badAmount is not null)
        {
            ErrorText = $"The amount on line {badAmount.Number} (“{badAmount.AmountText}”) isn't a number. Please type an amount like 125.00.";
            FocusTarget = badAmount.AmountId;
            return false;
        }

        var transaction = new Transaction
        {
            Id = _id,
            Type = Type,
            Date = Periods.ToDateOnly(Date),
            AccountId = SelectedHeaderAccount?.Id,
            ContactId = HasPayee ? SelectedPayee?.Id : null,
            Number = HasNumber ? Number : null,
            Memo = IsDeposit ? Memo : _headerMemo,
            Lines = Lines.Select(l => new TransactionLine
            {
                AccountId = l.SelectedAccount?.Id,
                ClassId = l.SelectedClass?.Id,
                ContactId = IsDeposit ? l.SelectedContact?.Id : null,
                PaymentMethodId = IsDeposit ? l.SelectedPaymentMethod?.Id : null,
                Amount = l.Amount,
                Memo = l.Note,
            }).ToList(),
        };

        try
        {
            _context.Ledger.Transactions.Save(transaction);
        }
        catch (ValidationException ex)
        {
            ErrorText = ex.Message;
            FocusTarget = FieldFor(ex.Message);
            return false;
        }

        HasSavedChanges = true;
        _dirty = false;
        _context.DataChanged();
        return true;
    }

    internal static bool IsNewName(string? text, IEnumerable<PickItem> choices) =>
        !string.IsNullOrWhiteSpace(text) &&
        !choices.Any(c => string.Equals(c.Name, text.Trim(), StringComparison.CurrentCultureIgnoreCase));

    internal void LineEdited() => MarkDirty();

    internal void UpdateTotal()
    {
        Total = Lines.Sum(l => l.Amount);
        TotalText = $"Total {Formatting.Money(Total)}";
    }

    internal void RemoveLine(EditorLineViewModel line)
    {
        if (Lines.Count <= 1)
        {
            return;
        }
        Lines.Remove(line);
        RenumberLines();
        UpdateTotal();
        MarkDirty();
    }

    internal void SuggestForDepositLine(EditorLineViewModel line, long contactId)
    {
        if (IsNew && !_loading && IsDeposit && line.SelectedAccount is null && line.Amount == 0)
        {
            ApplySuggestion(line, _context.Ledger.Transactions.SuggestFor(contactId, TransactionType.Deposit));
        }
    }

    internal void AddNameForLine(EditorLineViewModel line)
    {
        var created = CreateName(line.ContactText, ContactKind.Customer);
        if (created is not null)
        {
            line.SelectedContact = line.ContactChoices.First(c => c.Id == created.Value);
        }
    }

    internal List<PickItem> CreateAccountChoices()
    {
        // The most relevant types first: expenses for money going out, income for deposits.
        Func<AccountType, bool> relevant = IsDeposit ? t => t.IsIncome() : t => t.IsExpense();
        return _accounts
            .Where(a => a.IsActive || _keepAccounts.Contains(a.Id))
            .OrderBy(a => relevant(a.Type) ? 0 : 1)
            .Select(a => new PickItem(a.Id, a.FullName, a.IsActive))
            .ToList();
    }

    internal List<PickItem> CreateClassChoices() =>
        _classes.Where(c => c.IsActive || _keepClasses.Contains(c.Id)).Select(c => new PickItem(c.Id, c.FullName, c.IsActive)).ToList();

    internal List<PickItem> CreateContactChoices() =>
        _contacts.Where(c => c.IsActive || _keepContacts.Contains(c.Id)).Select(c => new PickItem(c.Id, c.Name, c.IsActive)).ToList();

    internal List<PickItem> CreatePaymentChoices() =>
        _paymentMethods.Where(p => p.IsActive || _keepPaymentMethods.Contains(p.Id)).Select(p => new PickItem(p.Id, p.Name, p.IsActive)).ToList();

    private void LoadLists()
    {
        var ledger = _context.Ledger;
        _accounts = ledger.Accounts.List(includeInactive: true).ToList();
        _classes = ledger.Classes.List(includeInactive: true).ToList();
        _contacts = ledger.Contacts.List(includeInactive: true).ToList();
        _paymentMethods = ledger.PaymentMethods.List(includeInactive: true).ToList();

        var headerType = Type.HeaderAccountType();
        HeaderAccounts = _accounts
            .Where(a => a.Type == headerType && (a.IsActive || _keepAccounts.Contains(a.Id)))
            .Select(a => new PickItem(a.Id, a.FullName, a.IsActive))
            .ToList();
        PayeeChoices = CreateContactChoices();
    }

    /// <summary>The only account of the right kind, or the one used on the most recent entry of this type.</summary>
    private PickItem? PreferredHeaderAccount()
    {
        if (HeaderAccounts.Count == 1)
        {
            return HeaderAccounts[0];
        }
        var latest = _context.Ledger.Transactions.Search(new TransactionFilter { Types = [Type], Limit = 1 }).Rows.FirstOrDefault();
        var accountId = latest is null ? null : _context.Ledger.Transactions.Get(latest.Id)?.AccountId;
        return HeaderAccounts.FirstOrDefault(a => a.Id == accountId);
    }

    private void ResetForNewEntry(DateTime date, PickItem? headerAccount)
    {
        SelectedHeaderAccount = headerAccount is null ? null : HeaderAccounts.FirstOrDefault(a => a.Id == headerAccount.Id);
        Date = date;
        Number = null;
        SelectedPayee = null;
        PayeeText = null;
        Memo = IsDeposit ? "Deposit" : null;
        _headerMemo = null;
        ErrorText = null;
        Lines.Clear();
        Lines.Add(new EditorLineViewModel(this, 0));
        RenumberLines();
        UpdateTotal();
    }

    private void Load(Transaction transaction)
    {
        SelectedHeaderAccount = HeaderAccounts.FirstOrDefault(a => a.Id == transaction.AccountId);
        Date = Periods.ToDateTime(transaction.Date);
        Number = transaction.Number;
        SelectedPayee = PayeeChoices.FirstOrDefault(p => p.Id == transaction.ContactId);
        PayeeText = SelectedPayee?.Name;
        Memo = transaction.Memo;
        _headerMemo = transaction.Memo;

        foreach (var source in transaction.Lines)
        {
            var line = new EditorLineViewModel(this, Lines.Count);
            line.SelectedAccount = line.AccountChoices.FirstOrDefault(a => a.Id == source.AccountId);
            line.SelectedClass = line.ClassChoices.FirstOrDefault(c => c.Id == source.ClassId);
            line.SelectedContact = line.ContactChoices.FirstOrDefault(c => c.Id == source.ContactId);
            line.ContactText = line.SelectedContact?.Name;
            line.SelectedPaymentMethod = line.PaymentChoices.FirstOrDefault(p => p.Id == source.PaymentMethodId);
            line.SetAmount(source.Amount);
            line.Note = source.Memo;
            Lines.Add(line);
        }
        if (Lines.Count == 0)
        {
            Lines.Add(new EditorLineViewModel(this, 0));
        }
        RenumberLines();
        UpdateTotal();
    }

    private void ApplySuggestion(EditorLineViewModel line, EntrySuggestion? suggestion)
    {
        if (suggestion is null)
        {
            return;
        }
        line.SelectedAccount = line.AccountChoices.FirstOrDefault(a => a.Id == suggestion.AccountId);
        line.SelectedClass = line.ClassChoices.FirstOrDefault(c => c.Id == suggestion.ClassId);
        line.SetAmount(suggestion.Amount);
        line.Note = suggestion.Memo;
    }

    /// <summary>Opens the small "new name" dialog. Returns the new contact's id, after adding it to every name picker.</summary>
    private long? CreateName(string? text, ContactKind defaultKind)
    {
        var dialog = new QuickContactViewModel(_context, text?.Trim() ?? "", defaultKind);
        if (!_context.Services.Dialogs.ShowDialog(dialog) || dialog.CreatedId is not { } id)
        {
            return null;
        }
        _contacts = _context.Ledger.Contacts.List(includeInactive: true).ToList();
        _keepContacts.Add(id);
        var payee = SelectedPayee;
        PayeeChoices = CreateContactChoices();
        OnPropertyChanged(nameof(PayeeChoices));
        SelectedPayee = payee is null ? null : PayeeChoices.FirstOrDefault(p => p.Id == payee.Id);
        foreach (var line in Lines)
        {
            var selected = line.SelectedContact;
            line.ReplaceContactChoices(CreateContactChoices());
            line.SelectedContact = selected is null ? null : line.ContactChoices.FirstOrDefault(c => c.Id == selected.Id);
        }
        return id;
    }

    private string? DistinctLineName()
    {
        var names = Lines.Select(l => l.SelectedContact?.Name).Where(n => n is not null).Distinct().ToList();
        return names.Count == 1 ? names[0] : null;
    }

    private void RenumberLines()
    {
        for (var i = 0; i < Lines.Count; i++)
        {
            Lines[i].Index = i;
            Lines[i].CanRemove = Lines.Count > 1;
        }
    }

    private void MarkDirty()
    {
        if (!_loading)
        {
            _dirty = true;
        }
    }

    /// <summary>Maps a core validation message to the field it is about, so focus can go there.</summary>
    private string? FieldFor(string message)
    {
        if (message.Contains("date", StringComparison.OrdinalIgnoreCase))
        {
            return "TxnEditorDate";
        }
        if (message.Contains("who ", StringComparison.OrdinalIgnoreCase))
        {
            return "TxnEditorPayee";
        }
        var line = Regex.Match(message, @"Line (\d+)");
        if (line.Success)
        {
            // The core numbers lines after dropping blank ones (zero amount, no account), so map back to the screen.
            var kept = Lines.Where(l => !(l.Amount == 0 && l.SelectedAccount is null)).ToList();
            var index = int.Parse(line.Groups[1].Value) - 1;
            return index < kept.Count ? kept[index].AccountId : null;
        }
        if (message.Contains("at least one line", StringComparison.OrdinalIgnoreCase) || message.Contains("total", StringComparison.OrdinalIgnoreCase))
        {
            return Lines[0].AmountId;
        }
        if (message.Contains("account", StringComparison.OrdinalIgnoreCase))
        {
            return "TxnEditorHeaderAccount";
        }
        return null;
    }
}
