using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.Core;
using Ledger.Core.Model;

namespace Ledger.App.ViewModels;

/// <summary>The tiny "add a new name" dialog opened from a name picker.</summary>
public sealed partial class QuickContactViewModel : DialogViewModel
{
    private readonly CompanyContext _context;

    public QuickContactViewModel(CompanyContext context, string name, ContactKind kind)
    {
        _context = context;
        Name = name;
        SelectedKind = Kinds.First(k => k.Value == kind);
    }

    public override string Title => "Add a new name";
    public override string WindowAutomationId => "QuickContactWindow";
    public override double DialogWidth => 520;

    public IReadOnlyList<Option<ContactKind>> Kinds { get; } =
    [
        new("Customer (someone who pays you)", ContactKind.Customer),
        new("Vendor (someone you pay)", ContactKind.Vendor),
        new("Other", ContactKind.Other),
    ];

    [ObservableProperty]
    public partial string Name { get; set; }

    [ObservableProperty]
    public partial Option<ContactKind> SelectedKind { get; set; }

    public long? CreatedId { get; private set; }

    [RelayCommand]
    private void Save()
    {
        var contact = new Contact { Name = Name, Kind = SelectedKind.Value };
        try
        {
            CreatedId = _context.Ledger.Contacts.Save(contact);
        }
        catch (ValidationException ex)
        {
            ErrorText = ex.Message;
            return;
        }
        _context.DataChanged();
        Close(true);
    }
}
