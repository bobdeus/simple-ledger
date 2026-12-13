using CommunityToolkit.Mvvm.ComponentModel;
using Ledger.Core.Model;

namespace Ledger.App.ViewModels;

public sealed record NameRow(long Id, string Name, ContactKind Kind, string Address, string City, string State, bool IsActive) : IListRow
{
    public string KindText => Formatting.KindName(Kind);
    public string StatusText => IsActive ? "" : "Inactive";
}

public sealed record AccountRow(long Id, string Name, string FullName, int Depth, AccountType Type, string Number, decimal Balance, string Description, bool IsActive) : IListRow
{
    public string TypeText => Type.DisplayName();
    public string BalanceText => Formatting.Money(Balance);
    public string StatusText => IsActive ? "" : "Inactive";
}

public sealed record ClassRow(long Id, string Name, string FullName, int Depth, bool IsActive) : IListRow
{
    public string ActiveText => IsActive ? "Yes" : "No";
}

public sealed record PaymentMethodRow(long Id, string Name, bool IsActive) : IListRow
{
    public string ActiveText => IsActive ? "Yes" : "No";
}

public sealed partial class NamesViewModel : ListPageViewModel<NameRow>
{
    public NamesViewModel(CompanyContext context) : base(context) => SelectedKindFilter = KindFilters[0];

    public override string Title => "Names";
    protected override string ItemNoun => "name";

    public IReadOnlyList<Option<ContactKind?>> KindFilters { get; } =
    [
        new("All", null),
        new("Customers", ContactKind.Customer),
        new("Vendors", ContactKind.Vendor),
        new("Other", ContactKind.Other),
    ];

    [ObservableProperty]
    public partial Option<ContactKind?> SelectedKindFilter { get; set; }

    partial void OnSelectedKindFilterChanged(Option<ContactKind?> value) => ApplyFilter();

    protected override bool PassesQuickFilter(NameRow row) => SelectedKindFilter.Value switch
    {
        null => true,
        ContactKind.Other => row.Kind is ContactKind.Other or ContactKind.Employee,
        var kind => row.Kind == kind,
    };

    protected override IEnumerable<NameRow> Load(bool includeInactive) =>
        Context.Ledger.Contacts.List(includeInactive).Select(c => new NameRow(c.Id, c.Name, c.Kind,
            (c.Address ?? "").ReplaceLineEndings(", "), c.City ?? "", c.State ?? "", c.IsActive));

    protected override bool Matches(NameRow row, string text) =>
        row.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
        row.Address.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
        row.City.Contains(text, StringComparison.CurrentCultureIgnoreCase);

    protected override DialogViewModel CreateEditor(long? id) => new ContactEditorViewModel(Context, id is { } i ? Context.Ledger.Contacts.Get(i) : null);
    protected override void DeleteItem(long id) => Context.Ledger.Contacts.Delete(id);
    protected override void SetActive(long id, bool isActive) => Context.Ledger.Contacts.SetActive(id, isActive);
}

public sealed partial class AccountsViewModel(CompanyContext context) : ListPageViewModel<AccountRow>(context)
{
    public override string Title => "Accounts";
    protected override string ItemNoun => "account";

    protected override IEnumerable<AccountRow> Load(bool includeInactive)
    {
        var balances = Context.Ledger.GetAccountBalances().ToDictionary(b => b.AccountId, b => b.Balance);
        return Context.Ledger.Accounts.List(includeInactive).Select(a => new AccountRow(a.Id, a.Name, a.FullName, a.Depth, a.Type,
            a.Number ?? "", balances.GetValueOrDefault(a.Id), a.Description ?? "", a.IsActive));
    }

    protected override bool Matches(AccountRow row, string text) =>
        row.FullName.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
        row.Number.Contains(text, StringComparison.CurrentCultureIgnoreCase) ||
        row.TypeText.Contains(text, StringComparison.CurrentCultureIgnoreCase);

    protected override DialogViewModel CreateEditor(long? id) => new AccountEditorViewModel(Context, id is { } i ? Context.Ledger.Accounts.Get(i) : null);
    protected override void DeleteItem(long id) => Context.Ledger.Accounts.Delete(id);
    protected override void SetActive(long id, bool isActive) => Context.Ledger.Accounts.SetActive(id, isActive);
}

public sealed partial class ClassesViewModel(CompanyContext context) : ListPageViewModel<ClassRow>(context)
{
    public override string Title => "Classes";
    protected override string ItemNoun => "class";

    protected override IEnumerable<ClassRow> Load(bool includeInactive) =>
        Context.Ledger.Classes.List(includeInactive).Select(c => new ClassRow(c.Id, c.Name, c.FullName, c.Depth, c.IsActive));

    protected override bool Matches(ClassRow row, string text) => row.FullName.Contains(text, StringComparison.CurrentCultureIgnoreCase);

    protected override DialogViewModel CreateEditor(long? id) => new ClassEditorViewModel(Context, id is { } i ? Context.Ledger.Classes.Get(i) : null);
    protected override void DeleteItem(long id) => Context.Ledger.Classes.Delete(id);
    protected override void SetActive(long id, bool isActive) => Context.Ledger.Classes.SetActive(id, isActive);
}

public sealed partial class PaymentMethodsViewModel(CompanyContext context) : ListPageViewModel<PaymentMethodRow>(context)
{
    public override string Title => "Payment methods";
    protected override string ItemNoun => "payment method";

    protected override IEnumerable<PaymentMethodRow> Load(bool includeInactive) =>
        Context.Ledger.PaymentMethods.List(includeInactive).Select(p => new PaymentMethodRow(p.Id, p.Name, p.IsActive));

    protected override bool Matches(PaymentMethodRow row, string text) => row.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase);

    protected override DialogViewModel CreateEditor(long? id) =>
        new PaymentMethodEditorViewModel(Context, id is { } i ? Context.Ledger.PaymentMethods.Get(i) : null);

    protected override void DeleteItem(long id) => Context.Ledger.PaymentMethods.Delete(id);
    protected override void SetActive(long id, bool isActive) => Context.Ledger.PaymentMethods.SetActive(id, isActive);
}
