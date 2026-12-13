namespace Ledger.Core.Model;

// List items are mutable classes rather than records so an edit form can bind to them two-way.

public sealed class Account
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public AccountType Type { get; set; } = AccountType.Expense;
    public string? Number { get; set; }
    public string? Description { get; set; }
    public long? ParentId { get; set; }
    public bool IsActive { get; set; } = true;
    public string? SpecialType { get; set; }
    public string? SourceListId { get; set; }

    /// <summary>"Parent:Child" at any depth. Filled in when read from the ledger.</summary>
    public string FullName { get; internal set; } = "";

    /// <summary>0 for top-level accounts, 1 for their children, and so on.</summary>
    public int Depth { get; internal set; }

    public override string ToString() => FullName.Length > 0 ? FullName : Name;
}

public sealed class LedgerClass
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public long? ParentId { get; set; }
    public bool IsActive { get; set; } = true;
    public string? SourceListId { get; set; }

    public string FullName { get; internal set; } = "";
    public int Depth { get; internal set; }

    public override string ToString() => FullName.Length > 0 ? FullName : Name;
}

public sealed class Contact
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public ContactKind Kind { get; set; } = ContactKind.Vendor;
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? PostalCode { get; set; }
    public bool IsActive { get; set; } = true;
    public string? SourceListId { get; set; }

    public override string ToString() => Name;
}

public sealed class PaymentMethod
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public string? SourceListId { get; set; }

    public override string ToString() => Name;
}
