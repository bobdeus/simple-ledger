using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Amazon.Runtime;
using Ledger.App.ViewModels;
using Ledger.Core.Sync;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace Ledger.App.Diagnostics;

/// <summary>A report that has been written: its full text and where it was saved (null if it couldn't be saved).</summary>
public sealed record SavedReport(string Summary, string FullText, string? FilePath, string? MessageShown, Exception? Error, DateTimeOffset CreatedAt);

/// <summary>
/// Builds plain-text error reports that are enough to diagnose a problem without the computer at hand, saves each one under
/// Logs, and hands it to the user's email program as a mailto draft plus the clipboard.
/// </summary>
public sealed class ErrorReporter(AppServices services)
{
    /// <summary>Mail programs and Windows cut off longer links.</summary>
    public const int MaxMailtoLength = 1800;

    private const int LogLinesInReport = 50;

    /// <summary>
    /// Builds and saves a report. <paramref name="activity"/> is the trail at the moment of failure; by default it is taken now.
    /// Never throws: a part that can't be gathered says so in the report instead.
    /// </summary>
    public SavedReport Create(string summary, string? messageShown, Exception? error, ActivitySnapshot? activity = null)
    {
        var now = DateTimeOffset.Now;
        var text = Build(summary, messageShown, error, activity ?? services.Trail.Capture(), now);
        return new SavedReport(summary, text, Save(text, now), messageShown, error, now);
    }

    /// <summary>
    /// Copies the full report to the clipboard and opens a mail draft. Returns false when the email program couldn't be
    /// opened; the clipboard copy is attempted either way and its failure doesn't stop the draft.
    /// </summary>
    public bool Send(SavedReport report, out bool copied)
    {
        copied = services.Platform.TrySetClipboard(report.FullText);
        try
        {
            services.Platform.OpenLink(BuildMailto(report, services.SupportEmail));
            services.Trail.Action("Error report: email draft opened");
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException
                                       or PlatformNotSupportedException or ExternalException)
        {
            services.Log.Write("Opening the email program", ex);
            return false;
        }
    }

    public bool Copy(SavedReport report) => services.Platform.TrySetClipboard(report.FullText);

    /// <summary>A mailto link no longer than <see cref="MaxMailtoLength"/>: the essentials, trimmed until they fit.</summary>
    public static string BuildMailto(SavedReport report, string recipient)
    {
        foreach (var frames in new[] { 6, 4, 2, 0 })
        {
            foreach (var limit in new[] { 400, 200, 100 })
            {
                var link = Mailto(report, recipient, frames, limit);
                if (link.Length <= MaxMailtoLength)
                {
                    return link;
                }
            }
        }
        return Mailto(report, recipient, 0, 40);
    }

    public static string Subject(string summary) => $"{AppInfo.ProductName} problem: {Trim(OneLine(summary), 80)}";

    private static string Mailto(SavedReport report, string recipient, int frames, int limit)
    {
        var lines = new List<string>
        {
            "Please write here what you were doing when this happened:",
            "",
            "",
            "----",
            $"{AppInfo.ProductName} {AppInfo.Version}, {report.CreatedAt:yyyy-MM-dd HH:mm:ss zzz}",
        };
        if (report.MessageShown is { Length: > 0 } shown)
        {
            lines.Add("Message shown: " + Trim(OneLine(shown), limit));
        }
        if (report.Error is { } error)
        {
            lines.Add($"Error: {error.GetType().FullName}: {Trim(OneLine(error.Message), limit)}");
            var root = Innermost(error);
            if (root != error)
            {
                lines.Add($"Cause: {root.GetType().FullName}: {Trim(OneLine(root.Message), limit)}");
            }
            lines.AddRange(StackLines(root).Take(frames).Select(f => "  " + Trim(f, limit)));
        }
        lines.Add("");
        lines.Add("The full details are on the clipboard. Click on the empty line below and press Ctrl+V to paste them:");
        lines.Add("");

        var body = string.Join("%0D%0A", lines.Select(Uri.EscapeDataString));
        return $"mailto:{recipient}?subject={Uri.EscapeDataString(Subject(report.Summary))}&body={body}";
    }

