using System.Text.RegularExpressions;
using System.Xml;

namespace Portage.Core;

/// <summary>
/// Flattens qbXML records into tables of rows: one table per record type, nested elements as prefixed columns,
/// line items and linked transactions as separate <c>{table}_Lines</c> tables.
/// </summary>
internal sealed partial class RecordTables
{
    // Element names are matched case-insensitively.
    [GeneratedRegex(@"(Line|LineRet|LineGroupRet)$|^LinkedTxn$|^AppliedToTxnRet$", RegexOptions.IgnoreCase)]
    private static partial Regex LineRegex();

    [GeneratedRegex("_Lines$", RegexOptions.IgnoreCase)]
    private static partial Regex LinesSuffix();

    // Table and column names compare case-insensitively.
    private readonly Dictionary<string, List<Row>> _tables = new(StringComparer.OrdinalIgnoreCase);

    public void AddRecord(string table, XmlElement node) => AddRecord(table, node, null);

    /// <summary>Writes every table to <c>{folder}\{table}.csv</c>, then forgets them. Throws <see cref="OutputFolderException"/>.</summary>
    public void Save(string folder, ExportLog log)
    {
        foreach (var (name, rows) in _tables)
        {
            log.Write($"  Saving {name}.csv ({rows.Count} rows) ...");
            var columns = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in rows)
                foreach (var key in row.Keys)
                    if (seen.Add(key)) columns.Add(key);

            var path = Path.Combine(folder, name + ".csv");
            OutputProblems.WriteWithRetry(path, () => Csv.Write(path, columns,
                rows.Select(r => columns.Select(c => r.TryGetValue(c, out var v) ? v : null).ToList())));
        }
        _tables.Clear();
    }

    public void Clear() => _tables.Clear();

    private void AddRecord(string table, XmlElement node, Row? parent)
    {
        var row = new Row(StringComparer.OrdinalIgnoreCase);
        if (parent is not null)
            foreach (var (key, value) in parent) row[key] = value;
        var lines = new List<XmlElement>();
        AddFields(node, "", row, lines);
        AddRow(table, row);

        var n = 0;
        foreach (var line in lines)
        {
            n++;
            var key = new Row(StringComparer.OrdinalIgnoreCase)
            {
                ["ParentTxnID"] = parent is not null ? parent["ParentTxnID"]
                    : !string.IsNullOrEmpty(Get(row, "TxnID")) ? row["TxnID"] : Get(row, "ListID"),
                ["ParentRefNumber"] = parent is not null ? parent["ParentRefNumber"] : Get(row, "RefNumber"),
                ["ParentTxnDate"] = parent is not null ? parent["ParentTxnDate"] : Get(row, "TxnDate"),
                ["LineNumber"] = parent is not null ? $"{parent["LineNumber"]}.{n}" : $"{n}",
                ["LineType"] = line.LocalName,
            };
            // Lines of lines go to the same "_Lines" table as their parent line.
            AddRecord(LinesSuffix().Replace(table, "") + "_Lines", line, key);
        }
    }

    private static void AddFields(XmlNode node, string prefix, Row row, List<XmlElement> lines)
    {
        foreach (XmlNode child in node.ChildNodes)
        {
            if (child is not XmlElement element) continue;
            if (LineRegex().IsMatch(element.LocalName)) { lines.Add(element); continue; }

            var name = prefix + element.LocalName;
            var i = 2;
            // A repeated element, or a second reference/custom field of the same name, gets _2, _3, ...
            while (row.ContainsKey(name) || row.ContainsKey(name + ".ListID") || row.ContainsKey(name + ".DataExtName"))
            {
                name = prefix + element.LocalName + "_" + i;
                i++;
            }

            if (element.SelectNodes("*")!.Count > 0) AddFields(element, name + ".", row, lines);
            else row[name] = element.InnerText;
        }
    }

    private void AddRow(string table, Row row)
    {
        if (!_tables.TryGetValue(table, out var rows))
            _tables[table] = rows = [];
        rows.Add(row);
    }

    // A column the row does not have is written as nothing in that cell.
    private static string? Get(Row row, string key) => row.TryGetValue(key, out var value) ? value : null;

    private sealed class Row(IEqualityComparer<string> comparer) : OrderedDictionary<string, string?>(comparer);
}
