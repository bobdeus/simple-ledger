using System.Globalization;
using Microsoft.Win32;

namespace Portage.Core;

/// <summary>
/// Everything a problem report needs to explain a run without access to the user's machine: a timestamped trail of
/// connection steps and requests, what is known about QuickBooks, and every failure with its exception.
/// The trail holds no QuickBooks data: requests are recorded, responses only as status, counts and timings.
/// The same lines, plus debug-only ones, form the debug stream, written to the debug log file as they happen; that stream
/// additionally carries QuickBooks window titles (which include the company name) and lines from QuickBooks' own SDK log.
/// </summary>
public sealed class RunDiagnostics : IDisposable
{
    private const int RingSize = 5000;
    private static readonly TimeSpan WaitReportEvery = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly List<string> _trail = [];
    private readonly List<RecordedFailure> _failures = [];
    private readonly Queue<string> _ring = new();
    private readonly SdkLogTail _sdkLog = new();
    private readonly CallWatcher _watcher;
    private DebugLogFile? _file;
    private ComRegistration? _registration;
    private string? _lastSignature;
    private string _quickBooksSummary = "Not checked yet";
    private bool _captureRawXml;
    private int _xmlCounter;
    private bool _disposed;

    public RunDiagnostics() => _watcher = new CallWatcher(Tick);

    public HostInfo Host { get; } = new();

    /// <summary>The step that was last started, for "where did it fail".</summary>
    public string CurrentStep { get; private set; } = "Not connected yet";

    /// <summary>
    /// Every trail and debug line, in order, as it is written. Raised on any thread while a lock is held, so handlers
    /// must only enqueue the line and return.
    /// </summary>
    public event Action<string>? LineWritten;

    /// <summary>Raised when the call in flight or the QuickBooks conclusion changes, and on every watch tick; on any thread.</summary>
    public event Action? WaitChanged;

    /// <summary>The debug log file, or null when there is none (see <see cref="DebugLogError"/>).</summary>
    public string? DebugLogPath { get; private set; }

    /// <summary>Why there is no debug log file, or why writing it stopped.</summary>
    public string? DebugLogError { get; private set; }

    /// <summary>The most recently started call into QuickBooks that has not returned, or null.</summary>
    public WaitStatus? CurrentWait => _watcher.Current;

    /// <summary>The last one-line conclusion about QuickBooks.</summary>
    public string QuickBooksSummary { get { lock (_gate) return _quickBooksSummary; } }

    /// <summary>True when QuickBooks' own SDK log is set to include whole requests and replies (company records).</summary>
    public bool SdkLogMayContainRecords => _sdkLog.MayContainRecords;

    /// <summary>Whether every request and reply is also saved, in full, beside the debug log.</summary>
    public bool CaptureRawXml
    {
        get { lock (_gate) return _captureRawXml; }
        set
        {
            lock (_gate)
            {
                if (_captureRawXml == value) return;
                _captureRawXml = value;
            }
            Note(value
                ? $"Saving raw QuickBooks requests and replies turned on: they go to {RawXmlFolder() ?? "(nowhere: there is no debug log folder)"} and contain company records"
                : "Saving raw QuickBooks requests and replies turned off (the files already saved contain company records)");
        }
    }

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

    /// <summary>A debug-only line: written to the debug stream but not to the trail. Each line of a multi-line message gets the category.</summary>
    public void Debug(string category, string message)
    {
        var stamp = Stamp();
        lock (_gate)
            foreach (var part in message.Split('\n'))
                Emit($"[{stamp}] {category,-6} {part.TrimEnd('\r')}");
    }

    /// <summary>The most recent lines of the debug stream, oldest first.</summary>
    public IReadOnlyList<string> RecentLines(int max)
    {
        lock (_gate) return _ring.Skip(Math.Max(0, _ring.Count - max)).ToList();
    }

