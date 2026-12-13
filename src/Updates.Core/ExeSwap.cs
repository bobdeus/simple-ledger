using System.ComponentModel;
using System.Diagnostics;

namespace Updates.Core;

/// <summary>
/// Puts a downloaded version in place of the running program and starts it. Windows lets a running program's file be
/// renamed, so the old one steps aside as "&lt;name&gt;.old" and is deleted by the next start.
/// </summary>
public static class ExeSwap
{
    /// <summary>Added to the new process's arguments, followed by the version it was updated from.</summary>
    public const string UpdatedFromArgument = "--updated-from";

    public static string OldPath(string exePath) => exePath + ".old";

    public static string DownloadPath(string exePath) => exePath + ".download";

    /// <summary>The version this process was updated from (the value after "--updated-from"), or null.</summary>
    public static string? UpdatedFrom(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (string.Equals(args[i], UpdatedFromArgument, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    /// <summary>
    /// Proves a file can be created and deleted in the program's folder, which replacing the program needs. Returns the failure,
    /// or null when the folder is usable.
    /// </summary>
    public static Exception? FolderProblem(string exePath)
    {
        try
        {
            var probe = Path.Combine(Path.GetDirectoryName(exePath)!, $"{Path.GetFileName(exePath)}.{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return ex;
        }
    }

    /// <summary>
    /// Moves the running program aside and the download into its place. If the second move fails the first is undone, so
    /// the program is never left without its file.
    /// </summary>
    public static InstalledUpdate Install(string exePath, string downloadPath)
    {
        var old = OldPath(exePath);
        try
        {
            if (File.Exists(old))
            {
                File.Delete(old);
            }
            File.Move(exePath, old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateStep.Replacing, $"The program's file couldn't be moved aside: {ex.Message}", ex,
                cannotReplace: ex is UnauthorizedAccessException);
        }
        try
        {
            File.Move(downloadPath, exePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Move(old, exePath);
            }
            catch (Exception undo) when (undo is IOException or UnauthorizedAccessException)
            {
                throw new UpdateException(UpdateStep.Replacing,
                    $"The new version couldn't be put in place ({ex.Message}), and the old one couldn't be moved back ({undo.Message}). It is saved as {old}.",
                    new AggregateException(ex, undo));
            }
            throw new UpdateException(UpdateStep.Replacing, $"The new version couldn't be put in place: {ex.Message}", ex,
                cannotReplace: ex is UnauthorizedAccessException);
        }
        return new InstalledUpdate(exePath, old);
    }

    /// <summary>
    /// Starts the program file at <paramref name="exePath"/> with this process's arguments (and environment), plus
    /// "--updated-from &lt;version&gt;". The caller exits straight after.
    /// </summary>
    public static void Restart(string exePath, IReadOnlyList<string> args, string oldVersion)
    {
        var start = new ProcessStartInfo(exePath) { UseShellExecute = false };
        for (var i = 0; i < args.Count; i++)
        {
            if (string.Equals(args[i], UpdatedFromArgument, StringComparison.OrdinalIgnoreCase))
            {
                i++;
                continue;
            }
            start.ArgumentList.Add(args[i]);
        }
        start.ArgumentList.Add(UpdatedFromArgument);
        start.ArgumentList.Add(oldVersion);
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows didn't start the new version.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            throw new UpdateException(UpdateStep.Restarting, $"The new version couldn't be started: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Deletes the ".old" and ".download" files an earlier update left next to the program. The previous process may still be
    /// exiting, so it keeps trying for a few seconds in the background. Never throws.
    /// </summary>
    public static Task CleanUpLeftoversAsync(string? exePath)
    {
        if (string.IsNullOrEmpty(exePath))
        {
            return Task.CompletedTask;
        }
        return Task.Run(async () =>
        {
            var left = new List<string> { OldPath(exePath), DownloadPath(exePath) };
            for (var attempt = 0; attempt < 20 && left.Count > 0; attempt++)
            {
                if (attempt > 0)
                {
                    await Task.Delay(500);
                }
                left.RemoveAll(path =>
                {
                    try
                    {
                        File.Delete(path);
                        return true;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return false;
                    }
                });
            }
        });
    }
}

/// <summary>A new version that has been put in place but not started yet.</summary>
public sealed class InstalledUpdate(string exePath, string oldPath)
{
    /// <summary>Puts the old version back. Throws <see cref="UpdateException"/> if even that fails.</summary>
    public void Rollback()
    {
        try
        {
            File.Move(oldPath, exePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException(UpdateStep.Restarting, $"The old version couldn't be put back; it is saved as {oldPath}.", ex);
        }
    }
}
