using System.Globalization;
using System.Text.RegularExpressions;
using Dapper;
using Ledger.Core.Data;
using Ledger.Core.Model;
using Microsoft.Data.Sqlite;

namespace Ledger.Core.Import;

/// <summary>Creates a company from the CSV files written by Portage (one X.csv per record type, lines in X_Lines.csv).</summary>
public sealed partial class ExportImporter(CompanyStore store)
{
    private sealed record TxnSource(string File, TransactionType Type, string AccountColumn, string TotalColumn, string Description);

    private static readonly TxnSource[] TxnSources =
    [
        new("Check", TransactionType.Check, "AccountRef", "Amount", "checks"),
        new("CreditCardCharge", TransactionType.CardCharge, "AccountRef", "Amount", "credit card charges"),
        new("CreditCardCredit", TransactionType.CardCredit, "AccountRef", "Amount", "credit card refunds"),
        new("Deposit", TransactionType.Deposit, "DepositToAccountRef", "DepositTotal", "deposits"),
    ];

    private static readonly (string File, string Description)[] KnownFiles =
    [
        ("Company", "company information"),
        ("Account", "accounts"),
        ("Class", "classes"),
        ("Customer", "customers"),
        ("Vendor", "vendors"),
        ("Employee", "employees"),
        ("OtherName", "other names"),
        ("PaymentMethod", "payment methods"),
        ("Check", "checks"),
        ("Check_Lines", "check lines"),
        ("CreditCardCharge", "credit card charges"),
        ("CreditCardCharge_Lines", "credit card charge lines"),
        ("CreditCardCredit", "credit card refunds"),
        ("CreditCardCredit_Lines", "credit card refund lines"),
        ("Deposit", "deposits"),
        ("Deposit_Lines", "deposit lines"),
    ];

    public ImportPreview Preview(string folder)
    {
        RequireExportFolder(folder);
        var files = new List<ImportFileCount>();
        foreach (var (file, description) in KnownFiles)
        {
            var path = Path.Combine(folder, file + ".csv");
            if (File.Exists(path))
            {
                files.Add(new ImportFileCount(file + ".csv", description, LoadTable(path).Rows.Count));
            }
        }
        return new ImportPreview(DetectCompanyName(folder), files, IgnoredFiles(folder));
    }

