using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Portage.Core;

/// <summary>The Win32 calls the debug log uses to look at QuickBooks from the outside; none of them can block on a hung program.</summary>
internal static class Win32
{
    public const uint ProcessQueryLimitedInformation = 0x1000;
    public const uint TokenQuery = 0x0008;
    private const int TokenUser = 1;
    private const int TokenElevation = 20;
    private const int SmRemoteSession = 0x1000;
    private const uint GwOwner = 4;
    private const int GwlExStyle = -20;
    private const long WsExLayered = 0x80000;
    private const uint LwaAlpha = 2;
    private const int DwmwaCloaked = 14;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> AccountNames = new();

    public delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    /// <summary>The Windows session a process runs in, or null when Windows will not say.</summary>
    public static int? SessionOf(int processId) => ProcessIdToSessionId((uint)processId, out var session) ? (int)session : null;

    public static bool IsRemoteSession() => GetSystemMetrics(SmRemoteSession) != 0;

    /// <summary>Whether the process's token is elevated, and its account; null with <paramref name="problem"/> when the token can't be read.</summary>
    public static bool? Elevation(IntPtr process, out string? account, out string? problem)
    {
        account = null;
        problem = null;
        if (!OpenProcessToken(process, TokenQuery, out var token))
        {
            var error = Marshal.GetLastPInvokeError();
            problem = error == 5 ? "access denied: usually elevated or another user's" : $"token not readable (error {error})";
            return null;
        }
        try
        {
            account = AccountOf(token);
            var elevation = Marshal.AllocHGlobal(4);
            try
            {
                if (!GetTokenInformation(token, TokenElevation, elevation, 4, out _))
                {
                    problem = $"elevation not readable (error {Marshal.GetLastPInvokeError()})";
                    return null;
                }
                return Marshal.ReadInt32(elevation) != 0;
            }
            finally
            {
                Marshal.FreeHGlobal(elevation);
            }
        }
        finally
        {
            CloseHandle(token);
        }
    }

    public static string? ImagePath(IntPtr process)
    {
        var buffer = new StringBuilder(1024);
        var size = buffer.Capacity;
        return QueryFullProcessImageName(process, 0, buffer, ref size) ? buffer.ToString(0, size) : null;
    }

    /// <summary>True for a 32-bit process on 64-bit Windows; null when it can't be told.</summary>
    public static bool? Is32Bit(IntPtr process) =>
        !Environment.Is64BitOperatingSystem ? true : IsWow64Process(process, out var wow) ? wow : null;

    public static string WindowText(IntPtr window)
    {
        var buffer = new StringBuilder(512);
        var length = GetWindowText(window, buffer, buffer.Capacity);
        return buffer.ToString(0, Math.Max(0, length));
    }

    public static string WindowClass(IntPtr window)
    {
        var buffer = new StringBuilder(256);
        var length = GetClassName(window, buffer, buffer.Capacity);
        return buffer.ToString(0, Math.Max(0, length));
    }

    public static IntPtr OwnerOf(IntPtr window) => GetWindow(window, GwOwner);

    public static ScreenRect? BoundsOf(IntPtr window) =>
        GetWindowRect(window, out var r) ? new ScreenRect(r.Left, r.Top, r.Right, r.Bottom) : null;

    /// <summary>The monitors of this session, in the same coordinates as <see cref="BoundsOf"/>.</summary>
    public static List<ScreenRect> Screens()
    {
        var screens = new List<ScreenRect>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr _, IntPtr _, ref Rect r, IntPtr _) =>
        {
            screens.Add(new ScreenRect(r.Left, r.Top, r.Right, r.Bottom));
            return true;
        }, IntPtr.Zero);
        return screens;
    }

    /// <summary>True when Windows keeps a visible window off the screen, as it does for one on another virtual desktop.</summary>
    public static bool IsCloaked(IntPtr window) =>
        DwmGetWindowAttribute(window, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0;

    /// <summary>True when the window is drawn with no opacity at all.</summary>
    public static bool IsFullyTransparent(IntPtr window) =>
        (GetWindowLongPtr(window, GwlExStyle).ToInt64() & WsExLayered) != 0
        && GetLayeredWindowAttributes(window, out _, out var alpha, out var flags) && (flags & LwaAlpha) != 0 && alpha == 0;

    /// <summary>The visible controls inside a window, in the order Windows lists them.</summary>
    public static List<QuickBooksControl> ControlsOf(IntPtr window, int limit)
    {
        var controls = new List<QuickBooksControl>();
        EnumChildWindows(window, (child, _) =>
        {
            if (!IsWindowVisible(child)) return true;
            controls.Add(new QuickBooksControl(WindowClass(child), WindowText(child), IsWindowEnabled(child)));
            return controls.Count < limit;
        }, IntPtr.Zero);
        return controls;
    }

    private static string? AccountOf(IntPtr token)
    {
        GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out var needed);
        if (needed <= 0) return null;
        var buffer = Marshal.AllocHGlobal(needed);
        try
        {
            if (!GetTokenInformation(token, TokenUser, buffer, needed, out _)) return null;
            // TOKEN_USER starts with a SID_AND_ATTRIBUTES whose first field points at the SID.
            var sid = new SecurityIdentifier(Marshal.ReadIntPtr(buffer));
            // Looking a domain account up can go to a domain controller, so each one is only looked up once.
            return AccountNames.GetOrAdd(sid.Value, _ =>
            {
                try { return sid.Translate(typeof(NTAccount)).Value; }
                catch (SystemException) { return sid.Value; }
            });
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    public static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsWow64Process(IntPtr process, out bool wow64);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returnLength);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    public static extern bool IsWindowEnabled(IntPtr window);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    public static extern bool IsHungAppWindow(IntPtr window);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int maxCount);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr deviceContext, ref Rect bounds, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out Rect bounds);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr deviceContext, IntPtr clip, MonitorEnumProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr window, EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll")]
    private static extern bool GetLayeredWindowAttributes(IntPtr window, out uint colourKey, out byte alpha, out uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
}
