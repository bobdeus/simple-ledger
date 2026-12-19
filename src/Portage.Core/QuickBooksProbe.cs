using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Portage.Core;

/// <summary>A main QuickBooks program (QBW) as seen from outside; null means "Windows would not say".</summary>
public sealed record QuickBooksProcess(
    string Name, int Id, int? SessionId, DateTime? Started, string? ImagePath, bool? Is32Bit, bool? Elevated, string? ElevationProblem, string? Account);

/// <summary>A visible top-level window of a main QuickBooks program.</summary>
public sealed record QuickBooksWindow(
    IntPtr Handle, int ProcessId, string ClassName, string Title, bool Enabled, IntPtr Owner, bool Minimised, bool Hung, bool Foreground);

/// <summary>Another QuickBooks or Intuit program (database server, update service and so on).</summary>
public sealed record QuickBooksHelper(string Name, int Id, int? SessionId);

/// <summary>What QuickBooks looked like from outside at one moment, with a plain-English conclusion.</summary>
public sealed class QuickBooksSnapshot
{
    public required DateTimeOffset Taken { get; init; }
    public required IReadOnlyList<QuickBooksProcess> Processes { get; init; }
    public required IReadOnlyList<QuickBooksHelper> Helpers { get; init; }

    /// <summary>Visible top-level windows of the main processes; hidden ones are only counted.</summary>
    public required IReadOnlyList<QuickBooksWindow> Windows { get; init; }

    public required IReadOnlyDictionary<int, int> HiddenWindows { get; init; }
    public required int? OwnSessionId { get; init; }
    public required bool? OwnElevated { get; init; }
    public required TimeSpan Took { get; init; }

    /// <summary>What could not be looked at, if anything.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>One plain-English conclusion; the first rule that matches wins.</summary>
    public string Summary
    {
        get
        {
            // An elevated QuickBooks usually can't be opened by a Portage that isn't, so its elevation reads as unknown, not "yes".
            var shutOut = OwnElevated == false && Processes.Any(p => p.Elevated is null && p.SessionId == OwnSessionId
                && p.ElevationProblem?.StartsWith("access denied", StringComparison.Ordinal) == true);
            return shutOut
                ? Conclusion + "; Windows would not let Portage look inside it, which usually means QuickBooks is running as administrator and Portage is not"
                : Conclusion;
        }
    }

    private string Conclusion
    {
        get
        {
            if (Processes.Count == 0) return "QuickBooks is not running (no QBW process found)";

            if (OwnSessionId is { } own && Processes.All(p => p.SessionId is { } s && s != own))
                return $"QuickBooks is running in Windows session {string.Join(" and ", Processes.Select(p => p.SessionId).Distinct())}, " +
                       $"Portage is in session {own}: it cannot be reached from here";

            if (OwnElevated is { } ownElevated && Processes.FirstOrDefault(p => p.Elevated is { } e && e != ownElevated) is { } differs)
                return differs.Elevated == true
                    ? "QuickBooks is running as administrator and Portage is not"
                    : "Portage is running as administrator and QuickBooks is not";

            if (Windows.Any(w => w.Hung)) return "QuickBooks is not responding (frozen)";

            foreach (var process in Windows.GroupBy(w => w.ProcessId))
            {
                var enabled = process.Where(w => w.Enabled).ToList();
                if (enabled.Count > 0 && process.Any(w => !w.Enabled && w.Owner == IntPtr.Zero))
                    return $"QuickBooks has a box open: {string.Join(", ", enabled.Select(w => $"\"{TitleOf(w)}\""))}";
            }

            if (Windows.Count == 0 && Processes.Any(p => p.SessionId is null || p.SessionId == OwnSessionId))
                return "QuickBooks is running but shows no window in this session";

            return "QuickBooks is running, no box open";
        }
    }

    /// <summary>Changes when the processes, their sessions or elevation, or the visible windows and their state change.</summary>
    public string Signature =>
        string.Join("|", Processes.OrderBy(p => p.Id).Select(p => $"{p.Name}:{p.Id}:{p.SessionId}:{p.Elevated}"))
        + "#" + string.Join("|", Helpers.OrderBy(h => h.Id).Select(h => $"{h.Name}:{h.Id}"))
        + "#" + string.Join("|", Windows.OrderBy(w => w.Handle).Select(w => $"{w.Handle}:{w.Title}:{w.Enabled}:{w.Hung}"));

    /// <summary>The full description: one process or window per line, ending with the conclusion.</summary>
    public IReadOnlyList<string> Describe()
    {
        var lines = new List<string>();
        if (Processes.Count == 0) lines.Add("no main QuickBooks program (QBW, QBW32 or QBW64) is running");
        foreach (var p in Processes)
        {
            var session = p.SessionId is not { } s ? "session unknown"
                : s == OwnSessionId ? $"session {s} (same as Portage)"
                : $"session {s} (Portage is in session {OwnSessionId?.ToString(CultureInfo.InvariantCulture) ?? "unknown"})";
            var elevated = p.Elevated is { } e ? YesNo(e) : $"unknown ({p.ElevationProblem ?? "not readable"})";
            var bits = p.Is32Bit is { } b ? (b ? "32-bit" : "64-bit") : "bitness unknown";
            var started = p.Started is { } t ? t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "unknown";
            lines.Add($"{p.Name} pid {p.Id}, {session}, elevated: {elevated}, {bits}, started {started}, " +
                      $"account {p.Account ?? "unknown"}, image {p.ImagePath ?? "unknown"}");
            foreach (var w in Windows.Where(w => w.ProcessId == p.Id))
            {
                var state = new List<string> { w.Enabled ? "enabled" : "DISABLED" };
                if (w.Owner != IntPtr.Zero) state.Add($"owned by 0x{w.Owner:X}");
                if (w.Minimised) state.Add("minimised");
                if (w.Hung) state.Add("NOT RESPONDING");
                if (w.Foreground) state.Add("foreground");
                lines.Add($"  window 0x{w.Handle:X} \"{TitleOf(w)}\" class {w.ClassName}, {string.Join(", ", state)}");
            }
            if (!Windows.Any(w => w.ProcessId == p.Id)) lines.Add("  no visible window");
            if (HiddenWindows.GetValueOrDefault(p.Id) is var hidden and > 0) lines.Add($"  {hidden} hidden window{(hidden == 1 ? "" : "s")} (not listed)");
        }
        lines.Add(Helpers.Count == 0
            ? "other QuickBooks/Intuit programs: none"
            : "other QuickBooks/Intuit programs: " + string.Join(", ", Helpers.Select(h => $"{h.Name} pid {h.Id} session {h.SessionId?.ToString(CultureInfo.InvariantCulture) ?? "?"}")));
        lines.Add($"Portage: session {OwnSessionId?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}, " +
                  $"elevated: {(OwnElevated is { } own ? YesNo(own) : "unknown")} (checked in {Took.TotalMilliseconds:0} ms)");
        foreach (var problem in Problems) lines.Add("could not look at everything: " + problem);
        lines.Add("=> " + Summary);
        return lines;
    }

    private static string TitleOf(QuickBooksWindow w) => w.Title.Length > 0 ? w.Title : $"(untitled {w.ClassName})";

    private static string YesNo(bool value) => value ? "yes" : "no";
}

