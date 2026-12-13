namespace Portage.Core;

/// <summary>The QuickBooks SDK connection component (QBXMLRP2) cannot be used from this program.</summary>
/// <param name="Only32Bit">It is registered, but only for 32-bit programs (this one is 64-bit).</param>
public sealed class ConnectorNotInstalledException(string message, bool only32Bit = false, Exception? inner = null)
    : Exception(message, inner)
{
    public bool Only32Bit { get; } = only32Bit;
}

/// <summary>A call into the QuickBooks SDK failed. <see cref="Exception.HResult"/> carries the COM error code.</summary>
public sealed class SessionCallException : Exception
{
    /// <summary>QuickBooks could not parse the request XML (its schema rejected the request).</summary>
    public const int XmlParseError = unchecked((int)0x80040400);

    // Codes meaning QuickBooks, or the link to it, is gone: every later request will fail the same way.
    private static readonly HashSet<int> LostCodes =
    [
        unchecked((int)0x800706BA), // RPC server unavailable (QuickBooks closed)
        unchecked((int)0x800706BE), // remote procedure call failed
        unchecked((int)0x80010108), // RPC_E_DISCONNECTED: the object invoked has disconnected
        unchecked((int)0x80010114), // RPC_E_INVALID_OBJECT
        unchecked((int)0x80040401), // could not access QuickBooks
        unchecked((int)0x80040408), // could not start QuickBooks
        unchecked((int)0x8004040D), // the ticket parameter is invalid (session ended)
    ];

    public SessionCallException(string message, int hresult, Exception? inner = null) : base(message, inner)
    {
        HResult = hresult;
    }

    public string HResultHex => $"0x{HResult:X8}";

    public bool IsXmlParseError =>
        HResult == XmlParseError || Message.Contains("parsing", StringComparison.OrdinalIgnoreCase);

    public bool IsSessionLost => LostCodes.Contains(HResult);

    /// <summary>QuickBooks has a modal window open and will not answer until it is closed.</summary>
    public bool IsBusy => HResult == unchecked((int)0x80040414)
        || Message.Contains("modal dialog", StringComparison.OrdinalIgnoreCase);
}

/// <summary>QuickBooks answered a request with an error status instead of data.</summary>
public sealed class RequestStatusException(string statusCode, string statusMessage)
    : Exception(statusMessage)
{
    public string StatusCode { get; } = statusCode;
    public string StatusMessage { get; } = statusMessage;
}

/// <summary>QuickBooks' reply could not be used: not XML, empty, too large, or missing its response element.</summary>
public sealed class BadResponseException(string message, int responseLength, Exception? inner = null)
    : Exception(message, inner)
{
    public int ResponseLength { get; } = responseLength;
}

/// <summary>QuickBooks stopped answering (closed, crashed or hung); nothing more can be read in this session.</summary>
public sealed class SessionLostException(string message, Exception? inner = null) : Exception(message, inner);

public enum OutputProblemKind { NotAllowed, DriveUnavailable, DiskFull, PathTooLong, FileLocked, Other }

/// <summary>The export folder, or a file in it, could not be created or written.</summary>
public sealed class OutputFolderException(OutputProblemKind kind, string path, Exception inner)
    : Exception($"{OutputProblems.Describe(kind)} ({path}): {inner.Message}", inner)
{
    public OutputProblemKind Kind { get; } = kind;
    public string Path { get; } = path;
}
