using Dapper;
using Ledger.Core.Data;
using Ledger.Core.Model;
using Microsoft.Data.Sqlite;

namespace Ledger.Core.Lists;

public sealed class ClassList
{
    private readonly CompanyDatabase _db;

    internal ClassList(CompanyDatabase db) => _db = db;

    public IReadOnlyList<LedgerClass> List(bool includeInactive = false) =>
        _db.Read(c => Load(c).Where(x => includeInactive || x.IsActive).ToList());

    public LedgerClass? Get(long id) => _db.Read(c => Load(c).FirstOrDefault(x => x.Id == id));

    public long Save(LedgerClass item)
    {
        var name = ListRules.RequireName(item.Name, "class", allowColon: false);
        item.Id = _db.Write((c, tx) =>
        {
            if (item.Id != 0)
            {
                ListRules.RequireExists(c, tx, "class", item.Id, "class");
            }
            if (item.ParentId is { } parentId)
            {
                ListRules.RequireValidParent(c, tx, "class", item.Id, parentId, "class");
            }
            ListRules.RequireUniqueName(c, tx, "class", true, item.Id, name, item.ParentId, "class");

            var args = new { item.Id, name, item.ParentId, isActive = item.IsActive ? 1 : 0, sourceListId = DbText.NullIfBlank(item.SourceListId) };
            if (item.Id == 0)
            {
                return c.ExecuteScalar<long>(
                    "INSERT INTO class (name, parent_id, is_active, qb_list_id) VALUES (@name, @ParentId, @isActive, @sourceListId) RETURNING id",
                    args, tx);
            }
            c.Execute(
                "UPDATE class SET name = @name, parent_id = @ParentId, is_active = @isActive, qb_list_id = @sourceListId WHERE id = @Id",
                args, tx);
            return item.Id;
        });
        item.Name = name;
        return item.Id;
    }

    public void Delete(long id) => _db.Write((c, tx) =>
    {
        var name = c.ExecuteScalar<string?>("SELECT name FROM class WHERE id = @id", new { id }, tx)
                   ?? throw new ValidationException("That class no longer exists.");
        var used = c.ExecuteScalar<long>("SELECT COUNT(DISTINCT txn_id) FROM txn_line WHERE class_id = @id", new { id }, tx);
        var children = c.ExecuteScalar<long>("SELECT COUNT(*) FROM class WHERE parent_id = @id", new { id }, tx);
        ListRules.ThrowIfUsed(used, children, name, "class", "other classes");
        c.Execute("DELETE FROM class WHERE id = @id", new { id }, tx);
    });

    public void SetActive(long id, bool isActive) => _db.Write((c, tx) =>
    {
        ListRules.RequireExists(c, tx, "class", id, "class");
        c.Execute("UPDATE class SET is_active = @a WHERE id = @id", new { id, a = isActive ? 1 : 0 }, tx);
    });

    internal static List<LedgerClass> Load(SqliteConnection connection, SqliteTransaction? tx = null)
    {
        var rows = connection.Query<(long Id, string Name, long? ParentId, long IsActive, string? SourceListId)>(
            "SELECT id, name, parent_id, is_active, qb_list_id FROM class", transaction: tx).ToList();
        var tree = Hierarchy.Build(rows.Select(r => (r.Id, r.Name, r.ParentId)));
        return rows
            .Select(r => new LedgerClass
            {
                Id = r.Id,
                Name = r.Name,
                ParentId = r.ParentId,
                IsActive = r.IsActive != 0,
                SourceListId = r.SourceListId,
                FullName = tree[r.Id].FullName,
                Depth = tree[r.Id].Depth,
            })
            .OrderBy(x => tree[x.Id].Order)
            .ToList();
    }
}
