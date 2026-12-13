using System.Runtime.InteropServices;

namespace Portage.App.Reporting;

/// <summary>The Win32 message box, for failures where WPF itself may not be usable.</summary>
internal static class NativeMessageBox
{
    private const uint YesNo = 0x4, IconError = 0x10, Yes = 6;

    /// <summary>Shows an error with Yes/No buttons; returns true for Yes. Returns false if it could not be shown.</summary>
    public static bool AskYesNo(string text, string caption)
    {
        try { return MessageBoxW(IntPtr.Zero, text, caption, YesNo | IconError) == Yes; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}
