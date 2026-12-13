namespace Portage.Core;

/// <summary>Classifies file-system failures into the handful of situations a user can do something about.</summary>
public static class OutputProblems
{
    private const int ErrorPathNotFound = unchecked((int)0x80070003);
    private const int ErrorSharingViolation = unchecked((int)0x80070020);
    private const int ErrorLockViolation = unchecked((int)0x80070021);
    private const int ErrorNotReady = unchecked((int)0x80070015);
    private const int ErrorHandleDiskFull = unchecked((int)0x80070027);
    private const int ErrorBadNetPath = unchecked((int)0x80070035);
    private const int ErrorNetNameDeleted = unchecked((int)0x80070040);
    private const int ErrorDiskFull = unchecked((int)0x80070070);
    private const int ErrorCloudFileUnavailable = unchecked((int)0x80070185); // cloud provider not running / file offline

    public static OutputProblemKind Classify(Exception ex) => ex switch
    {
        UnauthorizedAccessException or System.Security.SecurityException => OutputProblemKind.NotAllowed,
        PathTooLongException => OutputProblemKind.PathTooLong,
        DirectoryNotFoundException or DriveNotFoundException => OutputProblemKind.DriveUnavailable,
        IOException { HResult: ErrorSharingViolation or ErrorLockViolation } => OutputProblemKind.FileLocked,
        IOException { HResult: ErrorDiskFull or ErrorHandleDiskFull } => OutputProblemKind.DiskFull,
        IOException { HResult: ErrorNotReady or ErrorPathNotFound or ErrorBadNetPath or ErrorNetNameDeleted or ErrorCloudFileUnavailable }
            => OutputProblemKind.DriveUnavailable,
        _ => OutputProblemKind.Other,
    };

    /// <summary>True for failures that are worth retrying for a moment (Excel saving, cloud sync holding a file).</summary>
    public static bool IsTransient(Exception ex) => Classify(ex) == OutputProblemKind.FileLocked;

    public static bool IsFileSystemFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    /// <summary>A short technical description, used in logs and reports.</summary>
    public static string Describe(OutputProblemKind kind) => kind switch
    {
        OutputProblemKind.NotAllowed => "Not allowed to write here",
        OutputProblemKind.DriveUnavailable => "The drive or folder is not available",
        OutputProblemKind.DiskFull => "The disk is full",
        OutputProblemKind.PathTooLong => "The path is too long",
        OutputProblemKind.FileLocked => "A file is open in another program",
        _ => "The file could not be written",
    };

    /// <summary>What the user is told: what happened and what to do next.</summary>
    public static string Advice(OutputProblemKind kind) => kind switch
    {
        OutputProblemKind.NotAllowed =>
            "This program isn't allowed to save files in that folder. Click \"Change…\" and choose another folder, such as Documents.",
        OutputProblemKind.DriveUnavailable =>
            "That folder can't be reached right now. It may be on a USB stick or network drive that isn't connected. "
            + "Click \"Change…\" and choose a folder on this computer.",
        OutputProblemKind.DiskFull =>
            "The disk is full. Delete some files you don't need, or click \"Change…\" and choose another drive, then export again.",
        OutputProblemKind.PathTooLong =>
            "The folder's name is too long for Windows. Click \"Change…\" and choose a folder closer to the top, such as Documents.",
        OutputProblemKind.FileLocked =>
            "A file in that folder is open in another program, probably Excel. Close it, then export again.",
        _ => "The files couldn't be saved in that folder. Click \"Change…\" and choose another folder, then export again.",
    };

    /// <summary>Runs <paramref name="write"/>, retrying briefly while another program holds the file.</summary>
    public static void WriteWithRetry(string path, Action write)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                write();
                return;
            }
            catch (Exception ex) when (IsTransient(ex) && attempt < 5)
            {
                Thread.Sleep(400 * attempt);
            }
            catch (Exception ex) when (IsFileSystemFailure(ex))
            {
                throw new OutputFolderException(Classify(ex), path, ex);
            }
        }
    }
}

/// <summary>Makes sure the export folder exists, is writable, and does not already hold an earlier export.</summary>
public static class OutputFolder
{
    private static readonly string[] EarlierExportMarkers = ["_summary.csv", "_log.txt"];

    /// <summary>
    /// Returns the folder to export into: <paramref name="requested"/>, or "<paramref name="requested"/> (2)" and so on when
    /// it already holds an earlier export (mixing two exports' files would be misleading). Throws
    /// <see cref="OutputFolderException"/> when no file can be written there.
    /// </summary>
    public static string Prepare(string requested)
    {
        var folder = requested;
        try
        {
            for (var n = 2; HoldsEarlierExport(folder); n++)
                folder = $"{requested} ({n})";
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".write-test-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return folder;
        }
        catch (Exception ex) when (OutputProblems.IsFileSystemFailure(ex) || ex is ArgumentException or NotSupportedException)
        {
            var kind = ex is ArgumentException or NotSupportedException ? OutputProblemKind.Other : OutputProblems.Classify(ex);
            throw new OutputFolderException(kind, folder, ex);
        }
    }

    private static bool HoldsEarlierExport(string folder) =>
        Directory.Exists(folder) && EarlierExportMarkers.Any(m => File.Exists(Path.Combine(folder, m)));
}
