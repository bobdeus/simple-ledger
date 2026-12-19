using System.Runtime.InteropServices;

namespace Portage.Core;

/// <summary>A session with QuickBooks Desktop through the late-bound QBXMLRP2 COM component.</summary>
public sealed class ComCompanySession : ICompanySession
{
    // QuickBooks remembers the user's permission grant under this exact application name.
    private const string AppName = "Read-only data export";

    private const int ConnectionTypeLocalDesktop = 1;
    private const int FileModeDoNotCare = 2;
    private const int ClassNotRegistered = unchecked((int)0x80040154);
    private static readonly TimeSpan DisconnectWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan QueueWaitWorthNoting = TimeSpan.FromSeconds(1);

    private readonly StaWorker _worker;
    private readonly dynamic _processor;
    private readonly string _ticket;
    private readonly RunDiagnostics _diagnostics;
    private bool _disposed;

    private ComCompanySession(StaWorker worker, dynamic processor, string ticket, RunDiagnostics diagnostics)
    {
        _worker = worker;
        _processor = processor;
        _ticket = ticket;
        _diagnostics = diagnostics;
    }

    /// <summary>
    /// Connects and begins a session. Completion can take minutes: QuickBooks waits for the user to answer its
    /// permission box before BeginSession returns. Cancelling stops waiting; the connection is then closed in the
    /// background whenever QuickBooks lets go.
    /// </summary>
    /// <param name="companyFilePath">Company file to open, or null for the one open in QuickBooks now.</param>
    public static async Task<ComCompanySession> OpenAsync(string? companyFilePath, ExportLog log, RunDiagnostics diagnostics, CancellationToken ct)
    {
        var worker = new StaWorker("QuickBooks COM");
        dynamic? processor = null;
        var connectionOpen = false;
        var opening = worker.InvokeAsync(() =>
        {
            diagnostics.Debug("CALL", $"QuickBooks COM thread: managed id {Environment.CurrentManagedThreadId}, " +
                                      $"apartment {Thread.CurrentThread.GetApartmentState()}");
            log.Write("Step 1: loading the QuickBooks connection component ...");
            diagnostics.Step("Connect step 1: loading the QuickBooks connection component");
            var registration = ComRegistration.Inspect();
            diagnostics.Host.Registration = registration;
            diagnostics.Note("COM registration: " + registration.Describe());
            var type = Type.GetTypeFromProgID(ComRegistration.ProgId) ?? throw NotInstalled(registration, null);
            using (diagnostics.Watch($"CreateInstance({ComRegistration.ProgId})"))
                processor = CreateProcessor(type, registration, diagnostics);
            NoteProcessorVersion(processor, diagnostics);

            log.Write("Step 2: opening a connection ...");
            diagnostics.Step($"Connect step 2: OpenConnection2(\"\", \"{AppName}\", {ConnectionTypeLocalDesktop})");
            using (diagnostics.Watch("OpenConnection2"))
                Call(diagnostics, () => { processor.OpenConnection2("", AppName, ConnectionTypeLocalDesktop); });
            connectionOpen = true;

            log.Write("Step 3: WAITING FOR YOU. Go to QuickBooks, answer the permission box and click Continue.");
            diagnostics.Step($"Connect step 3: BeginSession(\"{companyFilePath ?? ""}\", {FileModeDoNotCare}), waiting for the user in QuickBooks");
            string ticket;
            using (diagnostics.Watch("BeginSession"))
                ticket = Call(diagnostics, () => (string)processor.BeginSession(companyFilePath ?? "", FileModeDoNotCare));
            log.Write("Connected.");
            diagnostics.Step("Connected: session started");
            NoteSessionVersions(processor, ticket, diagnostics);
            diagnostics.Host.CompanyFile = TryGetCompanyFile(processor, ticket, diagnostics);
            return new ComCompanySession(worker, processor, ticket, diagnostics);
        });

        try
        {
            return await opening.WaitAsync(ct);
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException)
            {
                diagnostics.Step("Connect: the user stopped waiting for QuickBooks");
                _ = opening.ContinueWith(t => diagnostics.Note("Connect attempt that was no longer waited for ended with: "
                    + RunDiagnostics.Describe(t.Exception!.InnerException!)), TaskContinuationOptions.OnlyOnFaulted);
            }
            // Queued behind any call still in progress, so it runs once QuickBooks lets go; never waited for here.
            _ = worker.InvokeAsync(() =>
            {
                if (opening.IsCompletedSuccessfully) opening.Result.EndSessionQuietly();
                if (connectionOpen) TryRun("CloseConnection", () => { processor!.CloseConnection(); }, diagnostics);
                if (processor is not null) Marshal.FinalReleaseComObject(processor);
            });
            worker.Stop(TimeSpan.Zero);
            throw;
        }
    }

    public string ProcessRequest(string requestXml)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var queued = System.Diagnostics.Stopwatch.StartNew();
        return _worker.InvokeAsync(() =>
        {
            if (queued.Elapsed > QueueWaitWorthNoting)
                _diagnostics.Debug("CALL", $"ProcessRequest waited {queued.Elapsed.TotalSeconds:0.000}s for the QuickBooks COM thread " +
                                           "(an earlier call was still running) before it started");
            return Call(_diagnostics, () => (string)_processor.ProcessRequest(_ticket, requestXml));
        }).GetAwaiter().GetResult();
    }

    /// <summary>Ends the session and closes the connection, waiting a few seconds at most for a QuickBooks that has hung.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var closing = _worker.InvokeAsync(() =>
        {
            EndSessionQuietly();
            TryRun("CloseConnection", () => { _processor.CloseConnection(); }, _diagnostics);
            Marshal.FinalReleaseComObject(_processor);
        });
        if (!_worker.Stop(DisconnectWait) || !closing.IsCompleted)
            _diagnostics.Note($"Disconnect: QuickBooks did not finish the previous call within {DisconnectWait.TotalSeconds:0}s; the connection was abandoned");
        else
            _diagnostics.Note("Disconnected: EndSession and CloseConnection called");
    }

    private void EndSessionQuietly() => TryRun("EndSession", () => { _processor.EndSession(_ticket); }, _diagnostics);

    private static Exception NotInstalled(ComRegistration registration, Exception? inner) =>
        registration is { Registered64: false, Registered32: true }
            ? new ConnectorNotInstalledException(
                $"{ComRegistration.ProgId} is registered only for 32-bit programs ({registration.Server32}); this program is 64-bit.", true, inner)
            : new ConnectorNotInstalledException(
                inner?.Message ?? $"The COM component '{ComRegistration.ProgId}' is not registered on this computer.", false, inner);

    private static dynamic CreateProcessor(Type type, ComRegistration registration, RunDiagnostics diagnostics)
    {
        try
        {
            return Activator.CreateInstance(type)!;
        }
        catch (COMException ex) when (ex.HResult == ClassNotRegistered)
        {
            throw NotInstalled(registration, ex);
        }
        catch (COMException ex)
        {
            DebugComFailure(diagnostics, ex);
            throw new SessionCallException(ex.Message, ex.HResult, ex);
        }
    }

    // Only for the report, so a QuickBooks that does not offer this call must not fail the connection.
    private static string? TryGetCompanyFile(dynamic processor, string ticket, RunDiagnostics diagnostics)
    {
        try
        {
            using (diagnostics.Watch("GetCurrentCompanyFileName"))
                return (string)processor.GetCurrentCompanyFileName(ticket);
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException)
        {
            diagnostics.Note("GetCurrentCompanyFileName not available: " + RunDiagnostics.Describe(ex));
            return null;
        }
    }

    // Purely informational, like TryGetCompanyFile: an older or unusual request processor must not fail the connection.
    private static void NoteProcessorVersion(dynamic processor, RunDiagnostics diagnostics)
    {
        try
        {
            object major = processor.MajorVersion, minor = processor.MinorVersion;
            object level = processor.ReleaseLevel, number = processor.ReleaseNumber;
            diagnostics.Note($"Request processor version {major}.{minor}, release level {level}, release number {number}");
        }
        catch (Exception ex) when (IsLateBindingFailure(ex))
        {
            diagnostics.Note("Request processor version not available: " + RunDiagnostics.Describe(ex));
        }
    }

    private static void NoteSessionVersions(dynamic processor, string ticket, RunDiagnostics diagnostics)
    {
        try
        {
            object versions = processor.QBXMLVersionsForSession(ticket);
            var list = versions is System.Collections.IEnumerable items and not string
                ? string.Join(", ", items.Cast<object?>())
                : versions?.ToString() ?? "(none)";
            diagnostics.Note($"qbXML versions this QuickBooks accepts: {list} (Portage sends {HostInfo.XmlVersion})");
        }
        catch (Exception ex) when (IsLateBindingFailure(ex))
        {
            diagnostics.Note("qbXML versions for the session not available: " + RunDiagnostics.Describe(ex));
        }
    }

    private static bool IsLateBindingFailure(Exception ex) =>
        ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException
            or InvalidComObjectException or MissingMemberException or NotSupportedException or ArgumentException;

    private static void DebugComFailure(RunDiagnostics diagnostics, COMException ex) =>
        diagnostics.Debug("ERR", $"COM call failed: HRESULT 0x{ex.HResult:X8}, Source {ex.Source ?? "(none)"}: {ex.Message}");

    private static T Call<T>(RunDiagnostics diagnostics, Func<T> call)
    {
        try
        {
            return call();
        }
        catch (COMException ex)
        {
            DebugComFailure(diagnostics, ex);
            throw new SessionCallException(ex.Message, ex.HResult, ex);
        }
        catch (InvalidComObjectException ex)
        {
            throw new SessionCallException(ex.Message, unchecked((int)0x80010108), ex);
        }
    }

    private static void Call(RunDiagnostics diagnostics, Action call) => Call(diagnostics, () => { call(); return true; });

    // Disconnecting is best effort: QuickBooks may already have closed or dropped the session.
    private static void TryRun(string call, Action action, RunDiagnostics diagnostics)
    {
        try
        {
            using (diagnostics.Watch(call)) action();
        }
        catch (Exception ex) when (ex is COMException or InvalidComObjectException)
        {
            diagnostics.Debug("CALL", $"{call} failed and was ignored (disconnecting is best effort): {RunDiagnostics.Describe(ex)}");
        }
    }
}
