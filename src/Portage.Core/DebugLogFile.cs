using System.Text;

namespace Portage.Core;

/// <summary>
/// The debug log file: appended and flushed one line at a time, shared so it can be tailed, copied or deleted while
/// Portage runs. A write that fails closes the file; the caller keeps going in memory.
/// </summary>
internal sealed class DebugLogFile : IDisposable
{
    public const string Prefix = "portage-debug-";
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(14);

    private readonly StreamWriter _writer;
    private bool _closed;

    private DebugLogFile(StreamWriter writer) => _writer = writer;

    /// <summary>Why writing stopped, if it did.</summary>
    public string? Error { get; private set; }

    /// <summary>Creates the file, or returns null with the reason. Never throws.</summary>
    public static DebugLogFile? TryOpen(string path, out string? error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            return new DebugLogFile(new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" });
        }
        catch (Exception ex) when (OutputProblems.IsFileSystemFailure(ex) || ex is ArgumentException or NotSupportedException)
        {
            error = $"the debug log could not be created at {path}: {ex.Message}";
            return null;
        }
    }

    /// <summary>Removes debug logs, and their raw XML folders, older than two weeks. Best effort.</summary>
    public static void DeleteOld(string folder)
    {
        try
        {
            var cutoff = DateTime.Now - KeepFor;
            foreach (var file in Directory.EnumerateFiles(folder, Prefix + "*.log"))
                if (File.GetLastWriteTime(file) < cutoff)
                    try { File.Delete(file); } catch (Exception ex) when (OutputProblems.IsFileSystemFailure(ex)) { }
            foreach (var dir in Directory.EnumerateDirectories(folder, Prefix + "*-xml"))
                if (Directory.GetLastWriteTime(dir) < cutoff)
                    try { Directory.Delete(dir, true); } catch (Exception ex) when (OutputProblems.IsFileSystemFailure(ex)) { }
        }
        catch (Exception ex) when (OutputProblems.IsFileSystemFailure(ex))
        {
        }
    }

    /// <summary>Returns false (once) when the write failed; <see cref="Error"/> then says why.</summary>
    public bool TryWrite(string line)
    {
        if (_closed) return true;
        try
        {
            _writer.WriteLine(line);
            return true;
        }
        catch (Exception ex) when (OutputProblems.IsFileSystemFailure(ex) || ex is ObjectDisposedException)
        {
            Error = "writing the debug log stopped: " + ex.Message;
            Dispose();
            return false;
        }
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        try { _writer.Dispose(); }
        catch (Exception ex) when (OutputProblems.IsFileSystemFailure(ex)) { }
    }
}
