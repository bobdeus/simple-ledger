using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Portage.Core;

/// <summary>
/// Stands in for QuickBooks by answering query requests from the CSV files of an earlier export.
/// Records are rebuilt as qbXML so they go through exactly the same flattening as real replies.
/// </summary>
public sealed partial class CsvReplaySession : ICompanySession
{
    private static readonly TimeSpan RequestDelay = TimeSpan.FromMilliseconds(150);

    private readonly string _folder;
    private readonly Dictionary<string, IReadOnlyList<XElement>> _records = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (IReadOnlyList<XElement> Records, int Next, int PageSize)> _iterators = [];

    public CsvReplaySession(string exportFolder)
    {
        if (!Directory.Exists(exportFolder))
            throw new DirectoryNotFoundException($"The replay folder '{exportFolder}' does not exist.");
        _folder = exportFolder;
    }

    [GeneratedRegex(@"company is '(?<name>.*)'")]
    private static partial Regex CompanyInLog();

    public string ProcessRequest(string requestXml)
    {
        Thread.Sleep(RequestDelay);
        var request = XDocument.Parse(requestXml).Root?.Element("QBXMLMsgsRq")?.Elements().FirstOrDefault();
        var requestName = request?.Name.LocalName ?? "";
        if (request is null || !requestName.EndsWith("QueryRq", StringComparison.Ordinal))
            return Envelope(new XElement(requestName.Replace("Rq", "Rs"), Status("3000", "Error", "The replay session only answers query requests.")));

        var type = requestName[..^"QueryRq".Length];
        IReadOnlyList<XElement> records = type == "Company" ? [CompanyRecord()] : RecordsFor(type);
        var maxReturned = int.TryParse(request.Element("MaxReturned")?.Value, out var max) ? max : int.MaxValue;
        var iteratorAttributes = new List<XAttribute>();

        List<XElement> page;
        switch ((string?)request.Attribute("iterator"))
        {
            case "Start":
                var id = Guid.NewGuid().ToString("B");
                page = records.Take(maxReturned).ToList();
                _iterators[id] = (records, page.Count, maxReturned);
                iteratorAttributes.Add(new XAttribute("iteratorRemainingCount", records.Count - page.Count));
                iteratorAttributes.Add(new XAttribute("iteratorID", id));
                break;
            case "Continue":
                var iteratorId = (string?)request.Attribute("iteratorID") ?? "";
                if (!_iterators.TryGetValue(iteratorId, out var state))
                    return Envelope(new XElement(type + "QueryRs", Status("3170", "Error", $"Unknown iteratorID {iteratorId}.")));
                page = state.Records.Skip(state.Next).Take(state.PageSize).ToList();
                var next = state.Next + page.Count;
                _iterators[iteratorId] = state with { Next = next };
                iteratorAttributes.Add(new XAttribute("iteratorRemainingCount", state.Records.Count - next));
                iteratorAttributes.Add(new XAttribute("iteratorID", iteratorId));
                break;
            default:
                page = records.Take(maxReturned).ToList();
                break;
        }

        var status = page.Count == 0
            ? Status("1", "Info", "A query request did not find a matching object in QuickBooks")
            : Status("0", "Info", "Status OK");
        return Envelope(new XElement(type + "QueryRs", status, iteratorAttributes, page.Select(r => new XElement(r))));
    }

    public void Dispose() { }

    private static string Envelope(XElement response) =>
        new XElement("QBXML", new XElement("QBXMLMsgsRs", response)).ToString(SaveOptions.DisableFormatting);

    private static XAttribute[] Status(string code, string severity, string message) =>
    [
        new("statusCode", code), new("statusSeverity", severity), new("statusMessage", message),
    ];

    private IReadOnlyList<XElement> RecordsFor(string type)
    {
        if (!_records.TryGetValue(type, out var records))
            _records[type] = records = ReplayRecordBuilder.Build(type, Path.Combine(_folder, type + ".csv"), Path.Combine(_folder, type + "_Lines.csv"));
        return records;
    }

    private XElement CompanyRecord()
    {
        var fromCsv = RecordsFor("Company");
        if (fromCsv.Count > 0) return fromCsv[0];

        var logPath = Path.Combine(_folder, "_log.txt");
        var name = File.Exists(logPath)
            ? File.ReadLines(logPath).Select(l => CompanyInLog().Match(l)).FirstOrDefault(m => m.Success)?.Groups["name"].Value
            : null;
        return new XElement("CompanyRet", new XElement("CompanyName", name ?? "Replay Company"));
    }
}
