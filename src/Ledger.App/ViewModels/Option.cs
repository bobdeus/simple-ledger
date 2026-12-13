namespace Ledger.App.ViewModels;

/// <summary>A labelled choice for a drop-down.</summary>
public sealed record Option<T>(string Label, T Value)
{
    public override string ToString() => Label;
}

/// <summary>An item in a searchable picker (account, class, name, payment method).</summary>
public sealed record PickItem(long Id, string Name, bool IsActive = true)
{
    public override string ToString() => Name;
}
