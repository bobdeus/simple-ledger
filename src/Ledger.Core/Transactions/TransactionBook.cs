using System.Globalization;
using System.Text;
using Dapper;
using Ledger.Core.Data;
using Ledger.Core.Lists;
using Ledger.Core.Model;
using Microsoft.Data.Sqlite;

namespace Ledger.Core.Transactions;

/// <summary>Checks, card charges, card refunds and deposits.</summary>
public sealed class TransactionBook
{
    private readonly CompanyDatabase _db;

    internal TransactionBook(CompanyDatabase db) => _db = db;

    public SearchResult Search(TransactionFilter filter) => _db.Read(c =>
    {
        var accounts = AccountList.Load(c);
        var classes = ClassList.Load(c).ToDictionary(x => x.Id, x => x.FullName);
        var accountNames = accounts.ToDictionary(a => a.Id, a => a.FullName);
        var (where, args) = BuildWhere(filter, accounts);

        var total = c.ExecuteScalar<int>($"SELECT COUNT(*) FROM txn t LEFT JOIN contact hc ON hc.id = t.contact_id WHERE {where}", args);
        args.Add("limit", Math.Max(filter.Limit, 0));
        var rows = c.Query<RegisterQueryRow>(
            $"""
             WITH page AS (
                 SELECT t.id FROM txn t LEFT JOIN contact hc ON hc.id = t.contact_id
                 WHERE {where}
                 ORDER BY t.date DESC, t.id DESC
                 LIMIT @limit
             )
             SELECT t.id AS Id, t.type AS Type, t.date AS Date, t.number AS Number, t.memo AS Memo,
                    t.total_cents AS TotalCents, hc.name AS Payee,
                    COUNT(DISTINCT l.account_id) AS AccountCount, MIN(l.account_id) AS AccountId,
                    COUNT(DISTINCT IFNULL(l.class_id, -1)) AS ClassCount, MIN(l.class_id) AS ClassId,
                    COUNT(DISTINCT IFNULL(l.contact_id, -1)) AS ContactCount, MIN(lc.name) AS LineContact,
                    COUNT(l.id) AS LineCount, MIN(l.memo) AS LineMemo
             FROM page p
             JOIN txn t ON t.id = p.id
             LEFT JOIN contact hc ON hc.id = t.contact_id
             LEFT JOIN txn_line l ON l.txn_id = t.id
             LEFT JOIN contact lc ON lc.id = l.contact_id
             GROUP BY t.id
             ORDER BY t.date DESC, t.id DESC
             """, args);

        var result = rows.Select(r => ToRegisterRow(r, accountNames, classes)).ToList();
        return new SearchResult(result, total);
    });

    public Transaction? Get(long id) => _db.Read(c => Load(c, id));

