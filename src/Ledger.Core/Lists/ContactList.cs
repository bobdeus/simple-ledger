using Dapper;
using Ledger.Core.Data;
using Ledger.Core.Model;

namespace Ledger.Core.Lists;

/// <summary>The single list of names a transaction can be paid to or received from.</summary>
public sealed class ContactList
{
    private const string Columns =
        "id AS Id, name AS Name, kind AS Kind, address AS Address, city AS City, state AS State, postal_code AS PostalCode, is_active AS IsActive, qb_list_id AS SourceListId";

    private readonly CompanyDatabase _db;

    internal ContactList(CompanyDatabase db) => _db = db;

    public IReadOnlyList<Contact> List(bool includeInactive = false) => _db.Read(c =>
        c.Query<ContactRow>($"SELECT {Columns} FROM contact WHERE is_active = 1 OR @includeInactive ORDER BY name COLLATE NOCASE",
                new { includeInactive })
            .Select(r => r.ToContact())
            .ToList());

    public Contact? Get(long id) => _db.Read(c =>
        c.QuerySingleOrDefault<ContactRow>($"SELECT {Columns} FROM contact WHERE id = @id", new { id })?.ToContact());

    public long Save(Contact contact)
    {
        var name = ListRules.RequireName(contact.Name, "name");
        contact.Id = _db.Write((c, tx) =>
        {
            if (contact.Id != 0)
            {
                ListRules.RequireExists(c, tx, "contact", contact.Id, "name");
            }
            ListRules.RequireUniqueName(c, tx, "contact", false, contact.Id, name, null, "name");

            var args = new
            {
                contact.Id,
                name,
                kind = contact.Kind.ToString(),
                address = DbText.NullIfBlank(contact.Address),
                city = DbText.NullIfBlank(contact.City),
                state = DbText.NullIfBlank(contact.State),
                postalCode = DbText.NullIfBlank(contact.PostalCode),
                isActive = contact.IsActive ? 1 : 0,
                sourceListId = DbText.NullIfBlank(contact.SourceListId),
            };
            if (contact.Id == 0)
            {
                return c.ExecuteScalar<long>(
                    """
                    INSERT INTO contact (name, kind, address, city, state, postal_code, is_active, qb_list_id)
                    VALUES (@name, @kind, @address, @city, @state, @postalCode, @isActive, @sourceListId)
                    RETURNING id
                    """, args, tx);
            }
            c.Execute(
                """
                UPDATE contact SET name = @name, kind = @kind, address = @address, city = @city, state = @state,
                    postal_code = @postalCode, is_active = @isActive, qb_list_id = @sourceListId
                WHERE id = @Id
                """, args, tx);
            return contact.Id;
        });
        contact.Name = name;
        return contact.Id;
    }

    public void Delete(long id) => _db.Write((c, tx) =>
    {
        var name = c.ExecuteScalar<string?>("SELECT name FROM contact WHERE id = @id", new { id }, tx)
                   ?? throw new ValidationException("That name no longer exists.");
        var used = c.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM txn WHERE contact_id = @id OR id IN (SELECT txn_id FROM txn_line WHERE contact_id = @id)",
            new { id }, tx);
        ListRules.ThrowIfUsed(used, 0, name, "name", "");
        c.Execute("DELETE FROM contact WHERE id = @id", new { id }, tx);
    });

    public void SetActive(long id, bool isActive) => _db.Write((c, tx) =>
    {
        ListRules.RequireExists(c, tx, "contact", id, "name");
        c.Execute("UPDATE contact SET is_active = @a WHERE id = @id", new { id, a = isActive ? 1 : 0 }, tx);
    });

    private sealed class ContactRow
    {
        public long Id { get; init; }
        public string Name { get; init; } = "";
        public string Kind { get; init; } = "";
        public string? Address { get; init; }
        public string? City { get; init; }
        public string? State { get; init; }
        public string? PostalCode { get; init; }
        public long IsActive { get; init; }
        public string? SourceListId { get; init; }

        public Contact ToContact() => new()
        {
            Id = Id,
            Name = Name,
            Kind = Enum.Parse<ContactKind>(Kind),
            Address = Address,
            City = City,
            State = State,
            PostalCode = PostalCode,
            IsActive = IsActive != 0,
            SourceListId = SourceListId,
        };
    }
}
