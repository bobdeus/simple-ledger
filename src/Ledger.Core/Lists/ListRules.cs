using Dapper;
using Microsoft.Data.Sqlite;

namespace Ledger.Core.Lists;

/// <summary>Validation shared by the four lists: required names, sibling uniqueness, parent cycles and in-use checks.</summary>
internal static class ListRules
{
    public static string A(string noun) => "aeiou".Contains(char.ToLowerInvariant(noun[0])) ? "an" : "a";

    private static string Capital(string word) => char.ToUpperInvariant(word[0]) + word[1..];

    public static string RequireName(string? name, string what, bool allowColon = true)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            throw new ValidationException($"Please enter a name for the {what}.");
        }
        if (!allowColon && trimmed.Contains(':'))
        {
            throw new ValidationException($"{Capital(A(what))} {what} name can't contain a colon (:). Please choose a different name.");
        }
        return trimmed;
    }

    /// <summary>Names must be unique among items with the same parent, ignoring case.</summary>
    public static void RequireUniqueName(
        SqliteConnection connection, SqliteTransaction tx, string table, bool hasParent,
        long id, string name, long? parentId, string what)
    {
        var sql = hasParent
            ? $"SELECT name FROM {table} WHERE id <> @id AND parent_id IS @parentId"
            : $"SELECT name FROM {table} WHERE id <> @id";
        var siblings = connection.Query<string>(sql, new { id, parentId }, tx);
        if (siblings.Any(s => string.Equals(s.Trim(), name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new ValidationException(
                $"There is already {A(what)} {what} called “{name}”{(parentId is null ? "" : " in the same place")}. Please choose a different name.");
        }
    }

    /// <summary>Rejects a parent that does not exist, is the item itself, or sits underneath it.</summary>
    public static void RequireValidParent(SqliteConnection connection, SqliteTransaction tx, string table, long id, long parentId, string what)
    {
        if (id != 0 && parentId == id)
        {
            throw new ValidationException($"{Capital(A(what))} {what} can't be placed under itself.");
        }

        var parents = connection.Query<(long Id, long? ParentId)>($"SELECT id, parent_id FROM {table}", transaction: tx)
            .ToDictionary(r => r.Id, r => r.ParentId);
        if (!parents.ContainsKey(parentId))
        {
            throw new ValidationException($"The parent {what} you chose no longer exists. Please choose another.");
        }

        long? current = parentId;
        var guard = 0;
        while (current is { } c && guard++ < parents.Count)
        {
            if (c == id)
            {
                throw new ValidationException($"{Capital(A(what))} {what} can't be placed under one of its own sub-items.");
            }
            current = parents.GetValueOrDefault(c);
        }
    }

    public static void RequireExists(SqliteConnection connection, SqliteTransaction? tx, string table, long id, string what)
    {
        if (connection.ExecuteScalar<long>($"SELECT COUNT(*) FROM {table} WHERE id = @id", new { id }, tx) == 0)
        {
            throw new ValidationException($"That {what} no longer exists.");
        }
    }

    public static void ThrowIfUsed(long transactionCount, long childCount, string name, string what, string childWhat)
    {
        if (transactionCount > 0)
        {
            var count = transactionCount == 1 ? "1 transaction" : $"{transactionCount:N0} transactions";
            throw new InUseException(
                $"“{name}” can't be deleted because it is used by {count}. You can make the {what} inactive instead, which hides it from lists but keeps your history.");
        }
        if (childCount > 0)
        {
            throw new InUseException(
                $"“{name}” can't be deleted because it has {childWhat} under it. Move or delete those first, or make the {what} inactive instead.");
        }
    }
}

/// <summary>Computes "Parent:Child" names, depths and tree order for the hierarchical lists.</summary>
internal static class Hierarchy
{
    public sealed record Node(long Id, string FullName, int Depth, int Order);

    public static Dictionary<long, Node> Build(IEnumerable<(long Id, string Name, long? ParentId)> items)
    {
        var all = items.ToList();
        var children = all.ToLookup(i => i.ParentId ?? 0);
        var known = all.Select(i => i.Id).ToHashSet();
        var result = new Dictionary<long, Node>();
        var order = 0;

        void Visit((long Id, string Name, long? ParentId) item, string prefix, int depth)
        {
            if (result.ContainsKey(item.Id))
            {
                return;
            }
            var fullName = prefix.Length == 0 ? item.Name : prefix + ":" + item.Name;
            result[item.Id] = new Node(item.Id, fullName, depth, order++);
            foreach (var child in children[item.Id].OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                Visit(child, fullName, depth + 1);
            }
        }

        var roots = all.Where(i => i.ParentId is null || !known.Contains(i.ParentId.Value));
        foreach (var root in roots.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Visit(root, "", 0);
        }
        return result;
    }
}
