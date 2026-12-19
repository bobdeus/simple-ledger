using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Portage.Core;

/// <summary>A main QuickBooks program (QBW) as seen from outside; null means "Windows would not say".</summary>
public sealed record QuickBooksProcess(
    string Name, int Id, int? SessionId, DateTime? Started, string? ImagePath, bool? Is32Bit, bool? Elevated, string? ElevationProblem, string? Account);

/// <summary>A rectangle in screen coordinates.</summary>
public readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>A visible control (button, label, text box) inside a QuickBooks box.</summary>
public sealed record QuickBooksControl(string ClassName, string Text, bool Enabled);

/// <summary>A visible top-level window of a main QuickBooks program.</summary>
public sealed record QuickBooksWindow(
    IntPtr Handle, int ProcessId, string ClassName, string Title, bool Enabled, IntPtr Owner, bool Minimised, bool Hung, bool Foreground)
{
    /// <summary>Where the window is; null when Windows would not say.</summary>
    public ScreenRect? Bounds { get; init; }

    /// <summary>How much of the window lies on a monitor, 0 to 100; null when that is unknown or the window is minimised.</summary>
    public int? OnScreenPercent { get; init; }

    public bool Cloaked { get; init; }
    public bool Transparent { get; init; }

    /// <summary>The controls inside it; only read for boxes, which are the windows that have an owner.</summary>
    public IReadOnlyList<QuickBooksControl> Controls { get; init; } = [];

    /// <summary>Why nobody can see this window although Windows calls it visible, or null when it can be seen.</summary>
    public string? Unseen =>
        OnScreenPercent == 0 ? "OFF-SCREEN: no part of it is on any monitor"
        : Cloaked ? "NOT SHOWN: Windows is keeping it off the screen, as it does for a window on another virtual desktop"
        : Transparent ? "INVISIBLE: it is fully transparent"
        : Bounds is { } b && (b.Width <= 0 || b.Height <= 0) ? "INVISIBLE: it has no size"
        : OnScreenPercent < 50 ? $"only {OnScreenPercent}% of it is on a monitor"
        : null;
}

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

    /// <summary>The monitors, in the coordinates the window positions use.</summary>
    public IReadOnlyList<ScreenRect> Screens { get; init; } = [];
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
                    return "QuickBooks has a box open: " + string.Join(", ", enabled.Select(w =>
                        $"\"{TitleOf(w)}\"" + (w.Unseen is { } unseen ? $" ({unseen}, at {Place(w)})" : "")));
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
        + "#" + string.Join("|", Windows.OrderBy(w => w.Handle).Select(w => $"{w.Handle}:{w.Title}:{w.Enabled}:{w.Hung}:{w.Unseen}"));

    /// <summary>The full description: one process or window per line, ending with the conclusion.</summary>
    public IReadOnlyList<string> Describe()
    {
        var lines = new List<string>();
        if (Screens.Count > 0)
            lines.Add("monitors: " + string.Join("; ", Screens.Select(s =>
                $"{s.Width}x{s.Height} at {s.Left},{s.Top}{(s is { Left: 0, Top: 0 } ? " (main)" : "")}")));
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
                if (!w.Minimised) state.Add(Place(w));
                if (w.Unseen is { } unseen) state.Add(unseen);
                lines.Add($"  window 0x{w.Handle:X} \"{TitleOf(w)}\" class {w.ClassName}, {string.Join(", ", state)}");
                foreach (var c in w.Controls)
                    lines.Add($"    control {c.ClassName} \"{c.Text}\"{(c.Enabled ? "" : ", DISABLED")}");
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

    private static string Place(QuickBooksWindow w) =>
        w.Bounds is { } b ? $"{b.Left},{b.Top} size {b.Width}x{b.Height}" : "position unknown";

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
        var screens = new List<ScreenRect>();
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
                screens = Win32.Screens();
                Win32.EnumWindows((window, _) =>
                {
                    Win32.GetWindowThreadProcessId(window, out var pid);
                    if (!ids.Contains(pid)) return true;
                    if (!Win32.IsWindowVisible(window))
                    {
                        hidden[pid] = hidden.GetValueOrDefault(pid) + 1;
                        return true;
                    }
                    var owner = Win32.OwnerOf(window);
                    var minimised = Win32.IsIconic(window);
                    var bounds = Win32.BoundsOf(window);
                    windows.Add(new QuickBooksWindow(window, pid, Win32.WindowClass(window), Win32.WindowText(window),
                        Win32.IsWindowEnabled(window), owner, minimised, Win32.IsHungAppWindow(window), window == foreground)
                    {
                        Bounds = bounds,
                        OnScreenPercent = minimised || bounds is null || screens.Count == 0 ? null : OnScreen(bounds.Value, screens),
                        Cloaked = Win32.IsCloaked(window),
                        Transparent = Win32.IsFullyTransparent(window),
                        Controls = owner == IntPtr.Zero ? [] : Win32.ControlsOf(window, 40),
                    });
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
            Screens = screens,
            OwnSessionId = ownSession,
            OwnElevated = ownElevated,
            Took = timer.Elapsed,
            Problems = problems,
        };
    }

    /// <summary>The share of a window that lies on some monitor; monitors never overlap, so the parts add up.</summary>
    private static int OnScreen(ScreenRect window, IReadOnlyList<ScreenRect> screens)
    {
        long area = (long)window.Width * window.Height;
        if (area <= 0) return 0;
        long shown = 0;
        foreach (var s in screens)
        {
            long width = Math.Min(window.Right, s.Right) - Math.Max(window.Left, s.Left);
            long height = Math.Min(window.Bottom, s.Bottom) - Math.Max(window.Top, s.Top);
            if (width > 0 && height > 0) shown += width * height;
        }
        return (int)(shown * 100 / area);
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
