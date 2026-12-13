using Dapper;
using Microsoft.Data.Sqlite;

namespace Ledger.Core.Data;

/// <summary>Ordered schema scripts. A file is brought up to <see cref="CurrentVersion"/> when it is created or opened.</summary>
internal static class Schema
{
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE account (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL,
            type TEXT NOT NULL,
            number TEXT NULL,
            description TEXT NULL,
            parent_id INTEGER NULL REFERENCES account(id),
            is_active INTEGER NOT NULL DEFAULT 1,
            special_type TEXT NULL,
            qb_list_id TEXT NULL UNIQUE
        );

        CREATE TABLE class (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL,
            parent_id INTEGER NULL REFERENCES class(id),
            is_active INTEGER NOT NULL DEFAULT 1,
            qb_list_id TEXT NULL UNIQUE
        );

        CREATE TABLE contact (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL,
            kind TEXT NOT NULL,
            address TEXT NULL,
            city TEXT NULL,
            state TEXT NULL,
            postal_code TEXT NULL,
            is_active INTEGER NOT NULL DEFAULT 1,
            qb_list_id TEXT NULL UNIQUE
        );

        CREATE TABLE payment_method (
            id INTEGER PRIMARY KEY,
            name TEXT NOT NULL,
            is_active INTEGER NOT NULL DEFAULT 1,
            qb_list_id TEXT NULL UNIQUE
        );

        CREATE TABLE txn (
            id INTEGER PRIMARY KEY,
            type TEXT NOT NULL,
            account_id INTEGER NOT NULL REFERENCES account(id),
            contact_id INTEGER NULL REFERENCES contact(id),
            date TEXT NOT NULL,
            number TEXT NULL,
            memo TEXT NULL,
            total_cents INTEGER NOT NULL,
            created_at TEXT NOT NULL,
            modified_at TEXT NOT NULL,
            qb_txn_id TEXT NULL UNIQUE
        );

        CREATE TABLE txn_line (
            id INTEGER PRIMARY KEY,
            txn_id INTEGER NOT NULL REFERENCES txn(id) ON DELETE CASCADE,
            line_no INTEGER NOT NULL,
            account_id INTEGER NOT NULL REFERENCES account(id),
            contact_id INTEGER NULL REFERENCES contact(id),
            class_id INTEGER NULL REFERENCES class(id),
            amount_cents INTEGER NOT NULL,
            memo TEXT NULL,
            payment_method_id INTEGER NULL REFERENCES payment_method(id),
            qb_line_id TEXT NULL
        );

        CREATE INDEX ix_txn_date ON txn(date);
        CREATE INDEX ix_txn_account ON txn(account_id);
        CREATE INDEX ix_txn_contact ON txn(contact_id);
        CREATE INDEX ix_txn_line_txn ON txn_line(txn_id);
        CREATE INDEX ix_txn_line_account ON txn_line(account_id);
        CREATE INDEX ix_txn_line_class ON txn_line(class_id);
        CREATE INDEX ix_txn_line_contact ON txn_line(contact_id);

        -- Every transaction as double-entry postings, debit positive and credit negative.
        -- This view is the single definition of the accounting rules.
        CREATE VIEW posting AS
        SELECT t.id AS txn_id, t.type AS txn_type, t.date, t.account_id, NULL AS class_id,
               CASE WHEN t.type IN ('Check', 'CardCharge') THEN -t.total_cents ELSE t.total_cents END AS amount_cents
        FROM txn t
        UNION ALL
        SELECT t.id, t.type, t.date, l.account_id, l.class_id,
               CASE WHEN t.type IN ('Check', 'CardCharge') THEN l.amount_cents ELSE -l.amount_cents END
        FROM txn_line l
        JOIN txn t ON t.id = l.txn_id;
        """,
    ];

    public static int CurrentVersion => Migrations.Length;

    public static void CreateMeta(SqliteConnection connection) =>
        connection.Execute("CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT)");

    /// <summary>Applies every script newer than the file's schema_version, each in its own transaction.</summary>
    public static void Migrate(SqliteConnection connection)
    {
        CreateMeta(connection);
        var version = int.Parse(connection.ExecuteScalar<string?>("SELECT value FROM meta WHERE key = 'schema_version'") ?? "0");
        if (version > CurrentVersion)
        {
            throw new ValidationException(
                "This company was saved by a newer version of Simple Ledger. Please update Simple Ledger on this computer, then try again.");
        }

        for (var next = version + 1; next <= CurrentVersion; next++)
        {
            using var tx = connection.BeginTransaction();
            connection.Execute(Migrations[next - 1], transaction: tx);
            connection.Execute(
                "INSERT INTO meta (key, value) VALUES ('schema_version', @v) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
                new { v = next.ToString() }, tx);
            tx.Commit();
        }
    }
}
