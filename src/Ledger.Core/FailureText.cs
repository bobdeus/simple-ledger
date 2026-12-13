using Microsoft.Data.Sqlite;

namespace Ledger.Core;

/// <summary>Plain-English sentences for the file and database failures a user can actually run into.</summary>
public static class FailureText
{
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;
    private const int ErrorHandleDiskFull = 39;
    private const int ErrorDiskFull = 112;

    /// <summary>True for failures of the disk, a file or the company database, as opposed to bugs.</summary>
    public static bool IsFileProblem(Exception ex) =>
        ex is SqliteException or IOException or UnauthorizedAccessException;

    /// <summary>
    /// What went wrong with the company file and what to do about it, or null when <paramref name="ex"/> is not a file or
    /// database failure.
    /// </summary>
    public static string? ForCompanyFile(Exception ex) => ex switch
    {
        SqliteException sqlite => (sqlite.SqliteErrorCode & 0xFF) switch
        {
            5 or 6 => "The company file is being used by another program, such as a backup or OneDrive. Please wait a minute and try again.",
            8 => "The company file is read-only, so changes can't be saved to it. Please ask the person who looks after this program to check the file.",
            11 or 26 => "The company file is damaged and can't be read. A backup copy is kept in the Backups folder, so the person who looks after this program can bring it back.",
            13 => "The computer's disk is full, so the change couldn't be saved. Please free up some space (for example by emptying the Recycle Bin), then try again.",
            14 => "The company file couldn't be opened. It may have been moved or deleted, or this Windows user may not be allowed to use it.",
            3 or 23 => "Windows didn't allow Simple Ledger to use the company file. Please ask the person who looks after this program to check its permissions.",
            _ => "The company file couldn't be read or written. If it is on a USB drive or a network folder, please check that it is connected, then try again.",
        },
        _ => ForFile(ex, "the company file"),
    };

    /// <summary>
    /// What went wrong with <paramref name="what"/> (for example "the PDF") and what to do about it, or null when
    /// <paramref name="ex"/> is not a file failure.
    /// </summary>
    public static string? ForFile(Exception ex, string what) => ex switch
    {
        DirectoryNotFoundException => $"The folder for {what} can't be found. If it is on a USB drive or a network folder, please check that it is connected.",
        FileNotFoundException => $"{Capitalize(what)} can't be found. It may have been moved or deleted.",
        PathTooLongException => $"The folder for {what} has too long a name for Windows. Please choose a folder with a shorter path.",
        UnauthorizedAccessException => $"Windows didn't allow Simple Ledger to write {what}. The file may be read-only, or the folder may not allow changes.",
        IOException io when IsDiskFull(io) => $"The disk is full, so {what} couldn't be saved. Please free up some space (for example by emptying the Recycle Bin), then try again.",
        IOException io when IsInUse(io) => $"{Capitalize(what)} is open in another program. Please close it there, then try again.",
        IOException => $"{Capitalize(what)} couldn't be read or written. If it is on a USB drive or a network folder, please check that it is connected, then try again.",
        _ => null,
    };

    public static bool IsDiskFull(IOException ex) => (ex.HResult & 0xFFFF) is ErrorDiskFull or ErrorHandleDiskFull;

    public static bool IsInUse(IOException ex) => (ex.HResult & 0xFFFF) is ErrorSharingViolation or ErrorLockViolation;

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
