using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Portage.Core;

/// <summary>Everything one problem report is about. Built by the app at the moment the user asks to send it.</summary>
public sealed class ReportContext
{
    public required string AppName { get; init; }
    public required string AppVersion { get; init; }

    /// <summary>A few words for the email subject, such as "Could not connect (0x8004041D)".</summary>
    public required string Summary { get; init; }

    public string? UserMessage { get; init; }
    public string? FailingStep { get; init; }
    public Exception? Exception { get; init; }
    public RunDiagnostics? Diagnostics { get; init; }
    public bool ChoseEverything { get; init; }
    public IReadOnlyList<string> ChosenTypes { get; init; } = [];
    public string? OutputFolder { get; init; }
    public IReadOnlyList<ReportResultRow> Results { get; init; } = [];
    public IReadOnlyList<string> LogLines { get; init; } = [];
}

/// <param name="Shown">The result text as the window shows it.</param>
/// <param name="Status">The status as written to <c>_summary.csv</c>.</param>
public sealed record ReportResultRow(string Label, int Records, string Shown, string Status);

/// <summary>
/// Builds the plain-text problem report and the short <c>mailto:</c> link that carries its essentials.
/// Reports hold no QuickBooks records: only requests, statuses, counts, timings, paths and errors.
/// </summary>
public static class ErrorReport
{
    /// <summary>Mail programs and the shell cut off longer links.</summary>
    public const int MaxMailtoLength = 1800;

    public const string SubjectPrefix = "Portage problem: ";

    public const string PasteInstruction =
        "The full report is on your clipboard: click on the empty line below and press Ctrl+V to paste it.";

    private const int MaxEssentialLength = 300;

    private const int DebugLines = 300;

    private const string CheckTwoMarker = "CHECK 2 PASSED: got account '";

    public static string FileName(DateTimeOffset when) => $"_error-report-{when:yyyyMMdd-HHmmss}.txt";