    private string Build(string summary, string? messageShown, Exception? error, ActivitySnapshot activity, DateTimeOffset now)
    {
        var text = new StringBuilder();
        text.AppendLine($"{AppInfo.ProductName} error report");
        text.AppendLine(new string('=', 40));
        Field(text, "Summary", OneLine(summary));
        Field(text, "Program", $"{AppInfo.ProductName} {AppInfo.Version}");
        Field(text, "Time", now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        Field(text, "Windows", Gather(WindowsVersion));
        Field(text, ".NET", RuntimeInformation.FrameworkDescription);
        Field(text, "64-bit", $"program {YesNo(Environment.Is64BitProcess)}, Windows {YesNo(Environment.Is64BitOperatingSystem)}");
        Field(text, "Display scale", Gather(() => services.Platform.DisplayScale is { } scale ? $"{scale * 100:0}%" : "unknown"));
        Field(text, "Language", $"{CultureInfo.CurrentUICulture.Name} (formats {CultureInfo.CurrentCulture.Name})");
        Field(text, "Running from", Environment.ProcessPath ?? AppContext.BaseDirectory);
        Field(text, "Data folder", services.Paths.Root);

        Section(text, "What the user was doing");
        Field(text, "Screen", activity.Where);
        Field(text, "Last action", activity.LastAction ?? "(none)");
        text.AppendLine("Recent activity, oldest first:");
        foreach (var entry in activity.Entries)
        {
            text.AppendLine($"  {entry.When:HH:mm:ss}  {entry.What}");
        }

        Section(text, "Message shown");
        text.AppendLine(messageShown is { Length: > 0 } ? messageShown : "(none: reported from Settings)");

        Section(text, "Error");
        if (error is null)
        {
            text.AppendLine("(none: nothing failed; this report was asked for from Settings)");
        }
        else
        {
            AppendException(text, error, "");
        }

        Section(text, "Sync settings");
        text.Append(Gather(SyncSettingsText));

        Section(text, "Open company");
        text.Append(Gather(CompanyText));

        var log = Path.Combine(services.LogsFolder, $"error-{DateTime.Now:yyyy-MM-dd}.log");
        Section(text, $"Error log (last {LogLinesInReport} lines of {Path.GetFileName(log)})");
        text.Append(Gather(() =>
        {
            if (!File.Exists(log))
            {
                return "(no errors logged today)" + Environment.NewLine;
            }
            var lines = File.ReadAllLines(log);
            return string.Join(Environment.NewLine, lines.Skip(Math.Max(0, lines.Length - LogLinesInReport))) + Environment.NewLine;
        }));
        return text.ToString();
    }

    private string SyncSettingsText()
    {
        var sync = services.Settings.Load().Sync;
        var text = new StringBuilder();
        Field(text, "Bucket", Blank(sync.BucketName));
        Field(text, "Region", Blank(sync.Region));
        Field(text, "Folder in bucket", Blank(sync.KeyPrefix));
        Field(text, "Sign-in", sync.CredentialMode == Ledger.Core.Settings.CredentialMode.Profile
            ? "AWS profile"
            : $"access key ({(sync.HasKeys ? "saved" : "not saved")})");
        Field(text, "Profile name", Blank(sync.ProfileName));
        Field(text, "Automatic sync", sync.AutoSync ? "on" : "off");
        Field(text, "Set up", sync.MissingSettingMessage ?? "yes");
        return text.ToString();
    }

    private string CompanyText()
    {
        if (services.CurrentLedger is not { } ledger)
        {
            return "(no company open)" + Environment.NewLine;
        }
        var text = new StringBuilder();
        Field(text, "Company id", ledger.Id);
        var d = ledger.GetDiagnostics();
        Field(text, "Schema version", $"{d.SchemaVersion} (this program: {d.AppSchemaVersion})");
        Field(text, "File size", $"{d.FileBytes:N0} bytes");
        Field(text, "Accounts", d.Accounts.ToString("N0"));
        Field(text, "Names", d.Names.ToString("N0"));
        Field(text, "Classes", d.Classes.ToString("N0"));
        Field(text, "Transactions", $"{d.Transactions:N0} ({d.TransactionLines:N0} lines)");
        Field(text, "Revision", d.Revision.ToString("N0"));
        Field(text, "Not yet synced", YesNo(d.HasUnsyncedChanges));
        return text.ToString();
    }

    private static void AppendException(StringBuilder text, Exception ex, string indent)
    {
        text.AppendLine($"{indent}{ex.GetType().FullName}: {ex.Message}");
        var details = indent + "  ";
        text.AppendLine($"{details}HResult: 0x{ex.HResult:X8}");
        switch (ex)
        {
            case AmazonServiceException aws:
                text.AppendLine($"{details}AWS error code: {aws.ErrorCode ?? "(none)"}");
                text.AppendLine($"{details}HTTP status: {(int)aws.StatusCode} {aws.StatusCode}");
                text.AppendLine($"{details}Request id: {aws.RequestId ?? "(none)"}");
                text.AppendLine($"{details}Error type: {aws.ErrorType}");
                break;
            case SqliteException sqlite:
                text.AppendLine($"{details}SQLite error code: {sqlite.SqliteErrorCode} (extended {sqlite.SqliteExtendedErrorCode})");
                break;
            case FileNotFoundException { FileName: { } file }:
                text.AppendLine($"{details}File: {file}");
                break;
            case Win32Exception win32:
                text.AppendLine($"{details}Windows error: {win32.NativeErrorCode}");
                break;
            case SyncFailureException sync:
                text.AppendLine($"{details}Sync failure kind: {sync.Kind}");
                break;
        }
        foreach (System.Collections.DictionaryEntry entry in ex.Data)
        {
            text.AppendLine($"{details}Data {entry.Key}: {entry.Value}");
        }
        text.AppendLine($"{details}Stack:");
        var stack = StackLines(ex).ToList();
        if (stack.Count == 0)
        {
            text.AppendLine($"{details}  (no stack trace)");
        }
        foreach (var line in stack)
        {
            text.AppendLine($"{details}  {line}");
        }

        var inner = ex is AggregateException aggregate ? aggregate.InnerExceptions : ex.InnerException is { } one ? [one] : [];
        foreach (var child in inner)
        {
            text.AppendLine($"{details}Caused by:");
            AppendException(text, child, details + "  ");
        }
    }

    private string? Save(string text, DateTimeOffset now)
    {
        try
        {
            Directory.CreateDirectory(services.LogsFolder);
            var path = Path.Combine(services.LogsFolder, $"report-{now:yyyyMMdd-HHmmss}.txt");
            for (var n = 2; File.Exists(path); n++)
            {
                path = Path.Combine(services.LogsFolder, $"report-{now:yyyyMMdd-HHmmss}-{n}.txt");
            }
            File.WriteAllText(path, text);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            services.Log.Write("Saving an error report", ex);
            return null;
        }
    }

    private static string WindowsVersion()
    {
        var version = Environment.OSVersion.Version;
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var edition = key?.GetValue("ProductName") as string;
        var release = key?.GetValue("DisplayVersion") as string;
        var revision = key?.GetValue("UBR") is int ubr ? ubr : 0;
        var name = edition is { Length: > 0 } && version.Build >= 22000 ? edition.Replace("Windows 10", "Windows 11") : edition ?? "Windows";
        return $"{name} {release} (build {version.Build}.{revision}, {RuntimeInformation.OSDescription})".Replace("  ", " ");
    }

    /// <summary>Runs one part of the report; if it fails, the report says why instead of losing everything else.</summary>
    private static string Gather(Func<string> part)
    {
        try
        {
            return part();
        }
        catch (Exception ex)
        {
            return $"(couldn't be read: {ex.GetType().Name}: {ex.Message}){Environment.NewLine}";
        }
    }

    private static IEnumerable<string> StackLines(Exception ex) =>
        (ex.StackTrace ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static Exception Innermost(Exception ex)
    {
        while (ex.InnerException is { } inner)
        {
            ex = inner;
        }
        return ex;
    }

    private static void Section(StringBuilder text, string title)
    {
        text.AppendLine();
        text.AppendLine(title);
        text.AppendLine(new string('-', title.Length));
    }

    private static void Field(StringBuilder text, string name, string value) => text.AppendLine($"{name + ":",-18}{value}");

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static string Blank(string value) => string.IsNullOrWhiteSpace(value) ? "(blank)" : value;

    private static string OneLine(string text) => string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();

    private static string Trim(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
