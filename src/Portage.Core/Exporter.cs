using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml;

namespace Portage.Core;

public sealed class ExportOptions
{
    public required string OutputFolder { get; init; }
    public required IReadOnlyList<ExportType> Types { get; init; }
}

/// <param name="Completed">Set on the report sent when a type has finished.</param>
/// <param name="StillWaiting">QuickBooks has been working on one request for a long time.</param>
public sealed record ExportProgress(
    ExportType Type, int TypeIndex, int TypeCount, int RecordsSoFar, int? Remaining, string Message,
    ExportTypeResult? Completed = null, bool StillWaiting = false);

/// <summary>Why a type did not export; <see cref="None"/> for every outcome that is not a problem.</summary>
public enum ExportFailure { None, Rejected, HostError, Busy, BadReply, Runaway, SessionLost, Save, Unexpected }

/// <param name="Status">Exactly as written to <c>_summary.csv</c>.</param>
/// <param name="SaveProblem">For <see cref="ExportFailure.Save"/>: what stopped the file being written.</param>
public sealed record ExportTypeResult(
    string Type, int Records, string Status, ExportFailure Failure = ExportFailure.None, OutputProblemKind? SaveProblem = null)
{
    public const string Ok = "OK";
    public const string NoRecords = "No records";
    public const string Cancelled = "Cancelled";
    public const string SaveFailed = "Save failed";

    /// <summary>QuickBooks status 3250: the feature is not enabled in this company or edition. Normal, not a failure.</summary>
    public const string FeatureNotEnabledPrefix = "Error 3250:";

    public static bool IsFeatureNotEnabled(string status) => status.StartsWith(FeatureNotEnabledPrefix, StringComparison.Ordinal);

    /// <summary>A genuine failure: any other error code, <c>Failed:</c> or <c>Save failed</c>.</summary>
    public static bool IsProblem(string status) => status is not (Ok or NoRecords or Cancelled) && !IsFeatureNotEnabled(status);
}

/// <param name="SessionLostReason">Set when QuickBooks stopped answering, so the remaining types could not be read.</param>
public sealed record ExportOutcome(
    IReadOnlyList<ExportTypeResult> Results, Exception? SummaryError, Exception? LogError, string? SessionLostReason)
{
    public bool HasProblems => Results.Any(r => ExportTypeResult.IsProblem(r.Status)) || SummaryError is not null || LogError is not null;
}

/// <summary>Runs the read-only export: each chosen type in turn, then <c>_summary.csv</c>.</summary>
public sealed partial class Exporter(ICompanySession session, ExportLog log, RunDiagnostics diagnostics)
{
    private const int MaxReturned = 100;
    private static readonly TimeSpan PauseBetweenBatches = TimeSpan.FromMilliseconds(200);

    private readonly RecordTables _tables = new();

