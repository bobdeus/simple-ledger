using Dapper;
using Ledger.Core.Data;
using Ledger.Core.Model;

namespace Ledger.Core.Lists;

public sealed class PaymentMethodList
{
    private readonly CompanyDatabase _db;

    internal PaymentMethodList(CompanyDatabase db) => _db = db;

    public IReadOnlyList<PaymentMethod> List(bool includeInactive = false) => _db.Read(c =>
        c.Query<(long Id, string Name, long IsActive, string? SourceListId)>(
                "SELECT id, name, is_active, qb_list_id FROM payment_method WHERE is_active = 1 OR @includeInactive ORDER BY name COLLATE NOCASE",
                new { includeInactive })
            .Select(ToPaymentMethod)
            .ToList());

    public PaymentMethod? Get(long id) => _db.Read(c =>
        c.Query<(long Id, string Name, long IsActive, string? SourceListId)>(
                "SELECT id, name, is_active, qb_list_id FROM payment_method WHERE id = @id", new { id })
            .Select(ToPaymentMethod)
            .FirstOrDefault());

    public long Save(PaymentMethod method)
    {
        var name = ListRules.RequireName(method.Name, "payment method");
        method.Id = _db.Write((c, tx) =>
        {
            if (method.Id != 0)
            {
                ListRules.RequireExists(c, tx, "payment_method", method.Id, "payment method");
            }
            ListRules.RequireUniqueName(c, tx, "payment_method", false, method.Id, name, null, "payment method");

            var args = new { method.Id, name, isActive = method.IsActive ? 1 : 0, sourceListId = DbText.NullIfBlank(method.SourceListId) };
            if (method.Id == 0)
            {
                return c.ExecuteScalar<long>(
                    "INSERT INTO payment_method (name, is_active, qb_list_id) VALUES (@name, @isActive, @sourceListId) RETURNING id", args, tx);
            }
            c.Execute("UPDATE payment_method SET name = @name, is_active = @isActive, qb_list_id = @sourceListId WHERE id = @Id", args, tx);
            return method.Id;
        });
        method.Name = name;
        return method.Id;
    }

    public void Delete(long id) => _db.Write((c, tx) =>
    {
        var name = c.ExecuteScalar<string?>("SELECT name FROM payment_method WHERE id = @id", new { id }, tx)
                   ?? throw new ValidationException("That payment method no longer exists.");
        var used = c.ExecuteScalar<long>("SELECT COUNT(DISTINCT txn_id) FROM txn_line WHERE payment_method_id = @id", new { id }, tx);
        ListRules.ThrowIfUsed(used, 0, name, "payment method", "");
        c.Execute("DELETE FROM payment_method WHERE id = @id", new { id }, tx);
    });

    public void SetActive(long id, bool isActive) => _db.Write((c, tx) =>
    {
        ListRules.RequireExists(c, tx, "payment_method", id, "payment method");
        c.Execute("UPDATE payment_method SET is_active = @a WHERE id = @id", new { id, a = isActive ? 1 : 0 }, tx);
    });

    private static PaymentMethod ToPaymentMethod((long Id, string Name, long IsActive, string? SourceListId) r) =>
        new() { Id = r.Id, Name = r.Name, IsActive = r.IsActive != 0, SourceListId = r.SourceListId };
}
