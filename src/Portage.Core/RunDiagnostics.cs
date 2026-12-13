using System.Globalization;
using Microsoft.Win32;

namespace Portage.Core;

/// <summary>
/// Everything a problem report needs to explain a run without access to the user's machine: a timestamped trail of
/// connection steps and requests, what is known about QuickBooks, and every failure with its exception.
/// Holds no QuickBooks data: requests are recorded, responses only as status, counts and timings.
/// </summary>
public sealed class RunDiagnostics
{
    private readonly object _gate = new();
    private readonly List<string> _trail = [];
    private readonly List<RecordedFailure> _failures = [];

    public HostInfo Host { get; } = new();

    /// <summary>The step that was last started, for "where did it fail".</summary>
    public string CurrentStep { get; private set; } = "Not connected yet";

    public void Step(string step)
    {
        CurrentStep = step;
        Add(step);
    }

    public void Note(string message) => Add(message);

    public void Request(string type, int batch, int variant, string variantDescription, bool iterator, bool ownerId) =>
        Add($"REQUEST {type}QueryRq batch {batch}, retry step {variant + 1} ({variantDescription}), " +
            $"iterator={(iterator ? "yes" : "no")}, OwnerID={(ownerId ? "yes" : "no")}");

    public void Response(string type, string statusCode, string statusMessage, int records, string? remaining, TimeSpan duration) =>
        Add($"RESPONSE {type}QueryRs statusCode={statusCode} statusMessage=\"{statusMessage}\" records={records} " +
            $"remaining={remaining ?? "-"} took {duration.TotalSeconds:0.000}s");

    /// <summary>A request QuickBooks refused or failed on; the request XML is kept because it holds no customer data.</summary>
    public void RequestFailed(string type, string variantDescription, string requestXml, Exception ex, TimeSpan duration)
    {
        Add($"FAILED {type}QueryRq ({variantDescription}) after {duration.TotalSeconds:0.000}s: {Describe(ex)}" +
            $"{Environment.NewLine}      request sent: {requestXml}");
        Failure($"{type}: request {variantDescription}", ex, record: false);
    }

    public void Failure(string step, Exception ex) => Failure(step, ex, record: true);

    public IReadOnlyList<string> Trail { get { lock (_gate) return _trail.ToList(); } }

    public IReadOnlyList<RecordedFailure> Failures { get { lock (_gate) return _failures.ToList(); } }

    public static string Describe(Exception ex) => $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}";

    private void Failure(string step, Exception ex, bool record)
    {
        if (record) Add($"ERROR during '{step}': {Describe(ex)}");
        lock (_gate)
            if (!_failures.Any(f => ReferenceEquals(f.Exception, ex)))
                _failures.Add(new RecordedFailure(DateTimeOffset.Now, step, ex));
    }

    private void Add(string message)
    {
        var line = $"[{DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)}] {message}";
        lock (_gate) _trail.Add(line);
    }
}

public sealed record RecordedFailure(DateTimeOffset When, string Step, Exception Exception);

/// <summary>What is known about the QuickBooks installation and session; null means "not found out".</summary>
public sealed class HostInfo
{
    public const string XmlVersion = "16.0";

    public ComRegistration? Registration { get; set; }
    public string? ProductName { get; set; }
    public string? Version { get; set; }
    public string? Country { get; set; }
    public string? FileMode { get; set; }
    public string? SupportedXmlVersions { get; set; }
    public string? CompanyFile { get; set; }
    public string? CompanyName { get; set; }
}

/// <summary>Where the QBXMLRP2 COM class is registered, in the 64-bit and 32-bit registry views.</summary>
public sealed record ComRegistration(string? Clsid, string? Server64, string? Server32, string? Error = null)
{
    public const string ProgId = "QBXMLRP2.RequestProcessor";

    public bool Registered64 => Server64 is not null;
    public bool Registered32 => Server32 is not null;

    public string Describe() =>
        Error is not null ? $"{ProgId}: could not read the registry: {Error}"
        : Clsid is null
            ? $"{ProgId} is not registered (neither 64-bit nor 32-bit)"
            : $"{ProgId} CLSID {Clsid}; 64-bit: {Server64 ?? "not registered"}; 32-bit: {Server32 ?? "not registered"}";

    /// <summary>Reads the registration without creating the object. Never throws: registry trouble is reported as text.</summary>
    public static ComRegistration Inspect()
    {
        try
        {
            string? clsid = null, server64 = null, server32 = null;
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
                var id = root.OpenSubKey(ProgId + @"\CLSID")?.GetValue(null) as string;
                if (id is null) continue;
                clsid ??= id;
                using var cls = root.OpenSubKey(@"CLSID\" + id);
                var server = (cls?.OpenSubKey("InprocServer32")?.GetValue(null) as string is { } inproc ? "in-process " + inproc : null)
                    ?? (cls?.OpenSubKey("LocalServer32")?.GetValue(null) as string is { } local ? "local server " + local : null)
                    ?? "registered (server path missing)";
                if (view == RegistryView.Registry64) server64 = server; else server32 = server;
            }
            return new ComRegistration(clsid, server64, server32);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return new ComRegistration(null, null, null, ex.Message);
        }
    }
}
