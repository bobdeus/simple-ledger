using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace Portage.App.Reporting;

/// <summary>
/// Every shell launch (mail program, Explorer) and clipboard write goes through here. When the environment variable
/// <c>SIMPLE_LEDGER_SHELL_CAPTURE</c> names a file, nothing is launched or copied: the target is appended to that file
/// instead (and clipboard text written next to it), so automated tests never open windows or touch the clipboard.
/// </summary>
public static class ShellLauncher
{
    public const string CaptureVariable = "SIMPLE_LEDGER_SHELL_CAPTURE";

    private static string? CaptureFile => Environment.GetEnvironmentVariable(CaptureVariable) is { Length: > 0 } f ? f : null;

    /// <summary>Opens a URL or file with its registered program. Returns false, with the reason, when that failed.</summary>
    public static bool Open(string target, out Exception? error) => Launch(target, null, out error);

    /// <summary>Opens Explorer with <paramref name="file"/> selected.</summary>
    public static bool ShowInFolder(string file, out Exception? error) => Launch("explorer.exe", $"/select,\"{file}\"", out error);

    public static bool OpenFolder(string folder, out Exception? error) => Launch("explorer.exe", $"\"{folder}\"", out error);

    /// <summary>Copies text to the clipboard, retrying while another program holds it. Never throws.</summary>
    public static bool TryCopy(string text)
    {
        if (CaptureFile is { } capture)
        {
            return TryCapture(capture, $"CLIPBOARD {text.Length} characters")
                && TryWrite(() => File.WriteAllText(capture + ".clipboard.txt", text));
        }
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                Thread.Sleep(100 * (attempt + 1));
            }
        }
        return false;
    }

    private static bool Launch(string fileName, string? arguments, out Exception? error)
    {
        error = null;
        if (CaptureFile is { } capture)
            return TryCapture(capture, arguments is null ? fileName : $"{fileName} {arguments}");
        try
        {
            var psi = new ProcessStartInfo(fileName) { UseShellExecute = true };
            if (arguments is not null) psi.Arguments = arguments;
            Process.Start(psi)?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException or PlatformNotSupportedException)
        {
            error = ex;
            return false;
        }
    }

    private static bool TryCapture(string file, string line) => TryWrite(() => File.AppendAllText(file, line + Environment.NewLine));

    private static bool TryWrite(Action write)
    {
        try { write(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
