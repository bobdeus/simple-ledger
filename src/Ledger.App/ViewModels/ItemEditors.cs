using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.Core;
using Ledger.Core.Model;
using Ledger.Core.Transactions;

namespace Ledger.App.ViewModels;

/// <summary>Base for the small list-item editors: Save runs the core's validation and shows its message in the banner.</summary>
public abstract partial class ItemEditorViewModel(CompanyContext context) : DialogViewModel
{
    protected CompanyContext Context { get; } = context;

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial bool IsActive { get; set; } = true;

    private static readonly HashSet<string> NotEdits = [nameof(ErrorText), nameof(IsBusy), nameof(BusyText), "ParentOptions"];
    private bool _tracking;
    private bool _dirty;

    protected abstract void SaveItem();

    /// <summary>Called at the end of each editor's constructor: changes from then on count as unsaved edits.</summary>
    protected void StartTracking() => _tracking = true;

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_tracking && e.PropertyName is { } name && !NotEdits.Contains(name))
        {
            _dirty = true;
        }
    }

    public override bool ConfirmClose() =>
        !_dirty || Context.Services.Confirm("Close without saving?",
            "You have changes that aren't saved yet. If you close now, they will be lost.", "Close without saving", "Keep editing", dangerous: true);

    [RelayCommand]
    private void Save()
    {
        try
        {
            SaveItem();
        }
        catch (ValidationException ex)
        {
            ErrorText = ex.Message;
            return;
        }
        Close(true);
    }

    /// <summary>Parents to offer: none, or any item except this one and those beneath it.</summary>
    protected static List<Option<long?>> ParentChoices(IEnumerable<(long Id, string FullName, long? ParentId)> items, long selfId, string noneLabel)
    {
        var list = items.ToList();
        var excluded = new HashSet<long>();
        if (selfId != 0)
        {
            excluded.Add(selfId);
            bool added;
            do
            {
                added = false;
                foreach (var item in list.Where(i => i.ParentId is { } p && excluded.Contains(p) && !excluded.Contains(i.Id)))
                {
                    excluded.Add(item.Id);
                    added = true;
                }
            }
            while (added);
        }
        return [new(noneLabel, null), .. list.Where(i => !excluded.Contains(i.Id)).Select(i => new Option<long?>(i.FullName, i.Id))];
    }
}

public sealed partial class ContactEditorViewModel : ItemEditorViewModel
{
    private readonly Contact _contact;

    public ContactEditorViewModel(CompanyContext context, Contact? existing) : base(context)
    {
        _contact = existing ?? new Contact { Kind = ContactKind.Vendor };
        Name = _contact.Name;
        IsActive = _contact.IsActive;
        SelectedKind = Kinds.First(k => k.Value == _contact.Kind);
        Address = _contact.Address;
        City = _contact.City;
        State = _contact.State;
        PostalCode = _contact.PostalCode;
        StartTracking();
    }

    public override string Title => _contact.Id == 0 ? "New Name" : "Edit Name";
    public override string WindowAutomationId => "NameEditorWindow";

    public IReadOnlyList<Option<ContactKind>> Kinds { get; } =
    [
        new("Customer", ContactKind.Customer),
        new("Vendor", ContactKind.Vendor),
        new("Employee", ContactKind.Employee),
        new("Other", ContactKind.Other),
    ];

    [ObservableProperty]
    public partial Option<ContactKind> SelectedKind { get; set; }

    [ObservableProperty]
    public partial string? Address { get; set; }

    [ObservableProperty]
    public partial string? City { get; set; }

    [ObservableProperty]
    public partial string? State { get; set; }

    [ObservableProperty]
    public partial string? PostalCode { get; set; }

    protected override void SaveItem()
    {
        _contact.Name = Name;
        _contact.Kind = SelectedKind.Value;
        _contact.Address = Address;
        _contact.City = City;
        _contact.State = State;
        _contact.PostalCode = PostalCode;
        _contact.IsActive = IsActive;
        Context.Ledger.Contacts.Save(_contact);
    }
}

public sealed partial class AccountEditorViewModel : ItemEditorViewModel
{
    private readonly Account _account;
    private readonly List<Account> _all;