    /// <summary>Validates, recomputes the total from the lines, and inserts or updates (replacing all lines). Returns the id.</summary>
    public long Save(Transaction transaction)
    {
        var lines = transaction.Lines.Where(l => !(l.Amount == 0 && l.AccountId is null)).ToList();
        var total = lines.Sum(l => Money.ToCents(l.Amount));
        var isNew = transaction.Id == 0;
        var type = transaction.Type;

        if (transaction.Date is null)
        {
            throw new ValidationException("Please enter a date.");
        }
        if (transaction.AccountId is null)
        {
            throw new ValidationException(type switch
            {
                TransactionType.Check => "Please choose the bank account this check was written from.",
                TransactionType.Deposit => "Please choose the bank account this deposit went into.",
                _ => "Please choose the credit card account.",
            });
        }
        if (type.RequiresPayee() && transaction.ContactId is null)
        {
            throw new ValidationException(type switch
            {
                TransactionType.Check => "Please choose who this check was paid to.",
                TransactionType.CardCharge => "Please choose who this charge was paid to.",
                _ => "Please choose who gave this refund.",
            });
        }
        if (lines.Count == 0)
        {
            throw new ValidationException("Please enter at least one line with an account and an amount.");
        }
        var missing = lines.FindIndex(l => l.AccountId is null);
        if (missing >= 0)
        {
            throw new ValidationException($"Line {missing + 1} has no account. Please choose an account for every line.");
        }
        if (isNew && total == 0)
        {
            throw new ValidationException("The total is zero. Please enter an amount.");
        }

        var id = _db.Write((c, tx) =>
        {
            CheckReferences(c, tx, transaction, lines);
            var now = DbText.Now();
            var header = new
            {
                transaction.Id,
                type = type.ToString(),
                accountId = transaction.AccountId,
                contactId = type == TransactionType.Deposit ? null : transaction.ContactId,
                date = DbText.Date(transaction.Date.Value),
                number = DbText.NullIfBlank(transaction.Number),
                memo = DbText.NullIfBlank(transaction.Memo),
                total,
                now,
            };

            long txnId;
            if (isNew)
            {
                txnId = c.ExecuteScalar<long>(
                    """
                    INSERT INTO txn (type, account_id, contact_id, date, number, memo, total_cents, created_at, modified_at)
                    VALUES (@type, @accountId, @contactId, @date, @number, @memo, @total, @now, @now)
                    RETURNING id
                    """, header, tx);
            }
            else
            {
                var updated = c.Execute(
                    """
                    UPDATE txn SET type = @type, account_id = @accountId, contact_id = @contactId, date = @date, number = @number,
                        memo = @memo, total_cents = @total, modified_at = @now
                    WHERE id = @Id
                    """, header, tx);
                if (updated == 0)
                {
                    throw new ValidationException("This transaction no longer exists. It may have been deleted.");
                }
                c.Execute("DELETE FROM txn_line WHERE txn_id = @Id", new { transaction.Id }, tx);
                txnId = transaction.Id;
            }

            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                line.Id = c.ExecuteScalar<long>(
                    """
                    INSERT INTO txn_line (txn_id, line_no, account_id, contact_id, class_id, amount_cents, memo, payment_method_id)
                    VALUES (@txnId, @lineNo, @AccountId, @ContactId, @ClassId, @amount, @memo, @PaymentMethodId)
                    RETURNING id
                    """,
                    new
                    {
                        txnId,
                        lineNo = i + 1,
                        line.AccountId,
                        line.ContactId,
                        line.ClassId,
                        amount = Money.ToCents(line.Amount),
                        memo = DbText.NullIfBlank(line.Memo),
                        line.PaymentMethodId,
                    }, tx);
            }
            return txnId;
        });

