using System.Text;

namespace Portage.Core;

/// <summary>
/// The run log, one <c>HH:mm:ss  message</c> line per entry. Lines written before an export folder
/// exists (connecting, the two checks) are kept and written to <c>_log.txt</c> once the folder is known.
/// A log file that cannot be written never stops the export: lines stay in memory and the failure is kept.
/// </summary>
public sealed class ExportLog
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    private readonly object _gate = new();
    private readonly List<string> _lines = [];
    private string? _filePath;

    /// <summary>Raised on the writing thread for every formatted line.</summary>
    public event Action<string>? LineWritten;

    /// <summary>Why <c>_log.txt</c> stopped being written, if it did.</summary>
    public Exception? FileError { get; private set; }

    public void Write(string message)
    {
        var line = DateTime.Now.ToString("HH:mm:ss") + "  " + message;
        lock (_gate)
        {
            _lines.Add(line);
            if (_filePath is not null) Append(line + "\r\n");
        }
        LineWritten?.Invoke(line);
    }

    /// <summary>Starts writing to <paramref name="filePath"/>, beginning with every line logged so far.</summary>
    public void AttachFile(string filePath)
    {
        lock (_gate)
        {
            _filePath = filePath;
            FileError = null;
            Append(string.Concat(_lines.Select(l => l + "\r\n")));
        }
    }

    public IReadOnlyList<string> Snapshot() { lock (_gate) return _lines.ToList(); }

    /// <summary>
    /// Forgets every line and stops writing to the last export's <c>_log.txt</c>, so nothing about the next company is
    /// added to the previous company's files and nothing about the previous company goes into the next one's.
    /// </summary>
    public void StartOver()
    {
        lock (_gate)
        {
            _lines.Clear();
            _filePath = null;
            FileError = null;
        }
    }

    private void Append(string text)
    {
        try
        {
            OutputProblems.WriteWithRetry(_filePath!, () => File.AppendAllText(_filePath!, text, Utf8NoBom));
        }
        catch (OutputFolderException ex)
        {
            FileError = ex;
            _filePath = null;
        }
    }
}