    public AccountEditorViewModel(CompanyContext context, Account? existing) : base(context)
    {
        _account = existing ?? new Account { Type = AccountType.Expense };
        _all = context.Ledger.Accounts.List(includeInactive: true).ToList();
        TypeOptions = Enum.GetValues<AccountType>().Select(t => new Option<AccountType>(t.DisplayName(), t)).ToList();
        IsTypeLocked = _account.Id != 0 &&
                       context.Ledger.Transactions.Search(new TransactionFilter { AccountId = _account.Id, Limit = 0 }).TotalCount > 0;

        Name = _account.Name;
        IsActive = _account.IsActive;
        Number = _account.Number;
        Description = _account.Description;
        SelectedType = TypeOptions.First(t => t.Value == _account.Type);
        SelectedParent = ParentOptions.FirstOrDefault(p => p.Value == _account.ParentId) ?? ParentOptions[0];
        StartTracking();
    }

    public override string Title => _account.Id == 0 ? "New Account" : "Edit Account";
    public override string WindowAutomationId => "AccountEditorWindow";

    public IReadOnlyList<Option<AccountType>> TypeOptions { get; }

    public bool IsTypeLocked { get; }
    public bool IsTypeEditable => !IsTypeLocked;
    public string TypeLockedNote => "The type can't be changed because this account already has transactions.";

    [ObservableProperty]
    public partial Option<AccountType> SelectedType { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<Option<long?>> ParentOptions { get; private set; } = [];

    [ObservableProperty]
    public partial Option<long?>? SelectedParent { get; set; }

    [ObservableProperty]
    public partial string? Number { get; set; }

    [ObservableProperty]
    public partial string? Description { get; set; }

    // A sub-account must be the same type as its parent, so the choices follow the type.
    partial void OnSelectedTypeChanged(Option<AccountType> value)
    {
        var parentId = SelectedParent?.Value;
        ParentOptions = ParentChoices(_all.Where(a => a.Type == value.Value).Select(a => (a.Id, a.FullName, a.ParentId)), _account.Id,
            "(None: this is a main account)");
        SelectedParent = ParentOptions.FirstOrDefault(p => p.Value == parentId) ?? ParentOptions[0];
    }

    protected override void SaveItem()
    {
        _account.Name = Name;
        _account.Type = SelectedType.Value;
        _account.ParentId = SelectedParent?.Value;
        _account.Number = Number;
        _account.Description = Description;
        _account.IsActive = IsActive;
        Context.Ledger.Accounts.Save(_account);
    }
}

public sealed partial class ClassEditorViewModel : ItemEditorViewModel
{
    private readonly LedgerClass _class;

    public ClassEditorViewModel(CompanyContext context, LedgerClass? existing) : base(context)
    {
        _class = existing ?? new LedgerClass();
        Name = _class.Name;
        IsActive = _class.IsActive;
        ParentOptions = ParentChoices(context.Ledger.Classes.List(includeInactive: true).Select(c => (c.Id, c.FullName, c.ParentId)), _class.Id,
            "(None: this is a main class)");
        SelectedParent = ParentOptions.FirstOrDefault(p => p.Value == _class.ParentId) ?? ParentOptions[0];
        StartTracking();
    }

    public override string Title => _class.Id == 0 ? "New Class" : "Edit Class";
    public override string WindowAutomationId => "ClassEditorWindow";

    public IReadOnlyList<Option<long?>> ParentOptions { get; }

    [ObservableProperty]
    public partial Option<long?> SelectedParent { get; set; }

    protected override void SaveItem()
    {
        _class.Name = Name;
        _class.ParentId = SelectedParent.Value;
        _class.IsActive = IsActive;
        Context.Ledger.Classes.Save(_class);
    }
}

public sealed partial class PaymentMethodEditorViewModel : ItemEditorViewModel
{
    private readonly PaymentMethod _method;

    public PaymentMethodEditorViewModel(CompanyContext context, PaymentMethod? existing) : base(context)
    {
        _method = existing ?? new PaymentMethod();
        Name = _method.Name;
        IsActive = _method.IsActive;
        StartTracking();
    }

    public override string Title => _method.Id == 0 ? "New Payment Method" : "Edit Payment Method";
    public override string WindowAutomationId => "PaymentMethodEditorWindow";

    protected override void SaveItem()
    {
        _method.Name = Name;
        _method.IsActive = IsActive;
        Context.Ledger.PaymentMethods.Save(_method);
    }
}