        transaction.Id = id;
        transaction.Total = Money.FromCents(total);
        transaction.Lines = lines;
        return id;
    }

    public void Delete(long id) => _db.Write((c, tx) =>
    {
        if (c.Execute("DELETE FROM txn WHERE id = @id", new { id }, tx) == 0)
        {
            throw new ValidationException("This transaction no longer exists. It may have already been deleted.");
        }
    });

    /// <summary>
    /// Pre-fill values for a new entry: the account, class, amount and memo of the contact's most recent
    /// transaction of this type (for deposits, the most recent deposit line received from them). Null if there is none.
    /// </summary>
    public EntrySuggestion? SuggestFor(long contactId, TransactionType type) => _db.Read(c =>
    {
        if (type == TransactionType.Deposit)
        {
            return c.Query<(long AccountId, long? ClassId, long AmountCents, string? Memo)>(
                    """
                    SELECT l.account_id, l.class_id, l.amount_cents, l.memo
                    FROM txn_line l JOIN txn t ON t.id = l.txn_id
                    WHERE l.contact_id = @contactId AND t.type = 'Deposit'
                    ORDER BY t.date DESC, t.id DESC, l.line_no
                    LIMIT 1
                    """, new { contactId })
                .Select(r => new EntrySuggestion(r.AccountId, r.ClassId, Money.FromCents(r.AmountCents), r.Memo))
                .FirstOrDefault();
        }

        return c.Query<(long AccountId, long? ClassId, long TotalCents, string? Memo)>(
                """
                SELECT l.account_id, l.class_id, t.total_cents, COALESCE(t.memo, l.memo)
                FROM txn t JOIN txn_line l ON l.txn_id = t.id
                WHERE t.contact_id = @contactId AND t.type = @type
                ORDER BY t.date DESC, t.id DESC, l.line_no
                LIMIT 1
                """, new { contactId, type = type.ToString() })
            .Select(r => new EntrySuggestion(r.AccountId, r.ClassId, Money.FromCents(r.TotalCents), r.Memo))
            .FirstOrDefault();
    });

    private static void CheckReferences(SqliteConnection c, SqliteTransaction tx, Transaction transaction, List<TransactionLine> lines)
    {
        var headerType = c.ExecuteScalar<string?>("SELECT type FROM account WHERE id = @id", new { id = transaction.AccountId }, tx)
                         ?? throw new ValidationException("The account you chose no longer exists. Please choose another.");
        var required = transaction.Type.HeaderAccountType();
        if (headerType != required.ToString())
        {
            throw new ValidationException(transaction.Type switch
            {
                TransactionType.Check => "Checks must be written from a bank account. Please choose a bank account.",
                TransactionType.Deposit => "Deposits must go into a bank account. Please choose a bank account.",
                _ => "Please choose a credit card account for this entry.",
            });
        }

        RequireAll(c, tx, "account", lines.Select(l => l.AccountId),
            "One of the lines uses an account that no longer exists. Please choose another.");
        RequireAll(c, tx, "class", lines.Select(l => l.ClassId),
            "One of the lines uses a class that no longer exists. Please choose another.");
        RequireAll(c, tx, "contact", lines.Select(l => l.ContactId).Append(transaction.ContactId),
            "A name on this entry no longer exists. Please choose another.");
        RequireAll(c, tx, "payment_method", lines.Select(l => l.PaymentMethodId),
            "One of the lines uses a payment method that no longer exists. Please choose another.");
    }

    private static void RequireAll(SqliteConnection c, SqliteTransaction tx, string table, IEnumerable<long?> ids, string message)
    {
        var wanted = ids.OfType<long>().Distinct().ToList();
        if (wanted.Count > 0 && c.ExecuteScalar<int>($"SELECT COUNT(*) FROM {table} WHERE id IN @wanted", new { wanted }, tx) != wanted.Count)
        {
            throw new ValidationException(message);
        }
    }

    internal static Transaction? Load(SqliteConnection c, long id)
    {
        var header = c.QuerySingleOrDefault<(long Id, string Type, long AccountId, long? ContactId, string Date, string? Number,
            string? Memo, long TotalCents, string CreatedAt, string ModifiedAt, string? SourceTxnId)>(
            """
            SELECT id, type, account_id, contact_id, date, number, memo, total_cents, created_at, modified_at, qb_txn_id
            FROM txn WHERE id = @id
            """, new { id });
        if (header.Id == 0)
        {
            return null;
        }

        var lines = c.Query<(long Id, long AccountId, long? ContactId, long? ClassId, long AmountCents, string? Memo, long? PaymentMethodId)>(
                """
                SELECT id, account_id, contact_id, class_id, amount_cents, memo, payment_method_id
                FROM txn_line WHERE txn_id = @id ORDER BY line_no
                """, new { id })
            .Select(l => new TransactionLine
            {
                Id = l.Id,
                AccountId = l.AccountId,
                ContactId = l.ContactId,
                ClassId = l.ClassId,
                Amount = Money.FromCents(l.AmountCents),
                Memo = l.Memo,
                PaymentMethodId = l.PaymentMethodId,
            })
            .ToList();

        return new Transaction
        {
            Id = header.Id,
            Type = Enum.Parse<TransactionType>(header.Type),
            AccountId = header.AccountId,
            ContactId = header.ContactId,
            Date = DbText.ToDate(header.Date),
            Number = header.Number,
            Memo = header.Memo,
            Total = Money.FromCents(header.TotalCents),
            CreatedAtUtc = ParseTimestamp(header.CreatedAt),
            ModifiedAtUtc = ParseTimestamp(header.ModifiedAt),
            SourceTxnId = header.SourceTxnId,
            Lines = lines,
        };
    }

    private static DateTime ParseTimestamp(string text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var value)
            ? value
            : DateTime.MinValue;

    private static (string Where, DynamicParameters Args) BuildWhere(TransactionFilter filter, List<Account> accounts)
    {
        var where = new StringBuilder("1 = 1");
        var args = new DynamicParameters();

        if (filter.Types is { Count: > 0 } types)
        {
            where.Append(" AND t.type IN @types");
            args.Add("types", types.Select(t => t.ToString()).ToList());
        }
        if (filter.From is { } from)
        {
            where.Append(" AND t.date >= @from");
            args.Add("from", DbText.Date(from));
        }
        if (filter.To is { } to)
        {
            where.Append(" AND t.date <= @to");
            args.Add("to", DbText.Date(to));
        }
        if (filter.AccountId is { } accountId)
        {
            where.Append(" AND (t.account_id = @accountId OR EXISTS (SELECT 1 FROM txn_line x WHERE x.txn_id = t.id AND x.account_id = @accountId))");
            args.Add("accountId", accountId);
        }
        if (filter.ClassId is { } classId)
        {
            where.Append(" AND EXISTS (SELECT 1 FROM txn_line x WHERE x.txn_id = t.id AND x.class_id = @classId)");
            args.Add("classId", classId);
        }
        if (filter.ContactId is { } contactId)
        {
            where.Append(" AND (t.contact_id = @contactId OR EXISTS (SELECT 1 FROM txn_line x WHERE x.txn_id = t.id AND x.contact_id = @contactId))");
            args.Add("contactId", contactId);
        }

        var text = filter.Text?.Trim();
        if (!string.IsNullOrEmpty(text))
        {
            var matchingAccounts = accounts
                .Where(a => a.FullName.Contains(text, StringComparison.CurrentCultureIgnoreCase))
                .Select(a => a.Id)
                .ToList();
            args.Add("pattern", "%" + EscapeLike(text) + "%");
            args.Add("textAccounts", matchingAccounts);

            var amountClause = "";
            if (TryParseAmount(text, out var cents))
            {
                amountClause = " OR t.total_cents = @cents OR EXISTS (SELECT 1 FROM txn_line x WHERE x.txn_id = t.id AND ABS(x.amount_cents) = @cents)";
                args.Add("cents", cents);
            }

            where.Append(
                $"""
                  AND (t.memo LIKE @pattern ESCAPE '\' OR t.number LIKE @pattern ESCAPE '\' OR hc.name LIKE @pattern ESCAPE '\'
                       OR t.account_id IN @textAccounts
                       OR EXISTS (SELECT 1 FROM txn_line x LEFT JOIN contact xc ON xc.id = x.contact_id
                                  WHERE x.txn_id = t.id AND (x.memo LIKE @pattern ESCAPE '\' OR xc.name LIKE @pattern ESCAPE '\' OR x.account_id IN @textAccounts)){amountClause})
                 """);
        }
        return (where.ToString(), args);
    }

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static bool TryParseAmount(string text, out long cents)
    {
        var cleaned = text.Replace("$", "").Replace(",", "").Trim();
        if (decimal.TryParse(cleaned, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var amount))
        {
            cents = Math.Abs(Money.ToCents(amount));
            return true;
        }
        cents = 0;
        return false;
    }

    private static RegisterRow ToRegisterRow(RegisterQueryRow r, Dictionary<long, string> accounts, Dictionary<long, string> classes)
    {
        var type = Enum.Parse<TransactionType>(r.Type);
        var name = type == TransactionType.Deposit
            ? r.ContactCount > 1 ? "Multiple" : r.LineContact ?? ""
            : r.Payee ?? "";
        var account = r.AccountCount switch
        {
            0 => "",
            1 => accounts.GetValueOrDefault(r.AccountId ?? 0, ""),
            _ => "Split",
        };
        var className = r.ClassCount > 1 ? "Split" : r.ClassId is { } classId ? classes.GetValueOrDefault(classId, "") : "";
        var memo = !string.IsNullOrWhiteSpace(r.Memo) ? r.Memo : r.LineCount == 1 ? r.LineMemo ?? "" : "";
        var amount = Money.FromCents(r.TotalCents);
        return new RegisterRow(r.Id, type, DbText.ToDate(r.Date), r.Number, name, account, className, memo, amount, type.Signed(amount));
    }

    private sealed class RegisterQueryRow
    {
        public long Id { get; init; }
        public string Type { get; init; } = "";
        public string Date { get; init; } = "";
        public string? Number { get; init; }
        public string? Memo { get; init; }
        public long TotalCents { get; init; }
        public string? Payee { get; init; }
        public long AccountCount { get; init; }
        public long? AccountId { get; init; }
        public long ClassCount { get; init; }
        public long? ClassId { get; init; }
        public long ContactCount { get; init; }
        public string? LineContact { get; init; }
        public long LineCount { get; init; }
        public string? LineMemo { get; init; }
    }
}
