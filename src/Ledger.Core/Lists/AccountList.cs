using Dapper;
using Ledger.Core.Data;
using Ledger.Core.Model;
using Microsoft.Data.Sqlite;

namespace Ledger.Core.Lists;

public sealed class AccountList
{
    private readonly CompanyDatabase _db;

    internal AccountList(CompanyDatabase db) => _db = db;

    /// <summary>Accounts in tree order (each parent followed by its sub-accounts, by name).</summary>
    public IReadOnlyList<Account> List(bool includeInactive = false) =>
        _db.Read(c => Load(c).Where(a => includeInactive || a.IsActive).ToList());

    public Account? Get(long id) => _db.Read(c => Load(c).FirstOrDefault(a => a.Id == id));

    /// <summary>Inserts or updates. Returns the id and also sets it on <paramref name="account"/>.</summary>
    public long Save(Account account)
    {
        var name = ListRules.RequireName(account.Name, "account", allowColon: false);
        account.Id = _db.Write((c, tx) =>
        {
            if (account.Id != 0)
            {
                ListRules.RequireExists(c, tx, "account", account.Id, "account");
            }
            if (account.ParentId is { } parentId)
            {
                ListRules.RequireValidParent(c, tx, "account", account.Id, parentId, "account");
                var parent = c.QuerySingle<(string Name, string Type)>(
                    "SELECT name, type FROM account WHERE id = @parentId", new { parentId }, tx);
                if (parent.Type != account.Type.ToString())
                {
                    var parentType = Enum.Parse<AccountType>(parent.Type).DisplayName();
                    throw new ValidationException(
                        $"A sub-account must be the same type as its parent. “{parent.Name}” is {ListRules.A(parentType)} {parentType} account, so “{name}” must be one too.");
                }
            }
            ListRules.RequireUniqueName(c, tx, "account", true, account.Id, name, account.ParentId, "account");
            if (account.Id != 0)
            {
                CheckTypeChange(c, tx, account, name);
            }

            var args = new
            {
                account.Id,
                name,
                type = account.Type.ToString(),
                number = DbText.NullIfBlank(account.Number),
                description = DbText.NullIfBlank(account.Description),
                account.ParentId,
                isActive = account.IsActive ? 1 : 0,
                specialType = DbText.NullIfBlank(account.SpecialType),
                sourceListId = DbText.NullIfBlank(account.SourceListId),
            };
            if (account.Id == 0)
            {
                return c.ExecuteScalar<long>(
                    """
                    INSERT INTO account (name, type, number, description, parent_id, is_active, special_type, qb_list_id)
                    VALUES (@name, @type, @number, @description, @ParentId, @isActive, @specialType, @sourceListId)
                    RETURNING id
                    """, args, tx);
            }
            c.Execute(
                """
                UPDATE account SET name = @name, type = @type, number = @number, description = @description,
                    parent_id = @ParentId, is_active = @isActive, special_type = @specialType, qb_list_id = @sourceListId
                WHERE id = @Id
                """, args, tx);
            return account.Id;
        });
        account.Name = name;
        return account.Id;
    }

    public void Delete(long id) => _db.Write((c, tx) =>
    {
        var name = c.ExecuteScalar<string?>("SELECT name FROM account WHERE id = @id", new { id }, tx)
                   ?? throw new ValidationException("That account no longer exists.");
        var used = c.ExecuteScalar<long>(
            "SELECT COUNT(*) FROM txn WHERE account_id = @id OR id IN (SELECT txn_id FROM txn_line WHERE account_id = @id)",
            new { id }, tx);
        var children = c.ExecuteScalar<long>("SELECT COUNT(*) FROM account WHERE parent_id = @id", new { id }, tx);
        ListRules.ThrowIfUsed(used, children, name, "account", "sub-accounts");
        c.Execute("DELETE FROM account WHERE id = @id", new { id }, tx);
    });

    public void SetActive(long id, bool isActive) => _db.Write((c, tx) =>
    {
        ListRules.RequireExists(c, tx, "account", id, "account");
        c.Execute("UPDATE account SET is_active = @a WHERE id = @id", new { id, a = isActive ? 1 : 0 }, tx);
    });

    private static void CheckTypeChange(SqliteConnection c, SqliteTransaction tx, Account account, string name)
    {
        var currentType = c.ExecuteScalar<string>("SELECT type FROM account WHERE id = @Id", new { account.Id }, tx);
        if (currentType == account.Type.ToString())
        {
            return;
        }
        if (c.ExecuteScalar<long>("SELECT COUNT(*) FROM posting WHERE account_id = @Id", new { account.Id }, tx) > 0)
        {
            throw new ValidationException(
                $"The type of “{name}” can't be changed because it already has transactions. You can create a new account of the type you need instead.");
        }
        if (c.ExecuteScalar<long>("SELECT COUNT(*) FROM account WHERE parent_id = @Id", new { account.Id }, tx) > 0)
        {
            throw new ValidationException(
                $"The type of “{name}” can't be changed because it has sub-accounts, which must be the same type. Move the sub-accounts first.");
        }
    }

    internal static List<Account> Load(SqliteConnection connection, SqliteTransaction? tx = null)
    {
        var rows = connection.Query<AccountRow>(
            "SELECT id, name, type, number, description, parent_id AS ParentId, is_active AS IsActive, special_type AS SpecialType, qb_list_id AS SourceListId FROM account",
            transaction: tx).ToList();
        var tree = Hierarchy.Build(rows.Select(r => (r.Id, r.Name, r.ParentId)));
        return rows
            .Select(r => new Account
            {
                Id = r.Id,
                Name = r.Name,
                Type = Enum.Parse<AccountType>(r.Type),
                Number = r.Number,
                Description = r.Description,
                ParentId = r.ParentId,
                IsActive = r.IsActive != 0,
                SpecialType = r.SpecialType,
                SourceListId = r.SourceListId,
                FullName = tree[r.Id].FullName,
                Depth = tree[r.Id].Depth,
            })
            .OrderBy(a => tree[a.Id].Order)
            .ToList();
    }

    private sealed class AccountRow
    {
        public long Id { get; init; }
        public string Name { get; init; } = "";
        public string Type { get; init; } = "";
        public string? Number { get; init; }
        public string? Description { get; init; }
        public long? ParentId { get; init; }
        public long IsActive { get; init; }
        public string? SpecialType { get; init; }
        public string? SourceListId { get; init; }
    }
}
