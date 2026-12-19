using System.Text;

namespace Portage.Core;

/// <summary>
/// Follows QuickBooks' own SDK log (<c>qbsdklog.txt</c>, configured by <c>qbsdk.ini</c> beside it), copying only the
/// lines written after Portage started. Only reads; never changes <c>qbsdk.ini</c>. Never throws.
/// </summary>
internal sealed class SdkLogTail
{
    private const string LogName = "qbsdklog.txt";
    private const string IniName = "qbsdk.ini";
    private const int MaxPumpBytes = 256 * 1024;

    private readonly object _gate = new();
    private readonly List<string> _searched = [];
    private string? _path;
    private long _offset;
    private string _partial = "";

    public string? Path { get { lock (_gate) return _path; } }

    /// <summary>True when <c>qbsdk.ini</c> asks QuickBooks to write whole requests and replies (company records) into its log.</summary>
    public bool MayContainRecords
    {
        get
        {
            var path = Path;
            return path is not null
                && ReadIni(System.IO.Path.GetDirectoryName(path)!).TryGetValue("Parser/DumpRequestData", out var dump)
                && dump.Trim().ToUpperInvariant() is "Y" or "YES" or "1" or "TRUE" or "ON";
        }
    }

    /// <summary>Looks for the log until it is found; from then on remembers where it was.</summary>
    /// <param name="programFolders">Folders of the running QuickBooks programs.</param>
    public void Resolve(IEnumerable<string> programFolders, ComRegistration? registration)
    {
        lock (_gate) ResolveLocked(programFolders, registration);
    }

    /// <summary>Sends every complete line added since the last pump to <paramref name="emit"/> (outside any lock).</summary>
    public void Pump(IEnumerable<string> programFolders, ComRegistration? registration, Action<string> emit)
    {
        var lines = new List<string>();
        try
        {
            lock (_gate)
            {
                ResolveLocked(programFolders, registration);
                if (_path is not null) ReadNew(lines);
            }
        }
        catch (Exception ex)
        {
            lines.Add($"(could not read {LogName}: {RunDiagnostics.Describe(ex)})");
        }
        foreach (var line in lines) emit(line);
    }

    /// <summary>Where the log is, how big, and the logging settings in <c>qbsdk.ini</c>.</summary>
    public IReadOnlyList<string> Describe()
    {
        try
        {
            lock (_gate)
            {
                if (_path is null)
                    return [$"QuickBooks SDK log not found; looked in: {(_searched.Count == 0 ? "(nowhere yet)" : string.Join("; ", _searched))}"];

                var size = new FileInfo(_path).Length;
                var lines = new List<string> { $"QuickBooks SDK log: {_path} ({size / 1024.0:N0} KB)" };
                var folder = System.IO.Path.GetDirectoryName(_path)!;
                if (!File.Exists(System.IO.Path.Combine(folder, IniName)))
                {
                    lines.Add($"QuickBooks SDK settings: {IniName} not found");
                    return lines;
                }
                var ini = ReadIni(folder);
                string Setting(string key) => ini.TryGetValue(key, out var value) ? value : "(not set)";
                lines.Add($"QuickBooks SDK settings ({System.IO.Path.Combine(folder, IniName)}): [Log] Level={Setting("Log/Level")}, " +
                          $"UnlimitedSize={Setting("Log/UnlimitedSize")}; [Parser] DumpRequestData={Setting("Parser/DumpRequestData")}");
                return lines;
            }
        }
        catch (Exception ex)
        {
            return [$"QuickBooks SDK log: could not be examined: {RunDiagnostics.Describe(ex)}"];
        }
    }

    private void ResolveLocked(IEnumerable<string> programFolders, ComRegistration? registration)
    {
        if (_path is not null) return;
        _searched.Clear();
        var candidates = new List<string>
        {
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Intuit", "QuickBooks"),
        };
        candidates.AddRange(programFolders);
        foreach (var server in new[] { registration?.Server64, registration?.Server32 })
            if (FolderOfServer(server) is { } folder) candidates.Add(folder);

        foreach (var folder in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            _searched.Add(folder);
            var path = System.IO.Path.Combine(folder, LogName);
            if (!File.Exists(path)) continue;
            _path = path;
            // Only what QuickBooks writes from now on is copied; what is already there belongs to earlier runs.
            _offset = new FileInfo(path).Length;
            _partial = "";
            return;
        }
    }

    private void ReadNew(List<string> lines)
    {
        using var stream = new FileStream(_path!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = stream.Length;
        if (length < _offset)
        {
            lines.Add($"({LogName} got shorter: QuickBooks started a new one; reading it from the start)");
            _offset = 0;
            _partial = "";
        }
        if (length == _offset) return;

        var dropFirstLine = false;
        if (length - _offset > MaxPumpBytes)
        {
            lines.Add($"(skipped {(length - _offset - MaxPumpBytes) / 1024.0:N0} KB of {LogName}: too much at once; only its last 256 KB follow)");
            _offset = length - MaxPumpBytes;
            _partial = "";
            dropFirstLine = true;
        }

        stream.Seek(_offset, SeekOrigin.Begin);
        var buffer = new byte[length - _offset];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = stream.Read(buffer, read, buffer.Length - read);
            if (n == 0) break;
            read += n;
        }
        _offset += read;

        // Latin-1 maps each byte to one character, so a chunk boundary can never split a character.
        var text = _partial + Encoding.Latin1.GetString(buffer, 0, read);
        var parts = text.Split('\n');
        _partial = parts[^1];
        foreach (var part in parts.Take(parts.Length - 1).Skip(dropFirstLine ? 1 : 0))
        {
            var line = part.TrimEnd('\r');
            if (line.Length > 0) lines.Add(line);
        }
    }

    /// <summary>The folder of a registered COM server, from text such as <c>in-process C:\...\QBXMLRP2.dll</c>.</summary>
    private static string? FolderOfServer(string? server)
    {
        if (server is null) return null;
        foreach (var prefix in new[] { "in-process ", "local server " })
            if (server.StartsWith(prefix, StringComparison.Ordinal)) server = server[prefix.Length..];
        server = Environment.ExpandEnvironmentVariables(server.Trim());
        string file;
        if (server.StartsWith('"'))
        {
            var end = server.IndexOf('"', 1);
            file = end > 0 ? server[1..end] : server.Trim('"');
        }
        else
        {
            var exe = server.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            var dll = server.IndexOf(".dll", StringComparison.OrdinalIgnoreCase);
            var end = new[] { exe, dll }.Where(i => i >= 0).DefaultIfEmpty(-1).Min();
            file = end >= 0 ? server[..(end + 4)] : server;
        }
        try
        {
            return System.IO.Path.IsPathRooted(file) ? System.IO.Path.GetDirectoryName(file) : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The settings of <c>qbsdk.ini</c> keyed <c>Section/Key</c>; empty when it can't be read.</summary>
    private static Dictionary<string, string> ReadIni(string folder)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var path = System.IO.Path.Combine(folder, IniName);
        try
        {
            if (!File.Exists(path)) return values;
            var section = "";
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.Latin1);
            while (reader.ReadLine() is { } raw)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] is ';' or '#') continue;
                if (line[0] == '[' && line.IndexOf(']') is var close and > 0) { section = line[1..close].Trim(); continue; }
                if (line.IndexOf('=') is var eq and > 0)
                    values[section + "/" + line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            values["(error)"] = ex.Message;
        }
        return values;
    }
}