    public static string Build(ReportContext c, DateTimeOffset now)
    {
        var sb = new StringBuilder();
        void Line(string text = "") => sb.Append(text).Append("\r\n");
        void Field(string name, string? value) => Line($"  {name + ":",-22}{value ?? "(not known)"}");
        void Heading(string title) { Line(); Line(title); Line(new string('-', title.Length)); }

        Line($"{c.AppName} problem report");
        Line(new string('=', c.AppName.Length + 15));
        Field("Summary", c.Summary);
        Field("Message shown", c.UserMessage ?? "(none)");
        Field("Failing step", c.FailingStep ?? c.Diagnostics?.CurrentStep ?? "(none)");

        Heading("PROGRAM AND COMPUTER");
        Field("Program", $"{c.AppName} {c.AppVersion}");
        Field("Report time", now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        foreach (var (name, value) in ReportEnvironment.Collect()) Field(name, value);
        Field("Debug log", c.Diagnostics is { } d ? d.DebugLogPath ?? $"(none: {d.DebugLogError})" : null);

        var info = c.Diagnostics?.Host;
        Heading("QuickBooks installation and session");
        Field("COM component", (info?.Registration ?? ComRegistration.Inspect()).Describe());
        Field("Product", info?.ProductName);
        Field("Version", info?.Version);
        Field("Country", info?.Country);
        Field("File mode", info?.FileMode);
        Field("Company file", info?.CompanyFile);
        Field("Company name", info?.CompanyName);
        Field("qbXML version used", HostInfo.XmlVersion);
        Field("qbXML supported", info?.SupportedXmlVersions);

        Heading("WHAT WAS CHOSEN");
        Field("Data types", c.ChoseEverything ? $"everything ({c.ChosenTypes.Count} kinds)" : string.Join(", ", c.ChosenTypes));
        Field("Output folder", c.OutputFolder);

        Heading("RESULTS (as shown on screen)");
        if (c.Results.Count == 0) Line("  (no export was run)");
        foreach (var r in c.Results)
            Line($"  {r.Label,-32} {r.Records,7:N0}  {r.Shown}{(r.Shown == r.Status ? "" : $"   [{r.Status}]")}");

        Heading("ERRORS");
        var any = false;
        if (c.Exception is not null) { Line("  The error behind the message shown:"); AppendException(sb, c.Exception, "    "); any = true; }
        foreach (var f in c.Diagnostics?.Failures ?? [])
        {
            if (ReferenceEquals(f.Exception, c.Exception)) continue;
            Line($"  {f.When:HH:mm:ss.fff}  {f.Step}:");
            AppendException(sb, f.Exception, "    ");
            any = true;
        }
        if (!any) Line("  (none recorded)");

        Heading("TRAIL (connection steps, requests and replies)");
        var trail = c.Diagnostics?.Trail ?? [];
        if (trail.Count == 0) Line("  (empty)");
        foreach (var t in trail) Line("  " + t);

        Heading("_log.txt");
        if (c.LogLines.Count == 0) Line("  (empty)");
        foreach (var l in RedactLog(c.LogLines)) Line("  " + l);

        Heading($"DEBUG LOG (last {DebugLines} lines)");
        var debug = c.Diagnostics?.RecentLines(DebugLines) ?? [];
        // QuickBooks' SDK log copies whole requests and replies when DumpRequestData is on, and the report promises no records.
        var dropSdkLines = c.Diagnostics?.SdkLogMayContainRecords == true;
        if (dropSdkLines) Line("  (lines from QuickBooks' own SDK log are left out: it is set to record company data)");
        if (debug.Count == 0) Line("  (empty)");
        foreach (var l in RedactLog(debug))
            if (!dropSdkLines || !l.Contains("] QBSDK ", StringComparison.Ordinal)) Line("  " + l);
        return sb.ToString();
    }

    /// <summary>
    /// A <c>mailto:</c> link at most <see cref="MaxMailtoLength"/> characters long: subject, a line asking what happened,
    /// the essentials trimmed to fit, and the instruction to paste the full report from the clipboard.
    /// </summary>
    /// <param name="recipient">The maintainer's address, or empty for a draft without a recipient.</param>
    public static string BuildMailto(ReportContext c, string? recipient, string? reportFile, DateTimeOffset now)
    {
        var subject = SubjectPrefix + Shorten(c.Summary, 90);
        const string intro = "Please write a line or two here about what you were doing when this happened:\r\n\r\n\r\n--- Details ---\r\n";
        const string closing = "\r\n" + PasteInstruction + "\r\n\r\n";
        var to = string.IsNullOrWhiteSpace(recipient) ? "" : Uri.EscapeDataString(recipient.Trim()).Replace("%40", "@");
        string Link(string body) => $"mailto:{to}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(body)}";

        var failure = c.Exception ?? c.Diagnostics?.Failures.LastOrDefault()?.Exception;
        var failed = c.Results.Where(r => ExportTypeResult.IsProblem(r.Status)).Select(r => r.Label).ToList();
        (string Name, string? Value)[] essentials =
        [
            ("Program", $"{c.AppName} {c.AppVersion}"),
            ("Time", now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)),
            ("Message shown", c.UserMessage),
            ("Step", c.FailingStep ?? c.Diagnostics?.CurrentStep),
            ("Error", failure is null ? null : $"0x{failure.HResult:X8} {failure.GetType().Name}: {failure.Message}"),
            ("Failed", failed.Count == 0 ? null : string.Join(", ", failed)),
            ("Report file", reportFile),
        ];

        var details = new StringBuilder();
        foreach (var (name, full) in essentials)
        {
            if (string.IsNullOrWhiteSpace(full)) continue;
            // No single line may crowd out the ones after it; the full text is in the pasted report.
            var value = Shorten(full, MaxEssentialLength);
            var line = $"{name}: {value}\r\n";
            if (Link(intro + details + line + closing).Length <= MaxMailtoLength) { details.Append(line); continue; }

            // Keep as much of this line as fits; percent-encoding makes the length non-linear, so search for it.
            int lo = 0, hi = value.Length;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) / 2;
                if (Link(intro + details + $"{name}: {value[..mid]}…\r\n" + closing).Length <= MaxMailtoLength) lo = mid; else hi = mid - 1;
            }
            if (lo >= 12) details.Append($"{name}: {value[..lo]}…\r\n");
        }
        return Link(intro + details + closing);
    }

    /// <summary>Removes the one log line that contains record data (the first account's name).</summary>
    public static IEnumerable<string> RedactLog(IEnumerable<string> lines) =>
        lines.Select(l => l.IndexOf(CheckTwoMarker, StringComparison.Ordinal) is var i and >= 0
            ? l[..(i + CheckTwoMarker.Length - 1)] + "(account name left out of this report)"
            : l);

    public static void AppendException(StringBuilder sb, Exception ex, string indent)
    {
        for (var (e, depth) = (ex, 0); e is not null && depth < 10; e = e.InnerException, depth++)
        {
            sb.Append(indent).Append(depth == 0 ? "" : "Inner: ").Append(e.GetType().FullName)
              .Append($" (HRESULT 0x{e.HResult:X8})").Append("\r\n");
            sb.Append(indent).Append("  Message: ").Append(e.Message).Append("\r\n");
            if (e.StackTrace is { } stack)
                foreach (var frame in stack.Split('\n'))
                    sb.Append(indent).Append("  ").Append(frame.TrimEnd('\r')).Append("\r\n");
            if (e is AggregateException agg && agg.InnerExceptions.Count > 1)
                foreach (var inner in agg.InnerExceptions.Skip(1)) AppendException(sb, inner, indent + "  ");
        }
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}