    /// <summary>How long one request may take before QuickBooks is treated as hung.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>After Stop, how long an in-flight request may still finish before it is abandoned.</summary>
    public TimeSpan CancelGrace { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan SlowReply { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Why QuickBooks is considered gone; once set, no further request is sent.</summary>
    public string? SessionLostReason { get; private set; }

    [GeneratedRegex("Ret$", RegexOptions.IgnoreCase)]
    private static partial Regex RetSuffix();

    /// <summary>Connection check 1: reads the company name. Throws if QuickBooks does not answer with a company.</summary>
    public string GetCompanyName()
    {
        log.Write("CHECK 1: reading the company name ...");
        diagnostics.Step("Check 1: CompanyQueryRq");
        var rs = Send("Company", "", "", "connection check 1", CancellationToken.None);
        ThrowUnlessOk(rs);
        var name = rs.FirstChild?["CompanyName"]?.InnerText ?? "";
        diagnostics.Host.CompanyName = name;
        log.Write($"CHECK 1 PASSED: company is '{name}'");
        return name;
    }

    /// <summary>Connection check 2: reads one account to prove data can be read.</summary>
    public string GetFirstAccountName()
    {
        log.Write("CHECK 2: reading one account ...");
        diagnostics.Step("Check 2: AccountQueryRq MaxReturned=1");
        var rs = Send("Account", "", "<MaxReturned>1</MaxReturned>", "connection check 2", CancellationToken.None);
        ThrowUnlessOk(rs);
        var name = rs.FirstChild?["FullName"]?.InnerText ?? "";
        log.Write($"CHECK 2 PASSED: got account '{name}'");
        return name;
    }

    /// <summary>Asks QuickBooks for its product, version and file mode, for problem reports. Never fails the connection.</summary>
    public void ReadHostInfo()
    {
        diagnostics.Step("Host query: HostQueryRq");
        try
        {
            var rs = Send("Host", "", "", "host information", CancellationToken.None);
            if (rs.GetAttribute("statusCode") != "0" || rs.FirstChild is not XmlElement host) return;
            var info = diagnostics.Host;
            info.ProductName = host["ProductName"]?.InnerText;
            info.Version = $"{host["MajorVersion"]?.InnerText}.{host["MinorVersion"]?.InnerText}";
            info.Country = host["Country"]?.InnerText;
            info.FileMode = host["QBFileMode"]?.InnerText;
            info.SupportedXmlVersions = string.Join(", ", host.GetElementsByTagName("SupportedQBXMLVersion").Cast<XmlNode>().Select(n => n.InnerText));
            diagnostics.Debug("QB", $"Host: {info.ProductName}, version {info.Version}, country {info.Country}, file mode {info.FileMode}, " +
                                    $"qbXML versions supported: {info.SupportedXmlVersions}");
        }
        catch (Exception ex) when (ex is SessionCallException or BadResponseException or SessionLostException)
        {
            diagnostics.Note("Host query did not work (not needed for the export): " + RunDiagnostics.Describe(ex));
        }
    }

    public ExportOutcome Run(ExportOptions options, IProgress<ExportProgress> progress, CancellationToken ct)
    {
        OutputProblems.WriteWithRetry(options.OutputFolder, () => Directory.CreateDirectory(options.OutputFolder));
        var logFile = Path.Combine(options.OutputFolder, "_log.txt");
        log.AttachFile(logFile);
        log.Write($"Log file: {logFile}");
        diagnostics.Step($"Export started: {options.Types.Count} types into {options.OutputFolder}");

        var results = new List<ExportTypeResult>();
        for (var index = 0; index < options.Types.Count; index++)
        {
            var type = options.Types[index];
            var result = ct.IsCancellationRequested
                ? new ExportTypeResult(type.Name, 0, ExportTypeResult.Cancelled)
                : ExportType(type, options.OutputFolder, (count, left, message, waiting) =>
                    progress.Report(new ExportProgress(type, index, options.Types.Count, count, left, message, StillWaiting: waiting)), ct);
            results.Add(result);
            diagnostics.Note($"RESULT {result.Type}: {result.Records} records, {result.Status}");
            progress.Report(new ExportProgress(type, index, options.Types.Count, result.Records, 0,
                $"{type.Name} finished: {result.Status}", result));
        }

        if (ct.IsCancellationRequested) log.Write("Export cancelled.");
        Exception? summaryError = null;
        var summaryPath = Path.Combine(options.OutputFolder, "_summary.csv");
        try
        {
            OutputProblems.WriteWithRetry(summaryPath, () => Csv.Write(summaryPath, ["Type", "Records", "Status"],
                results.Select(r => new[] { r.Type, r.Records.ToString(), r.Status })));
        }
        catch (OutputFolderException ex)
        {
            summaryError = ex;
            log.Write($"Could not save _summary.csv: {ex.Message}");
            diagnostics.Failure("Saving _summary.csv", ex);
        }
        log.Write($"Done. Files are in {options.OutputFolder}");
        if (log.FileError is { } logError) diagnostics.Failure("Writing _log.txt", logError);
        diagnostics.Step("Export finished");
        return new ExportOutcome(results, summaryError, log.FileError, SessionLostReason);
    }

    private ExportTypeResult ExportType(ExportType type, string folder, Action<int, int?, string, bool> report, CancellationToken ct)
    {
        var count = 0;
        string status;
        var failure = ExportFailure.None;
        log.Write($"Reading {type.Name} ...");
        diagnostics.Step($"Reading {type.Name}");
        report(0, null, $"Reading {type.Name}", false);

        var variants = RequestVariant.For(type);
        string? firstFailure = null;
        for (var v = 0; ; v++)
        {
            var variant = variants[v];
            try
            {
                status = ReadBatches(type, variant, v, report, ref count, ct);
                if (v > 0) log.Write($"  {type.Name} worked with the request {variant.Description}.");
                if (status != ExportTypeResult.Ok && status != ExportTypeResult.NoRecords && !ExportTypeResult.IsFeatureNotEnabled(status))
                    failure = ExportFailure.HostError;
                break;
            }
            catch (OperationCanceledException)
            {
                status = ExportTypeResult.Cancelled;
                break;
            }
            catch (Exception ex)
            {
                firstFailure ??= ex.Message;
                // QuickBooks' schema rejects some optional parts for some types; retry simpler requests,
                // but only before any records were read so nothing is duplicated.
                if (ex is SessionCallException { IsXmlParseError: true } && count == 0 && v + 1 < variants.Count)
                {
                    log.Write($"  QuickBooks could not read the request for {type.Name}. Trying again {variants[v + 1].Description} ...");
                    continue;
                }
                // Anything else, expected or not, fails only this type: the rest of the export carries on.
                failure = Classify(ex);
                if (failure == ExportFailure.Unexpected) diagnostics.Failure($"Reading {type.Name}", ex);
                status = "Failed: " + firstFailure;
                break;
            }
        }

        if (status == ExportTypeResult.Cancelled)
        {
            log.Write($"  {type.Name} cancelled after {count} records; nothing saved for it.");
            _tables.Clear();
            return new ExportTypeResult(type.Name, 0, status);
        }

        log.Write($"  {type.Name} finished: {count} records, {status}");
        try
        {
            _tables.Save(folder, log);
        }
        catch (Exception ex)
        {
            log.Write($"  Could not save {type.Name}: {ex.Message}");
            diagnostics.Failure($"Saving {type.Name}", ex);
            _tables.Clear();
            return new ExportTypeResult(type.Name, count, ExportTypeResult.SaveFailed,
                ex is OutputFolderException ? ExportFailure.Save : ExportFailure.Unexpected, (ex as OutputFolderException)?.Kind);
        }
        return new ExportTypeResult(type.Name, count, status, failure);
    }

    private string ReadBatches(ExportType type, RequestVariant variant, int variantIndex, Action<int, int?, string, bool> report, ref int count, CancellationToken ct)
    {
        var attributes = variant.UseIterator ? "iterator=\"Start\"" : "";
        var max = variant.UseIterator ? $"<MaxReturned>{MaxReturned}</MaxReturned>" : "";
        var batch = 0;
        int? maxBatches = null;
        var recordsSoFar = count;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            batch++;
            log.Write($"  Asking QuickBooks for {type.Name}, batch {batch} ... (waiting for reply)");
            diagnostics.Request(type.Name, batch, variantIndex, variant.Description, attributes.Length > 0, variant.Body.Contains(RequestVariant.OwnerId));
            var timer = Stopwatch.StartNew();
            var rs = Send(type.Name, attributes, max + variant.Body, variant.Description, ct,
                () => report(recordsSoFar, null, $"Still waiting for {type.Name}", true));
            log.Write($"  Reply received after {(int)timer.Elapsed.TotalSeconds} seconds");

            var code = rs.GetAttribute("statusCode");
            var left = rs.GetAttribute("iteratorRemainingCount");
            var before = count;
            if (code == "0")
            {
                foreach (XmlNode rec in rs.ChildNodes)
                {
                    if (rec is not XmlElement element || !RetSuffix().IsMatch(element.LocalName)) continue;
                    _tables.AddRecord(RetSuffix().Replace(element.LocalName, ""), element);
                    count++;
                }
            }
            diagnostics.Response(type.Name, code, rs.GetAttribute("statusMessage"), count - before, left.Length > 0 ? left : null, timer.Elapsed);
            if (code == "1") return ExportTypeResult.NoRecords;
            if (code != "0") return $"Error {code}: " + rs.GetAttribute("statusMessage");

            recordsSoFar = count;
            var remaining = int.TryParse(left, out var r) ? r : 0;
            log.Write($"  {type.Name} - {count} read so far, {(left.Length > 0 ? left : "0")} remaining");
            report(count, remaining, $"{type.Name} - {count} read so far, {remaining} remaining", false);
            Thread.Sleep(PauseBetweenBatches);
            if (!variant.UseIterator || remaining == 0) return ExportTypeResult.Ok;

            // An iterator that stops delivering, or keeps going far beyond what it announced, would otherwise never end.
            maxBatches ??= batch + remaining / MaxReturned + 5;
            if (count == before || batch >= maxBatches)
                throw new IteratorRunawayException(
                    $"QuickBooks kept saying more {type.Name} records were coming ({remaining} remaining after batch {batch}, " +
                    $"{count - before} in the last batch), so reading was stopped.");
            attributes = "iterator=\"Continue\" iteratorID=\"" + rs.GetAttribute("iteratorID") + "\"";
        }
    }

    /// <summary>Sends one query, guarding against a QuickBooks that hangs, has gone, or replies with something unusable.</summary>
    private XmlElement Send(string type, string attributes, string body, string label, CancellationToken ct, Action? onSlow = null)
    {
        var request = RequestXml.BuildQuery(type, attributes, body);
        var call = $"{type}QueryRq ({label})";
        var rawName = $"{type}-{label}";
        diagnostics.Debug("XML", $"request {call}: {request}");
        diagnostics.SaveRawXml(rawName, "request", request);
        var timer = Stopwatch.StartNew();
        string response;
        try
        {
            response = Call(request, call, ct, onSlow);
            diagnostics.Debug("XML", $"reply to {call}: {response.Length:N0} characters after {timer.Elapsed.TotalSeconds:0.000}s");
            diagnostics.SaveRawXml(rawName, "reply", response);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (ex is SessionCallException { IsSessionLost: true }) SessionLostReason ??= $"QuickBooks went away ({RunDiagnostics.Describe(ex)})";
            diagnostics.RequestFailed(type, label, request, ex, timer.Elapsed);
            throw;
        }

        try
        {
            return RequestXml.Parse(response);
        }
        catch (BadResponseException ex)
        {
            diagnostics.RequestFailed(type, label, request, ex, timer.Elapsed);
            throw;
        }
    }

    private string Call(string requestXml, string label, CancellationToken ct, Action? onSlow)
    {
        if (SessionLostReason is { } lost) throw new SessionLostException("QuickBooks is not answering any more: " + lost);

        // Ended by the task, not by this method, so an abandoned request still shows as in flight until QuickBooks lets go.
        var watch = diagnostics.Watch($"ProcessRequest {label}");
        var call = Task.Run(() => session.ProcessRequest(requestXml));
        _ = call.ContinueWith(_ => watch.Dispose(), TaskScheduler.Default);
        var timer = Stopwatch.StartNew();
        var slowReported = false;
        try
        {
            while (Task.WaitAny([call], 1000, ct) < 0)
            {
                if (!slowReported && timer.Elapsed > SlowReply) { slowReported = true; onSlow?.Invoke(); }
                if (timer.Elapsed > RequestTimeout)
                {
                    Abandon(call, $"QuickBooks did not answer one request within {(RequestTimeout.TotalMinutes >= 1 ? $"{RequestTimeout.TotalMinutes:0.#} minutes" : $"{RequestTimeout.TotalSeconds:0} seconds")}");
                    throw new SessionLostException("QuickBooks is not answering: " + SessionLostReason);
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (Task.WaitAny([call], CancelGrace) < 0)
                Abandon(call, "the export was stopped while QuickBooks was still working on a request");
            else
                _ = call.Exception; // finished after Stop; its result or error no longer matters
            throw;
        }
        return call.GetAwaiter().GetResult();
    }

    private void Abandon(Task call, string reason)
    {
        SessionLostReason ??= reason;
        diagnostics.Note("ABANDONED a request: " + reason);
        _ = call.ContinueWith(t => diagnostics.Note("An abandoned request finally ended: "
            + (t.Exception is { } e ? RunDiagnostics.Describe(e.InnerException!) : "with a reply")), TaskScheduler.Default);
    }

    private static ExportFailure Classify(Exception ex) => ex switch
    {
        SessionLostException => ExportFailure.SessionLost,
        SessionCallException { IsSessionLost: true } => ExportFailure.SessionLost,
        SessionCallException { IsBusy: true } => ExportFailure.Busy,
        SessionCallException { IsXmlParseError: true } => ExportFailure.Rejected,
        SessionCallException => ExportFailure.HostError,
        IteratorRunawayException => ExportFailure.Runaway,
        BadResponseException => ExportFailure.BadReply,
        _ => ExportFailure.Unexpected,
    };

    private static void ThrowUnlessOk(XmlElement rs)
    {
        if (rs.GetAttribute("statusCode") != "0")
            throw new RequestStatusException(rs.GetAttribute("statusCode"), rs.GetAttribute("statusMessage"));
    }

    private sealed class IteratorRunawayException(string message) : Exception(message);

    /// <summary>One way of asking for a type; simpler variants are fallbacks for schema rejections.</summary>
    private sealed record RequestVariant(string Body, bool UseIterator, string Description)
    {
        public const string OwnerId = "<OwnerID>0</OwnerID>";

        public static IReadOnlyList<RequestVariant> For(ExportType type)
        {
            var noOwner = type.Body.Replace(OwnerId, "");
            RequestVariant[] candidates =
            [
                new(type.Body, type.UsesIterator, "as specified"),
                new(noOwner, type.UsesIterator, "without <OwnerID>"),
                new(type.Body, false, "without the iterator"),
                new(noOwner, false, "without <OwnerID> and without the iterator"),
            ];
            return candidates.DistinctBy(c => (c.Body, c.UseIterator)).ToList();
        }
    }
}