    /// <summary>
    /// Starts the debug log file and writes the header: the program, the computer and session, the COM registration,
    /// QuickBooks' SDK log and a first look at QuickBooks. Never throws; without a file the stream stays in memory.
    /// </summary>
    public void StartDebugLog(string appName, string appVersion, IReadOnlyList<string> args)
    {
        try
        {
            var folder = Path.Combine(ReportStore.DataHome, "Portage", "Logs");
            var path = Path.Combine(folder, $"{DebugLogFile.Prefix}{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log");
            var file = DebugLogFile.TryOpen(path, out var error);
            lock (_gate)
            {
                _file = file;
                DebugLogPath = file is null ? null : path;
                DebugLogError = error;
            }
            if (error is not null) Debug("ERR", error + "; the debug log is kept in memory only");
            else DebugLogFile.DeleteOld(folder);

            Debug("ENV", $"{appName} {appVersion}, pid {Environment.ProcessId}, 64-bit process: {YesNo(Environment.Is64BitProcess)}");
            Debug("ENV", $"Program: {Environment.ProcessPath ?? "(unknown)"}");
            Debug("ENV", $"Command line arguments: {(args.Count == 0 ? "(none)" : string.Join(" ", args.Select(Quote)))}");
            Debug("ENV", $"Debug log: {DebugLogPath ?? "(none: " + DebugLogError + ")"}");
            foreach (var (name, value) in ReportEnvironment.Collect()) Debug("ENV", $"{name}: {value}");
            WriteSessionHeader();

            var registration = ComRegistration.Inspect();
            lock (_gate) _registration = registration;
            Debug("ENV", "COM: " + registration.Describe());

            var snapshot = QuickBooksProbe.Capture();
            _sdkLog.Resolve(ProgramFolders(snapshot), registration);
            foreach (var line in _sdkLog.Describe()) Debug("ENV", line);
            WriteProbe("startup", snapshot);
        }
        catch (Exception ex)
        {
            Debug("ERR", "Starting the debug log failed: " + ex);
        }
    }

    /// <summary>Looks at QuickBooks now and writes everything seen. Never throws.</summary>
    public QuickBooksSnapshot Probe(string reason)
    {
        var snapshot = QuickBooksProbe.Capture();
        try
        {
            WriteProbe(reason, snapshot);
        }
        catch (Exception ex)
        {
            Debug("ERR", $"Checking QuickBooks ({reason}) failed: {ex}");
        }
        return snapshot;
    }

    /// <summary>
    /// Marks a blocking call into QuickBooks as in flight until the result is disposed. While any call is in flight QuickBooks
    /// is checked every couple of seconds, and changes, QuickBooks' own SDK log and "still waiting" lines are written.
    /// </summary>
    public IDisposable Watch(string call)
    {
        var active = _watcher.Start(call);
        Debug("CALL", $"{call} started");
        RaiseWaitChanged();
        return new WatchHandle(this, active);
    }