/// <summary>Facts about the computer and process for problem reports. Never throws.</summary>
public static class ReportEnvironment
{
    public static IEnumerable<(string Name, string Value)> Collect()
    {
        yield return ("Windows", Safe(WindowsVersion));
        yield return (".NET runtime", RuntimeInformation.FrameworkDescription);
        yield return ("Process", $"{(Environment.Is64BitProcess ? "64-bit" : "32-bit")} on a {(Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit")} Windows ({RuntimeInformation.ProcessArchitecture})");
        yield return ("Display scale", Safe(() => $"{GetDpiForSystem() * 100 / 96}% ({GetDpiForSystem()} dpi)"));
        yield return ("UI culture", $"{CultureInfo.CurrentUICulture.Name} (formats: {CultureInfo.CurrentCulture.Name})");
        yield return ("Running from", Environment.ProcessPath ?? "(unknown)");
    }

    private static string WindowsVersion()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var build = key?.GetValue("CurrentBuildNumber") as string;
        var ubr = key?.GetValue("UBR") is int u ? $".{u}" : "";
        return $"{RuntimeInformation.OSDescription}, {key?.GetValue("ProductName")} {key?.GetValue("DisplayVersion")}, build {build}{ubr}";
    }

    private static string Safe(Func<string> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException
                                   or EntryPointNotFoundException or DllNotFoundException)
        {
            return $"(could not read: {ex.Message})";
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();
}

/// <summary>Saves full reports where the maintainer's instructions say to look for them.</summary>
public static class ReportStore
{
    /// <summary>
    /// <c>Portage\Reports</c> under Simple Ledger's data folder: <c>SIMPLE_LEDGER_HOME</c> when set (as Simple Ledger itself
    /// honours it), else <c>%LOCALAPPDATA%\SimpleLedger</c>.
    /// </summary>
    public static string FallbackFolder => Path.Combine(DataHome, "Portage", "Reports");

    /// <summary>Simple Ledger's data folder: <c>SIMPLE_LEDGER_HOME</c> when set, else <c>%LOCALAPPDATA%\SimpleLedger</c>.</summary>
    public static string DataHome =>
        Environment.GetEnvironmentVariable("SIMPLE_LEDGER_HOME") is { Length: > 0 } home
            ? Path.GetFullPath(home)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleLedger");

    /// <summary>
    /// Writes the report into <paramref name="outputFolder"/> when it exists and is writable, otherwise into
    /// <see cref="FallbackFolder"/>. Returns the path, or null with <paramref name="error"/> when neither worked.
    /// </summary>
    public static string? Save(string report, string? outputFolder, DateTimeOffset when, out Exception? error)
    {
        error = null;
        var name = ErrorReport.FileName(when);
        foreach (var folder in new[] { outputFolder, FallbackFolder })
        {
            if (folder is null || (folder != FallbackFolder && !Directory.Exists(folder))) continue;
            try
            {
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, name);
                File.WriteAllText(path, report, new UTF8Encoding(true));
                return path;
            }
            catch (Exception ex) when (OutputProblems.IsFileSystemFailure(ex) || ex is ArgumentException or NotSupportedException)
            {
                error = ex;
            }
        }
        return null;
    }
}
