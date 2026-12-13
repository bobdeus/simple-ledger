using Dapper;
using Microsoft.Data.Sqlite;

namespace Ledger.Core.Data;

internal static class MetaKeys
{
    public const string CompanyId = "company_id";
    public const string CompanyName = "company_name";
    public const string SchemaVersion = "schema_version";
    public const string CreatedAt = "created_at";
    public const string Revision = "revision";
    public const string Dirty = "dirty";
    public const string BaseSnapshotId = "base_snapshot_id";
    public const string LastModifiedAt = "last_modified_at";
}

/// <summary>
/// One company file. Every operation opens and closes its own connection so the file is never held open
/// (sync replaces it wholesale), and every data change goes through <see cref="Write{T}"/>.
/// </summary>
internal sealed class CompanyDatabase(string filePath)
{
    public string FilePath { get; } = filePath;

    public SqliteConnection Open(bool readOnly = false) => OpenFile(FilePath, readOnly);

    public static SqliteConnection OpenFile(string path, bool readOnly = false)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            ForeignKeys = true,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
        };
        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        if (!readOnly)
        {
            connection.Execute("PRAGMA journal_mode=DELETE");
        }
        return connection;
    }

    public T Read<T>(Func<SqliteConnection, T> query)
    {
        using var connection = Open();
        return query(connection);
    }

    /// <summary>The single path for data changes: one SQLite transaction that also bumps the revision and marks the file dirty.</summary>
    public T Write<T>(Func<SqliteConnection, SqliteTransaction, T> change)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        var result = change(connection, tx);
        MarkChanged(connection, tx);
        tx.Commit();
        return result;
    }

    public void Write(Action<SqliteConnection, SqliteTransaction> change) =>
        Write((c, t) => { change(c, t); return 0; });

    public static void MarkChanged(SqliteConnection connection, SqliteTransaction tx)
    {
        connection.Execute(
            """
            UPDATE meta SET value = CAST(CAST(value AS INTEGER) + 1 AS TEXT) WHERE key = 'revision';
            UPDATE meta SET value = '1' WHERE key = 'dirty';
            INSERT INTO meta (key, value) VALUES ('last_modified_at', @now)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """,
            new { now = DbText.Now() }, tx);
    }

    /// <summary>
    /// Sync bookkeeping, deliberately outside <see cref="Write{T}"/> because it is not a data change. The file stays dirty
    /// if anything changed after the snapshot was taken.
    /// </summary>
    public void RecordUploadedSnapshot(string snapshotId, long snapshotRevision)
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        SetMeta(connection, MetaKeys.BaseSnapshotId, snapshotId, tx);
        connection.Execute(
            "UPDATE meta SET value = '0' WHERE key = 'dirty' AND (SELECT value FROM meta WHERE key = 'revision') = @revision",
            new { revision = snapshotRevision.ToString() }, tx);
        tx.Commit();
    }

    public string? GetMeta(string key) => Read(c => GetMeta(c, key));

    public static string? GetMeta(SqliteConnection connection, string key, SqliteTransaction? tx = null) =>
        connection.ExecuteScalar<string?>("SELECT value FROM meta WHERE key = @key", new { key }, tx);

    public static void SetMeta(SqliteConnection connection, string key, string value, SqliteTransaction? tx = null) =>
        connection.Execute(
            "INSERT INTO meta (key, value) VALUES (@key, @value) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            new { key, value }, tx);

    public static Dictionary<string, string> ReadAllMeta(SqliteConnection connection) =>
        connection.Query<(string Key, string? Value)>("SELECT key, value FROM meta")
            .ToDictionary(r => r.Key, r => r.Value ?? "");

    /// <summary>Creates a new, empty company file at <paramref name="path"/>.</summary>
    public static void Create(string path, string companyId, string companyName)
    {
        using var connection = OpenFile(path);
        Schema.Migrate(connection);
        using var tx = connection.BeginTransaction();
        SetMeta(connection, MetaKeys.CompanyId, companyId, tx);
        SetMeta(connection, MetaKeys.CompanyName, companyName, tx);
        SetMeta(connection, MetaKeys.CreatedAt, DbText.Now(), tx);
        SetMeta(connection, MetaKeys.LastModifiedAt, DbText.Now(), tx);
        SetMeta(connection, MetaKeys.Revision, "0", tx);
        SetMeta(connection, MetaKeys.Dirty, "1", tx);
        SetMeta(connection, MetaKeys.BaseSnapshotId, "", tx);
        tx.Commit();
    }

    /// <summary>Reads the company id of a file, or null if it is not a Simple Ledger company file.</summary>
    public static string? TryReadCompanyId(string path)
    {
        try
        {
            using var connection = OpenFile(path, readOnly: true);
            return GetMeta(connection, MetaKeys.CompanyId);
        }
        catch (SqliteException)
        {
            return null;
        }
    }
}