/// <summary>
/// Looks at the QuickBooks processes and their windows through Win32 only: nothing here sends a message to QuickBooks,
/// so a hung QuickBooks cannot block it. Never throws.
/// </summary>
public static class QuickBooksProbe
{
    private static readonly HashSet<string> MainNames = new(["QBW", "QBW32", "QBW64"], StringComparer.OrdinalIgnoreCase);

    public static QuickBooksSnapshot Capture()
    {
        var timer = Stopwatch.StartNew();
        var taken = DateTimeOffset.Now;
        var processes = new List<QuickBooksProcess>();
        var helpers = new List<QuickBooksHelper>();
        var windows = new List<QuickBooksWindow>();
        var hidden = new Dictionary<int, int>();
        var problems = new List<string>();
        int? ownSession = null;
        bool? ownElevated = null;

        try
        {
            ownSession = Win32.SessionOf(Environment.ProcessId);
            ownElevated = Win32.Elevation(Win32.GetCurrentProcess(), out _, out _);
        }
        catch (Exception ex)
        {
            problems.Add("this program: " + RunDiagnostics.Describe(ex));
        }

        try
        {
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    string name;
                    try { name = process.ProcessName; }
                    catch (InvalidOperationException) { continue; }

                    if (MainNames.Contains(name)) processes.Add(Inspect(process, name));
                    else if (name.StartsWith("QB", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Intuit", StringComparison.OrdinalIgnoreCase))
                        helpers.Add(new QuickBooksHelper(name, process.Id, Win32.SessionOf(process.Id)));
                }
            }
        }
        catch (Exception ex)
        {
            problems.Add("processes: " + RunDiagnostics.Describe(ex));
        }

        if (processes.Count > 0)
        {
            try
            {
                var ids = processes.Select(p => p.Id).ToHashSet();
                var foreground = Win32.GetForegroundWindow();
                Win32.EnumWindows((window, _) =>
                {
                    Win32.GetWindowThreadProcessId(window, out var pid);
                    if (!ids.Contains(pid)) return true;
                    if (!Win32.IsWindowVisible(window))
                    {
                        hidden[pid] = hidden.GetValueOrDefault(pid) + 1;
                        return true;
                    }
                    windows.Add(new QuickBooksWindow(window, pid, Win32.WindowClass(window), Win32.WindowText(window),
                        Win32.IsWindowEnabled(window), Win32.OwnerOf(window), Win32.IsIconic(window), Win32.IsHungAppWindow(window),
                        window == foreground));
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                problems.Add("windows: " + RunDiagnostics.Describe(ex));
            }
        }

        return new QuickBooksSnapshot
        {
            Taken = taken,
            Processes = processes,
            Helpers = helpers,
            Windows = windows,
            HiddenWindows = hidden,
            OwnSessionId = ownSession,
            OwnElevated = ownElevated,
            Took = timer.Elapsed,
            Problems = problems,
        };
    }

    private static QuickBooksProcess Inspect(Process process, string name)
    {
        var id = process.Id;
        DateTime? started = null;
        try { started = process.StartTime; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { }

        string? path = null, account = null, problem;
        bool? is32Bit = null, elevated = null;
        var handle = Win32.OpenProcess(Win32.ProcessQueryLimitedInformation, false, id);
        if (handle == IntPtr.Zero)
        {
            var error = Marshal.GetLastPInvokeError();
            problem = error == 5 ? "access denied: usually elevated or another user's" : $"could not open the process (error {error})";
        }
        else
        {
            try
            {
                path = Win32.ImagePath(handle);
                is32Bit = Win32.Is32Bit(handle);
                elevated = Win32.Elevation(handle, out account, out problem);
            }
            finally
            {
                Win32.CloseHandle(handle);
            }
        }
        return new QuickBooksProcess(name, id, Win32.SessionOf(id), started, path, is32Bit, elevated, problem, account);
    }
}