    /// <summary>Saves a request or reply in full beside the debug log when <see cref="CaptureRawXml"/> is on. Never throws.</summary>
    /// <param name="kind"><c>request</c> (which starts a new number) or <c>reply</c> (which reuses it).</param>
    public void SaveRawXml(string name, string kind, string xml)
    {
        string? folder;
        int number;
        lock (_gate)
        {
            if (!_captureRawXml) return;
            folder = RawXmlFolder();
            if (kind == "request") _xmlCounter++;
            number = _xmlCounter;
        }
        if (folder is null) return;
        try
        {
            var safe = string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
            var path = Path.Combine(folder, $"{number:0000}-{safe}-{kind}.xml");
            Directory.CreateDirectory(folder);
            File.WriteAllText(path, xml, new System.Text.UTF8Encoding(false));
            Debug("XML", $"{kind} saved to {path}");
        }
        catch (Exception ex)
        {
            Debug("ERR", $"Saving the raw {kind} ({name}) failed: {Describe(ex)}");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        Debug("ENV", "Portage is closing; end of the debug log");
        _watcher.Dispose();
        lock (_gate)
        {
            _file?.Dispose();
            _file = null;
        }
    }

    private void Failure(string step, Exception ex, bool record)
    {
        if (record) Add($"ERROR during '{step}': {Describe(ex)}");
        bool added;
        lock (_gate)
        {
            added = !_failures.Any(f => ReferenceEquals(f.Exception, ex));
            if (added) _failures.Add(new RecordedFailure(DateTimeOffset.Now, step, ex));
        }
        // The same exception is often reported twice (by the request and by the step around it); dump it once.
        if (!added) return;
        Debug("ERR", $"'{step}' failed: {ex}");
        for (var inner = ex; inner is not null; inner = inner.InnerException)
            Debug("ERR", $"  {inner.GetType().FullName}: HResult 0x{inner.HResult:X8}, Source {inner.Source ?? "(none)"}");
        Probe("after a failure");
    }

    private void Add(string message)
    {
        var line = $"[{Stamp()}] {message}";
        lock (_gate)
        {
            _trail.Add(line);
            Emit(line);
        }
    }

    /// <summary>Writes one line to the file, the ring and the listeners; the caller holds <see cref="_gate"/>.</summary>
    private void Emit(string line)
    {
        if (_file is not null && !_file.TryWrite(line))
        {
            DebugLogError = _file.Error;
            _file = null;
            Emit($"[{Stamp()}] {"ERR",-6} {DebugLogError}; the debug log continues in memory only");
        }
        _ring.Enqueue(line);
        while (_ring.Count > RingSize) _ring.Dequeue();
        LineWritten?.Invoke(line);
    }

    private void WriteSessionHeader()
    {
        string account;
        try { account = System.Security.Principal.WindowsIdentity.GetCurrent().Name; }
        catch (SystemException ex) { account = $"{Environment.UserDomainName}\\{Environment.UserName} ({ex.Message})"; }

        string remote, elevated, session;
        try
        {
            session = Win32.SessionOf(Environment.ProcessId)?.ToString(CultureInfo.InvariantCulture) ?? "unknown";
            remote = YesNo(Win32.IsRemoteSession());
            var own = Win32.Elevation(Win32.GetCurrentProcess(), out _, out var problem);
            elevated = own is { } e ? YesNo(e) : $"unknown ({problem})";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            session = remote = elevated = $"unknown ({ex.Message})";
        }
        Debug("ENV", $"Windows account {account}, Windows session {session}, " +
                     $"SESSIONNAME={Environment.GetEnvironmentVariable("SESSIONNAME") ?? "(not set)"}, " +
                     $"CLIENTNAME={Environment.GetEnvironmentVariable("CLIENTNAME") ?? "(not set)"}, " +
                     $"remote session: {remote}, elevated: {elevated}");
    }

    private void WriteProbe(string reason, QuickBooksSnapshot snapshot)
    {
        lock (_gate)
        {
            Debug("QB", $"check ({reason}):");
            foreach (var line in snapshot.Describe()) Debug("QB", "  " + line);
            _lastSignature = snapshot.Signature;
            _quickBooksSummary = snapshot.Summary;
        }
        PumpSdkLog(snapshot);
        RaiseWaitChanged();
    }

    private void Tick(IReadOnlyList<ActiveCall> active)
    {
        try
        {
            var snapshot = QuickBooksProbe.Capture();
            string summary;
            lock (_gate)
            {
                if (snapshot.Signature != _lastSignature)
                {
                    foreach (var line in snapshot.Describe()) Debug("QB", "change: " + line);
                    _lastSignature = snapshot.Signature;
                }
                summary = _quickBooksSummary = snapshot.Summary;
            }
            PumpSdkLog(snapshot);
            foreach (var call in active)
            {
                var seconds = (int)call.Elapsed.Elapsed.TotalSeconds;
                if (seconds < call.NextWaitReport) continue;
                Debug("WAIT", $"still inside {call.Status.Call} after {seconds}s | {summary}");
                call.NextWaitReport = (seconds / (int)WaitReportEvery.TotalSeconds + 1) * (int)WaitReportEvery.TotalSeconds;
            }
        }
        catch (Exception ex)
        {
            Debug("ERR", "Watching QuickBooks failed: " + Describe(ex));
        }
        RaiseWaitChanged();
    }

    private void PumpSdkLog(QuickBooksSnapshot snapshot)
    {
        ComRegistration? registration;
        lock (_gate) registration = _registration;
        _sdkLog.Pump(ProgramFolders(snapshot), registration, line => Debug("QBSDK", line));
    }

    private void EndWatch(ActiveCall call)
    {
        _watcher.End(call);
        Debug("CALL", $"{call.Status.Call} ended after {call.Elapsed.Elapsed.TotalSeconds:0.000}s");
        RaiseWaitChanged();
    }

    private void RaiseWaitChanged()
    {
        try { WaitChanged?.Invoke(); }
        catch (Exception ex) { Debug("ERR", "A WaitChanged handler failed: " + Describe(ex)); }
    }

    private string? RawXmlFolder() =>
        DebugLogPath is { } path ? Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "-xml") : null;

    private static IEnumerable<string> ProgramFolders(QuickBooksSnapshot snapshot) =>
        snapshot.Processes.Select(p => p.ImagePath).OfType<string>().Select(Path.GetDirectoryName).OfType<string>();

    private static string Stamp() => DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static string Quote(string arg) => arg.Contains(' ') ? $"\"{arg}\"" : arg;

    /// <summary>Ends a watched call once, whichever thread disposes it first.</summary>
    private sealed class WatchHandle(RunDiagnostics owner, ActiveCall call) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.EndWatch(call);
        }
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
