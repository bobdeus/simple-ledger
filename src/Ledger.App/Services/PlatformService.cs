using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Ledger.App.ViewModels;
using Microsoft.Win32;

namespace Ledger.App.Services;

public sealed class PlatformService : IPlatformService
{
    /// <summary>
    /// When set to a file path, shell launches are appended to that file instead of happening, and clipboard text goes to the
    /// same path with ".clipboard.txt" added, so an automated test touches neither Explorer, a mail program nor the user's clipboard.
    /// </summary>
    public const string ShellCaptureVariable = "SIMPLE_LEDGER_SHELL_CAPTURE";

    public string? PickFolder(string title, string? initialFolder)
    {
        var dialog = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrWhiteSpace(initialFolder) && Directory.Exists(initialFolder))
        {
            dialog.InitialDirectory = initialFolder;
        }
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public void OpenFile(string path)
    {
        if (!Captured("open-file", path))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
    }

    public void ShowInFolder(string path)
    {
        if (!Captured("show-in-folder", path))
        {
            Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
    }

    public void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        if (!Captured("open-folder", path))
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
    }

    public void OpenLink(string uri)
    {
        if (Captured("open-link", uri))
        {
            return;
        }
        // With no mail program, Windows would show its "How do you want to open this?" picker instead of failing.
        if (uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && !HasMailProgram())
        {
            throw new InvalidOperationException("No program is registered for mailto links on this computer.");
        }
        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
    }

    public bool TrySetClipboard(string text)
    {
        if (Environment.GetEnvironmentVariable(ShellCaptureVariable) is { Length: > 0 } capture)
        {
            File.WriteAllText(capture + ".clipboard.txt", text);
            return true;
        }
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            return dispatcher.Invoke(() => TrySetClipboard(text));
        }
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            var copied = false;
            var thread = new Thread(() => copied = TrySetClipboard(text));
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            return copied;
        }
        // Another program can hold the clipboard for a moment, so try a few times.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true);
                return true;
            }
            catch (ExternalException)
            {
                Thread.Sleep(100);
            }
        }
        return false;
    }

    public double? DisplayScale =>
        Application.Current?.Dispatcher is { } dispatcher && dispatcher.CheckAccess() && Application.Current.MainWindow is { } window
            ? VisualTreeHelper.GetDpi(window).DpiScaleX
            : null;

    private static bool Captured(string kind, string target)
    {
        var capture = Environment.GetEnvironmentVariable(ShellCaptureVariable);
        if (string.IsNullOrWhiteSpace(capture))
        {
            return false;
        }
        File.AppendAllText(capture, $"{kind}\t{target}{Environment.NewLine}");
        return true;
    }

    private static bool HasMailProgram()
    {
        using var choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\mailto\UserChoice");
        if (choice?.GetValue("ProgId") is string { Length: > 0 })
        {
            return true;
        }
        using var command = Registry.ClassesRoot.OpenSubKey(@"mailto\shell\open\command");
        return command?.GetValue(null) is string { Length: > 0 };
    }
}
