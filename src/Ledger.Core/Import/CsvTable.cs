using System.Text;

namespace Ledger.Core.Import;

/// <summary>
/// An RFC 4180 CSV file: quoted fields, doubled quotes, embedded newlines, a UTF-8 BOM and unquoted empty fields.
/// The first record is the header. A column that is missing from the file reads as blank everywhere. A file that is cut off
/// (a quote that never closes) or has a record with the wrong number of values is refused with the file name and row.
/// </summary>
internal sealed class CsvTable
{
    private readonly Dictionary<string, int> _columns;

    private CsvTable(string fileName, IReadOnlyList<string> headers, IReadOnlyList<string[]> records)
    {
        FileName = fileName;
        Headers = headers;
        _columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < headers.Count; i++)
        {
            _columns.TryAdd(headers[i], i);
        }
        Rows = records.Select((r, i) => new CsvRow(this, r, i + 2)).ToList();
    }

    /// <summary>The file's name, for messages ("Check.csv").</summary>
    public string FileName { get; }

    public IReadOnlyList<string> Headers { get; }
    public IReadOnlyList<CsvRow> Rows { get; }

    public bool HasColumn(string name) => _columns.ContainsKey(name);

    public static CsvTable Load(string path) => Parse(File.ReadAllText(path, Encoding.UTF8), Path.GetFileName(path));

    public static CsvTable Parse(string text, string fileName = "the file")
    {
        var records = ReadRecords(text, fileName).ToList();
        if (records.Count == 0)
        {
            return new CsvTable(fileName, [], []);
        }
        var width = records[0].Length;
        for (var i = 1; i < records.Count; i++)
        {
            if (records[i].Length != width)
            {
                throw new ValidationException(
                    $"{fileName} looks damaged or cut off at row {i + 1}: that row has {records[i].Length} values, but the first row names {width} columns. Please export the data from QuickBooks again.");
            }
        }
        return new CsvTable(fileName, records[0].Select(h => h.Trim()).ToList(), records.Skip(1).ToList());
    }

    /// <summary>Refuses a file that lacks a column the import depends on.</summary>
    public void RequireColumns(params string[] columns)
    {
        if (Rows.Count == 0)
        {
            return;
        }
        if (columns.FirstOrDefault(c => !HasColumn(c)) is { } missing)
        {
            throw new ValidationException(
                $"{FileName} doesn't have the “{missing}” column that Simple Ledger needs, so it may not be a QuickBooks export file. Please export the data from QuickBooks again.");
        }
    }

    internal string Get(string[] values, string column) =>
        _columns.TryGetValue(column, out var index) && index < values.Length ? values[index] : "";

    private static IEnumerable<string[]> ReadRecords(string text, string fileName)
    {
        var record = 1;
        var position = text.Length > 0 && text[0] == '﻿' ? 1 : 0;
        var fields = new List<string>();
        var field = new StringBuilder();

        while (position < text.Length)
        {
            var ch = text[position];
            if (ch == '"' && field.Length == 0)
            {
                position++;
                var closed = false;
                while (position < text.Length)
                {
                    if (text[position] == '"')
                    {
                        if (position + 1 < text.Length && text[position + 1] == '"')
                        {
                            field.Append('"');
                            position += 2;
                            continue;
                        }
                        position++;
                        closed = true;
                        break;
                    }
                    field.Append(text[position++]);
                }
                if (!closed)
                {
                    throw new ValidationException(
                        $"{fileName} looks cut off at row {record}: a quoted value never ends. Please export the data from QuickBooks again.");
                }
                continue;
            }

            if (ch == ',')
            {
                fields.Add(field.ToString());
                field.Clear();
                position++;
                continue;
            }

            if (ch is '\r' or '\n')
            {
                fields.Add(field.ToString());
                field.Clear();
                position += ch == '\r' && position + 1 < text.Length && text[position + 1] == '\n' ? 2 : 1;
                if (fields.Count > 1 || fields[0].Length > 0)
                {
                    record++;
                    yield return fields.ToArray();
                }
                fields.Clear();
                continue;
            }

            field.Append(ch);
            position++;
        }

        if (field.Length > 0 || fields.Count > 0)
        {
            fields.Add(field.ToString());
            yield return fields.ToArray();
        }
    }
}

internal readonly struct CsvRow(CsvTable table, string[] values, int number)
{
    public string this[string column] => table.Get(values, column).Trim();

    /// <summary>The row as a spreadsheet numbers it: the header is row 1.</summary>
    public int Number => number;

    public string FileName => table.FileName;
}
