using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Portage.Core;

/// <summary>
/// Rebuilds qbXML <c>&lt;{Type}Ret&gt;</c> records from an exported table and its <c>_Lines</c> table,
/// arranged so the exporter's flattening reproduces the original column names.
/// </summary>
internal static partial class ReplayRecordBuilder
{
    private static readonly string[] LineKeyColumns = ["ParentTxnID", "ParentRefNumber", "ParentTxnDate", "LineNumber", "LineType"];

    [GeneratedRegex(@"^(?<name>.+)_(?<n>[2-9]|[1-9]\d+)$")]
    private static partial Regex RepeatSuffix();

    public static IReadOnlyList<XElement> Build(string type, string tablePath, string linesPath)
    {
        if (!File.Exists(tablePath)) return [];
        var (header, rows) = Csv.Read(tablePath);
        var keyIndex = Array.IndexOf(header, "TxnID") is var t and >= 0 ? t : Array.IndexOf(header, "ListID");

        var records = new List<XElement>();
        var byKey = new Dictionary<string, Node>();
        foreach (var row in rows)
        {
            var node = FromRow(type + "Ret", header, row, skip: []);
            records.Add(node.Element);
            var key = keyIndex >= 0 ? Cell(row, keyIndex) : null;
            if (!string.IsNullOrEmpty(key)) byKey.TryAdd(key, node);
        }

        if (File.Exists(linesPath)) AttachLines(linesPath, byKey);
        return records;
    }

    private static void AttachLines(string linesPath, Dictionary<string, Node> parents)
    {
        var (header, rows) = Csv.Read(linesPath);
        int Col(string name) => Array.IndexOf(header, name);
        var (parentCol, numberCol, typeCol) = (Col("ParentTxnID"), Col("LineNumber"), Col("LineType"));
        if (parentCol < 0 || numberCol < 0 || typeCol < 0) return;

        foreach (var group in rows.GroupBy(r => Cell(r, parentCol) ?? ""))
        {
            if (!parents.TryGetValue(group.Key, out var parent)) continue;
            var lines = new Dictionary<string, Node>();
            foreach (var row in group.OrderBy(r => LineOrder(Cell(r, numberCol)), LineOrderComparer.Instance))
            {
                var number = Cell(row, numberCol) ?? "";
                var line = FromRow(Cell(row, typeCol) ?? "Line", header, row, LineKeyColumns);
                lines[number] = line;
                var dot = number.LastIndexOf('.');
                var owner = dot > 0 && lines.TryGetValue(number[..dot], out var parentLine) ? parentLine : parent;
                owner.Element.Add(line.Element);
            }
        }
    }

    private static Node FromRow(string elementName, string[] header, string?[] row, string[] skip)
    {
        var node = new Node(new XElement(elementName));
        for (var i = 0; i < header.Length; i++)
        {
            var value = Cell(row, i);
            if (value is null || skip.Contains(header[i])) continue;
            node.AddColumn(header[i].Split('.'), value);
        }
        return node;
    }

    private static string? Cell(string?[] row, int index) => index < row.Length ? row[index] : null;

    private static int[] LineOrder(string? lineNumber) =>
        (lineNumber ?? "").Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();

    private sealed class LineOrderComparer : IComparer<int[]>
    {
        public static readonly LineOrderComparer Instance = new();

        public int Compare(int[]? x, int[]? y)
        {
            for (var i = 0; i < Math.Min(x!.Length, y!.Length); i++)
                if (x[i] != y[i]) return x[i].CompareTo(y[i]);
            return x.Length.CompareTo(y.Length);
        }
    }

    /// <summary>An element under construction, remembering its child groups by (name, repeat number).</summary>
    private sealed class Node(XElement element)
    {
        private readonly Dictionary<(string Name, int Repeat), Node> _groups = [];

        public XElement Element { get; } = element;

        public void AddColumn(ReadOnlySpan<string> path, string value)
        {
            var (name, repeat) = ParseSegment(path[0]);
            if (path.Length == 1)
            {
                // A repeated leaf (Memo, Memo_2) is simply another sibling element.
                Element.Add(new XElement(name, value));
                return;
            }
            GroupFor(name, repeat).AddColumn(path[1..], value);
        }

        private Node GroupFor(string name, int repeat)
        {
            // Columns arrive in header order, which can interleave groups (Address.Addr1, AddressBlock.Addr1,
            // Address.State). Starting a new sibling keeps that column order, and the flattener still names it
            // "Address.State" unless the earlier group holds ListID/DataExtName (it would become "_2"), or this is
            // itself a repeat; those must join the existing group to keep their names.
            if (_groups.TryGetValue((name, repeat), out var existing)
                && (Element.LastNode == existing.Element || repeat > 1
                    || existing.Element.Element("ListID") is not null || existing.Element.Element("DataExtName") is not null))
                return existing;

            var created = new Node(new XElement(name));
            Element.Add(created.Element);
            _groups[(name, repeat)] = created;
            return created;
        }

        private static (string Name, int Repeat) ParseSegment(string segment)
        {
            var match = RepeatSuffix().Match(segment);
            return match.Success ? (match.Groups["name"].Value, int.Parse(match.Groups["n"].Value)) : (segment, 1);
        }
    }
}