    /// <summary>
    /// Creates a new company named <paramref name="companyName"/> and fills it from the export in one database transaction.
    /// If anything fails, no company file is left behind.
    /// </summary>
    public ImportOutcome Import(string folder, string companyName)
    {
        RequireExportFolder(folder);
        var tables = KnownFiles
            .Select(f => (f.File, Path: Path.Combine(folder, f.File + ".csv")))
            .Where(f => File.Exists(f.Path))
            .ToDictionary(f => f.File, f => LoadTable(f.Path), StringComparer.OrdinalIgnoreCase);
        RequireColumns(tables);

        var ledger = store.Create(companyName);
        try
        {
            ImportCounts counts;
            List<string> warnings;
            using (var connection = ledger.Database.Open())
            using (var tx = connection.BeginTransaction())
            {
                var session = new Session(connection, tx, tables);
                session.Run();
                CompanyDatabase.MarkChanged(connection, tx);
                tx.Commit();
                counts = session.Counts;
                warnings = session.Warnings;
            }

            var reconciliation = Reconcile(ledger, tables["Account"]);
            return new ImportOutcome(ledger, new ImportResult(counts, warnings, reconciliation));
        }
        catch
        {
            // Nothing half-imported is left behind: the transaction never committed, and the new file goes too.
            DeleteQuietly(ledger.FilePath);
            DeleteQuietly(ledger.FilePath + "-journal");
            throw;
        }
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The import's own failure is what the user needs to hear about; an empty file left behind is harmless.
        }
    }

    /// <summary>The columns each file must have for the import to mean anything.</summary>
    private static void RequireColumns(Dictionary<string, CsvTable> tables)
    {
        tables["Account"].RequireColumns("ListID", "Name", "AccountType");
        foreach (var list in new[] { "Class", "Customer", "Vendor", "Employee", "OtherName", "PaymentMethod" })
        {
            if (tables.TryGetValue(list, out var table))
            {
                table.RequireColumns("ListID", "Name");
            }
        }
        foreach (var source in TxnSources)
        {
            if (tables.TryGetValue(source.File, out var headers))
            {
                headers.RequireColumns("TxnID", "TxnDate", source.AccountColumn + ".ListID", source.TotalColumn);
            }
            if (tables.TryGetValue(source.File + "_Lines", out var lines))
            {
                lines.RequireColumns("ParentTxnID", "Amount", "AccountRef.ListID");
            }
        }
    }

    private static CsvTable LoadTable(string path)
    {
        try
        {
            return CsvTable.Load(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ValidationException(
                $"{Path.GetFileName(path)} couldn't be read. If it is open in another program such as Excel, please close it and try again.", ex);
        }
    }

    private static void RequireExportFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            throw new ValidationException("That folder could not be found. Please choose the folder with the exported QuickBooks files.");
        }
        if (!File.Exists(Path.Combine(folder, "Account.csv")))
        {
            throw new ValidationException(
                "That folder doesn't look like a QuickBooks export because it has no Account.csv file. Please choose the folder with the exported files.");
        }
    }

    private static string? DetectCompanyName(string folder)
    {
        var companyFile = Path.Combine(folder, "Company.csv");
        if (File.Exists(companyFile))
        {
            var table = LoadTable(companyFile);
            var name = table.Rows.Select(r => r["CompanyName"]).FirstOrDefault(n => n.Length > 0);
            if (name is not null)
            {
                return name;
            }
        }

        var log = Path.Combine(folder, "_log.txt");
        if (File.Exists(log))
        {
            foreach (var line in File.ReadLines(log))
            {
                var match = CompanyNameInLog().Match(line);
                if (match.Success)
                {
                    return match.Groups[1].Value.Trim();
                }
            }
        }
        return null;
    }

    /// <summary>Files the import does not read. The exporter's own bookkeeping files (_log.txt, _summary.csv) are not listed.</summary>
    private static List<string> IgnoredFiles(string folder)
    {
        var known = KnownFiles.Select(f => f.File + ".csv").ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Directory.EnumerateFiles(folder)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(name => !known.Contains(name) && !name.StartsWith('_'))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<AccountReconciliation> Reconcile(CompanyLedger ledger, CsvTable accountTable)
    {
        if (!accountTable.HasColumn("Balance"))
        {
            return [];
        }
        var accounts = ledger.Accounts.List(includeInactive: true)
            .Where(a => a.SourceListId is not null)
            .ToDictionary(a => a.SourceListId!);
        var balances = ledger.GetAccountBalances().ToDictionary(b => b.AccountId);
        return accountTable.Rows
            .Where(r => accounts.ContainsKey(r["ListID"]))
            .Select(r =>
            {
                var account = accounts[r["ListID"]];
                return new AccountReconciliation(account.FullName, Amount(r, "Balance"), balances[account.Id].Balance);
            })
            .ToList();
    }

    /// <summary>A money value from a row: blank is zero; anything else that isn't a number stops the import, naming the file and row.</summary>
    private static decimal Amount(CsvRow row, string column)
    {
        var text = row[column];
        if (text.Length == 0)
        {
            return 0m;
        }
        if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }
        throw new ValidationException(
            $"{row.FileName}, row {row.Number}: the value in the {column} column isn't an amount. Please export the data from QuickBooks again. No company was created.");
    }

    [GeneratedRegex("company is '(.+)'")]
    private static partial Regex CompanyNameInLog();

    /// <summary>One import run: the open transaction, the QuickBooks ListID → row id maps, and the running counts.</summary>
    private sealed class Session(SqliteConnection connection, SqliteTransaction tx, Dictionary<string, CsvTable> tables)
    {
        private readonly Dictionary<string, long> _accounts = new();
        private readonly Dictionary<string, long> _classes = new();
        private readonly Dictionary<string, long> _contacts = new();
        private readonly Dictionary<string, long> _paymentMethods = new();
        private readonly List<string> _createdAccounts = [];
        private readonly string _now = DbText.Now();

        public ImportCounts Counts { get; private set; } = new();
        public List<string> Warnings { get; } = [];

        public void Run()
        {
            Counts = Counts with
            {
                Accounts = ImportAccounts(),
                Classes = ImportClasses(),
                Customers = ImportContacts("Customer", ContactKind.Customer, "BillAddress"),
                Vendors = ImportContacts("Vendor", ContactKind.Vendor, "VendorAddress"),
                Employees = ImportContacts("Employee", ContactKind.Employee, "EmployeeAddress"),
                OtherNames = ImportContacts("OtherName", ContactKind.Other, "OtherNameAddress"),
                PaymentMethods = ImportPaymentMethods(),
            };

            foreach (var source in TxnSources)
            {
                var count = ImportTransactions(source);
                Counts = source.Type switch
                {
                    TransactionType.Check => Counts with { Checks = count },
                    TransactionType.CardCharge => Counts with { CardCharges = count },
                    TransactionType.CardCredit => Counts with { CardCredits = count },
                    _ => Counts with { Deposits = count },
                };
            }

            if (Counts.AutoCreatedNames > 0)
            {
                Warnings.Add(
                    $"{Plural(Counts.AutoCreatedNames, "name was", "names were")} used by transactions but missing from the customer and vendor lists, so {(Counts.AutoCreatedNames == 1 ? "it was" : "they were")} added as “Other” names.");
            }
            if (_createdAccounts.Count > 0)
            {
                Warnings.Add(
                    $"{Plural(_createdAccounts.Count, "account was", "accounts were")} used by transactions but missing from the account list, so they were added as Expense accounts: {string.Join(", ", _createdAccounts)}. Please check their type.");
            }
        }

        private int ImportAccounts()
        {
            var rows = tables["Account"].Rows;
            var byId = rows.Where(r => r["ListID"].Length > 0).ToDictionary(r => r["ListID"]);
            var unknownTypes = 0;

            void Insert(CsvRow row)
            {
                var listId = row["ListID"];
                if (_accounts.ContainsKey(listId))
                {
                    return;
                }
                var parentListId = row["ParentRef.ListID"];
                long? parentId = null;
                if (parentListId.Length > 0 && byId.TryGetValue(parentListId, out var parent))
                {
                    Insert(parent);
                    parentId = _accounts[parentListId];
                }
                if (!Enum.TryParse<AccountType>(row["AccountType"], out var type) || !Enum.IsDefined(type))
                {
                    type = AccountType.NonPosting;
                    unknownTypes++;
                }
                _accounts[listId] = connection.ExecuteScalar<long>(
                    """
                    INSERT INTO account (name, type, number, description, parent_id, is_active, special_type, qb_list_id)
                    VALUES (@name, @type, @number, @description, @parentId, @isActive, @specialType, @listId)
                    RETURNING id
                    """,
                    new
                    {
                        name = row["Name"],
                        type = type.ToString(),
                        number = DbText.NullIfBlank(row["AccountNumber"]),
                        description = DbText.NullIfBlank(row["Desc"]),
                        parentId,
                        isActive = IsActive(row),
                        specialType = DbText.NullIfBlank(row["SpecialAccountType"]),
                        listId,
                    }, tx);
            }

            foreach (var row in byId.Values)
            {
                Insert(row);
            }
            if (unknownTypes > 0)
            {
                Warnings.Add($"{Plural(unknownTypes, "account had a type", "accounts had a type")} Simple Ledger doesn't know, so they were imported as Non-Posting.");
            }
            return _accounts.Count;
        }

        private int ImportClasses()
        {
            if (!tables.TryGetValue("Class", out var table))
            {
                return 0;
            }
            var byId = table.Rows.Where(r => r["ListID"].Length > 0).ToDictionary(r => r["ListID"]);

            void Insert(CsvRow row)
            {
                var listId = row["ListID"];
                if (_classes.ContainsKey(listId))
                {
                    return;
                }
                var parentListId = row["ParentRef.ListID"];
                long? parentId = null;
                if (parentListId.Length > 0 && byId.TryGetValue(parentListId, out var parent))
                {
                    Insert(parent);
                    parentId = _classes[parentListId];
                }
                _classes[listId] = connection.ExecuteScalar<long>(
                    "INSERT INTO class (name, parent_id, is_active, qb_list_id) VALUES (@name, @parentId, @isActive, @listId) RETURNING id",
                    new { name = row["Name"], parentId, isActive = IsActive(row), listId }, tx);
            }

            foreach (var row in byId.Values)
            {
                Insert(row);
            }
            return _classes.Count;
        }

        private int ImportContacts(string file, ContactKind kind, string addressPrefix)
        {
            if (!tables.TryGetValue(file, out var table))
            {
                return 0;
            }
            var prefix = new[] { addressPrefix, "Address", "BillAddress" }.FirstOrDefault(p => table.HasColumn(p + ".Addr1")) ?? addressPrefix;
            var count = 0;
            foreach (var row in table.Rows)
            {
                var listId = row["ListID"];
                if (listId.Length == 0 || _contacts.ContainsKey(listId))
                {
                    continue;
                }
                var name = row["FullName"].Length > 0 ? row["FullName"] : row["Name"];

                // QuickBooks puts the name itself in Addr1, so only the lines that differ from it are address.
                var addressLines = Enumerable.Range(1, 5)
                    .Select(i => row[$"{prefix}.Addr{i}"])
                    .Where(a => a.Length > 0 && !string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
                var address = string.Join(Environment.NewLine, addressLines);

                _contacts[listId] = connection.ExecuteScalar<long>(
                    """
                    INSERT INTO contact (name, kind, address, city, state, postal_code, is_active, qb_list_id)
                    VALUES (@name, @kind, @address, @city, @state, @postalCode, @isActive, @listId)
                    RETURNING id
                    """,
                    new
                    {
                        name,
                        kind = kind.ToString(),
                        address = DbText.NullIfBlank(address),
                        city = DbText.NullIfBlank(row[prefix + ".City"]),
                        state = DbText.NullIfBlank(row[prefix + ".State"]),
                        postalCode = DbText.NullIfBlank(row[prefix + ".PostalCode"]),
                        isActive = IsActive(row),
                        listId,
                    }, tx);
                count++;
            }
            return count;
        }

        private int ImportPaymentMethods()
        {
            if (!tables.TryGetValue("PaymentMethod", out var table))
            {
                return 0;
            }
            foreach (var row in table.Rows.Where(r => r["ListID"].Length > 0 && !_paymentMethods.ContainsKey(r["ListID"])))
            {
                _paymentMethods[row["ListID"]] = connection.ExecuteScalar<long>(
                    "INSERT INTO payment_method (name, is_active, qb_list_id) VALUES (@name, @isActive, @listId) RETURNING id",
                    new { name = row["Name"], isActive = IsActive(row), listId = row["ListID"] }, tx);
            }
            return _paymentMethods.Count;
        }

        private int ImportTransactions(TxnSource source)
        {
            if (!tables.TryGetValue(source.File, out var headers))
            {
                return 0;
            }
            var lines = tables.TryGetValue(source.File + "_Lines", out var lineTable)
                ? lineTable.Rows.ToLookup(r => r["ParentTxnID"])
                : Enumerable.Empty<CsvRow>().ToLookup(r => "");

            int imported = 0, noAccountLines = 0, itemLines = 0, totalMismatches = 0, skippedHeaders = 0;
            foreach (var header in headers.Rows)
            {
                var txnId = header["TxnID"];
                var accountId = EnsureAccount(header[source.AccountColumn + ".ListID"], header[source.AccountColumn + ".FullName"]);
                var dateText = header["TxnDate"];
                if (txnId.Length == 0 || accountId is null || dateText.Length == 0)
                {
                    skippedHeaders++;
                    continue;
                }
                if (!DateOnly.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    throw new ValidationException(
                        $"{header.FileName}, row {header.Number}: the date in the TxnDate column isn't a date. Please export the data from QuickBooks again. No company was created.");
                }

                var total = Money.ToCents(Amount(header, source.TotalColumn));
                var id = connection.ExecuteScalar<long>(
                    """
                    INSERT INTO txn (type, account_id, contact_id, date, number, memo, total_cents, created_at, modified_at, qb_txn_id)
                    VALUES (@type, @accountId, @contactId, @date, @number, @memo, @total, @created, @modified, @txnId)
                    RETURNING id
                    """,
                    new
                    {
                        type = source.Type.ToString(),
                        accountId,
                        contactId = source.Type == TransactionType.Deposit
                            ? null
                            : EnsureContact(header["PayeeEntityRef.ListID"], header["PayeeEntityRef.FullName"]),
                        date = DbText.Date(date),
                        number = DbText.NullIfBlank(header["RefNumber"]),
                        memo = DbText.NullIfBlank(header["Memo"]),
                        total,
                        created = Timestamp(header["TimeCreated"]),
                        modified = Timestamp(header["TimeModified"]),
                        txnId,
                    }, tx);

                long lineSum = 0;
                var lineNo = 0;
                foreach (var line in lines[txnId])
                {
                    if (line["LineType"] is "ItemLineRet" or "ItemGroupLineRet")
                    {
                        itemLines++;
                        continue;
                    }
                    var lineAccount = EnsureAccount(line["AccountRef.ListID"], line["AccountRef.FullName"]);
                    if (lineAccount is null)
                    {
                        noAccountLines++;
                        continue;
                    }
                    var amount = Money.ToCents(Amount(line, "Amount"));
                    lineSum += amount;
                    connection.Execute(
                        """
                        INSERT INTO txn_line (txn_id, line_no, account_id, contact_id, class_id, amount_cents, memo, payment_method_id, qb_line_id)
                        VALUES (@id, @lineNo, @lineAccount, @contactId, @classId, @amount, @memo, @paymentMethodId, @lineId)
                        """,
                        new
                        {
                            id,
                            lineNo = ++lineNo,
                            lineAccount,
                            contactId = EnsureContact(line["EntityRef.ListID"], line["EntityRef.FullName"]),
                            classId = EnsureClass(line["ClassRef.ListID"], line["ClassRef.FullName"]),
                            amount,
                            memo = DbText.NullIfBlank(line["Memo"]),
                            paymentMethodId = EnsurePaymentMethod(line["PaymentMethodRef.ListID"], line["PaymentMethodRef.FullName"]),
                            lineId = DbText.NullIfBlank(line["TxnLineID"]),
                        }, tx);
                    Counts = Counts with { Lines = Counts.Lines + 1 };
                }
                if (lineSum != total)
                {
                    totalMismatches++;
                }
                imported++;
            }

            if (skippedHeaders > 0)
            {
                Warnings.Add($"{Plural(skippedHeaders, source.Description[..^1] + " was", source.Description + " were")} skipped because the date or account was missing.");
            }
            if (noAccountLines > 0)
            {
                Warnings.Add($"{Plural(noAccountLines, "line", "lines")} on {source.Description} had no account and {(noAccountLines == 1 ? "was" : "were")} skipped.");
            }
            if (itemLines > 0)
            {
                Warnings.Add($"{Plural(itemLines, "item line", "item lines")} on {source.Description} {(itemLines == 1 ? "was" : "were")} skipped because Simple Ledger doesn't track items.");
            }
            if (totalMismatches > 0)
            {
                Warnings.Add($"{Plural(totalMismatches, source.Description[..^1] + " has a total", source.Description + " have totals")} that differ from the sum of the lines. The QuickBooks total was kept.");
            }
            return imported;
        }

        private long? EnsureAccount(string listId, string fullName)
        {
            if (listId.Length == 0)
            {
                return null;
            }
            if (_accounts.TryGetValue(listId, out var id))
            {
                return id;
            }
            var name = fullName.Length > 0 ? fullName : "Unknown account";
            _createdAccounts.Add($"“{name}”");
            Counts = Counts with { AutoCreatedAccounts = Counts.AutoCreatedAccounts + 1 };
            return _accounts[listId] = connection.ExecuteScalar<long>(
                "INSERT INTO account (name, type, is_active, qb_list_id) VALUES (@name, 'Expense', 1, @listId) RETURNING id",
                new { name = name.Replace(':', '-'), listId }, tx);
        }

        private long? EnsureContact(string listId, string fullName)
        {
            if (listId.Length == 0)
            {
                return null;
            }
            if (_contacts.TryGetValue(listId, out var id))
            {
                return id;
            }
            Counts = Counts with { AutoCreatedNames = Counts.AutoCreatedNames + 1 };
            return _contacts[listId] = connection.ExecuteScalar<long>(
                "INSERT INTO contact (name, kind, is_active, qb_list_id) VALUES (@name, 'Other', 1, @listId) RETURNING id",
                new { name = fullName.Length > 0 ? fullName : "Unknown name", listId }, tx);
        }

        private long? EnsureClass(string listId, string fullName)
        {
            if (listId.Length == 0)
            {
                return null;
            }
            if (_classes.TryGetValue(listId, out var id))
            {
                return id;
            }
            Counts = Counts with { AutoCreatedClasses = Counts.AutoCreatedClasses + 1 };
            return _classes[listId] = connection.ExecuteScalar<long>(
                "INSERT INTO class (name, is_active, qb_list_id) VALUES (@name, 1, @listId) RETURNING id",
                new { name = fullName.Length > 0 ? fullName.Replace(':', '-') : "Unknown class", listId }, tx);
        }

        private long? EnsurePaymentMethod(string listId, string fullName)
        {
            if (listId.Length == 0)
            {
                return null;
            }
            if (_paymentMethods.TryGetValue(listId, out var id))
            {
                return id;
            }
            Counts = Counts with { AutoCreatedPaymentMethods = Counts.AutoCreatedPaymentMethods + 1 };
            return _paymentMethods[listId] = connection.ExecuteScalar<long>(
                "INSERT INTO payment_method (name, is_active, qb_list_id) VALUES (@name, 1, @listId) RETURNING id",
                new { name = fullName.Length > 0 ? fullName : "Unknown payment method", listId }, tx);
        }

        private static int IsActive(CsvRow row) => string.Equals(row["IsActive"], "false", StringComparison.OrdinalIgnoreCase) ? 0 : 1;

        private string Timestamp(string text) =>
            DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
                ? DbText.Timestamp(value.UtcDateTime)
                : _now;

        private static string Plural(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count:N0} {many}";
    }
}
