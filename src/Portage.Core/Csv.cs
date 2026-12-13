using System.Text;

namespace Portage.Core;

/// <summary>
/// The export's CSV format: UTF-8 with BOM, CRLF, every header and present value quoted, a missing value written as nothing.
/// </summary>
public static class Csv
{
    private static readonly Encoding Utf8Bom = new UTF8Encoding(true);

    /// <summary>Writes rows; a null cell is a value the row does not have.</summary>
    public static void Write(string path, IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string?>> rows)
    {
        using var writer = new StreamWriter(path, false, Utf8Bom) { NewLine = "\r\n" };
        writer.WriteLine(string.Join(",", header.Select(Quote)));
        foreach (var row in rows)
            writer.WriteLine(string.Join(",", row.Select(v => v is null ? "" : Quote(v))));
    }

    /// <summary>Reads a file written by <see cref="Write"/>. Unquoted empty cells come back as null.</summary>
    public static (string[] Header, List<string?[]> Rows) Read(string path)
    {
        var records = Parse(File.ReadAllText(path, Encoding.UTF8));
        if (records.Count == 0) return ([], []);
        var header = records[0].Select(h => h ?? "").ToArray();
        return (header, records.Skip(1).ToList());
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";

    private static List<string?[]> Parse(string text)
    {
        var records = new List<string?[]>();
        var record = new List<string?>();
        var cell = new StringBuilder();
        var quoted = false;
        var i = 0;

        void EndCell()
        {
            record.Add(quoted || cell.Length > 0 ? cell.ToString() : null);
            cell.Clear();
            quoted = false;
        }

        while (i < text.Length)
        {
            var c = text[i];
            if (c == '"' && cell.Length == 0 && !quoted)
            {
                quoted = true;
                i++;
                while (i < text.Length)
                {
                    if (text[i] == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i += 2; continue; }
                        i++;
                        break;
                    }
                    cell.Append(text[i++]);
                }
                continue;
            }
            if (c == ',') { EndCell(); i++; continue; }
            if (c is '\r' or '\n')
            {
                EndCell();
                records.Add(record.ToArray());
                record.Clear();
                i += c == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
                continue;
            }
            cell.Append(c);
            i++;
        }
        if (cell.Length > 0 || quoted || record.Count > 0)
        {
            EndCell();
            records.Add(record.ToArray());
        }
        return records;
    }
}
