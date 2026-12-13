using System.Globalization;
using Ledger.Core.Data;
using Ledger.Core.Lists;
using Ledger.Core.Settings;
using Microsoft.Data.Sqlite;

namespace Ledger.Core;

public sealed record CompanyInfo(string Id, string Name, string FilePath, DateTime LastModified, bool IsDirty);

/// <summary>A file in the Companies folder that couldn't be read as a company, and why.</summary>
public sealed record SkippedCompanyFile(string FileName, Exception Error);

/// <summary>Something the user should know about a company that did open: <see cref="Message"/> is fit to show.</summary>
public sealed record OpenWarning(string Message, Exception? Error);

/// <summary>The company files on this computer: one SQLite file per company under Companies\.</summary>
public sealed class CompanyStore
{
    private const int BackupsToKeep = 20;

    private readonly AppPaths _paths;
    private readonly SettingsStore _settings;

    public CompanyStore(AppPaths paths)
    {
        _paths = paths;
        _settings = new SettingsStore(paths);
        paths.EnsureFolders();
    }

    public AppPaths Paths => _paths;

    /// <summary>Files left out of the last <see cref="List"/> because they couldn't be read as companies.</summary>
    public IReadOnlyList<SkippedCompanyFile> SkippedFiles { get; private set; } = [];

    /// <summary>Set by <see cref="Open"/> when the company opened but the user should be told something (no backup today, read-only file).</summary>
    public OpenWarning? LastOpenWarning { get; private set; }

    public IReadOnlyList<CompanyInfo> List()
    {
        var result = new List<CompanyInfo>();
        var skipped = new List<SkippedCompanyFile>();
        Directory.CreateDirectory(_paths.CompaniesFolder);
        foreach (var file in Directory.EnumerateFiles(_paths.CompaniesFolder, "*.db"))
        {
            try
            {
                using var connection = CompanyDatabase.OpenFile(file, readOnly: true);
                var meta = CompanyDatabase.ReadAllMeta(connection);
                if (meta.TryGetValue(MetaKeys.CompanyId, out var id) && id.Length > 0)
                {
                    result.Add(new CompanyInfo(id, meta.GetValueOrDefault(MetaKeys.CompanyName, ""), file,
                        File.GetLastWriteTime(file), meta.GetValueOrDefault(MetaKeys.Dirty) == "1"));
                }
                else
                {
                    skipped.Add(new SkippedCompanyFile(Path.GetFileName(file), new InvalidDataException("The file has no company id.")));
                }
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
            {
                // Not a company file, damaged, or locked: left out of the list, and reported through SkippedFiles.
                skipped.Add(new SkippedCompanyFile(Path.GetFileName(file), ex));
            }
        }
        SkippedFiles = skipped;
        return result.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public bool Exists(string companyId) => File.Exists(_paths.CompanyFile(companyId));

    /// <summary>Throws <see cref="ValidationException"/> when <paramref name="name"/> can't be used for a new company.</summary>
    public void CheckNewName(string name) => RequireUniqueName(ListRules.RequireName(name, "company"), exceptId: null);

    public CompanyLedger Create(string name)
    {
        var trimmed = ListRules.RequireName(name, "company");
        RequireUniqueName(trimmed, exceptId: null);
        var id = Guid.NewGuid().ToString();
        var path = _paths.CompanyFile(id);
        try
        {
            CompanyDatabase.Create(path, id, trimmed);
        }
        catch
        {
            File.Delete(path);
            throw;
        }
        return new CompanyLedger(path, id);
    }

    /// <summary>
    /// Opens a company. Throws <see cref="ValidationException"/> when it is missing, not a company, damaged, or from a newer
    /// version of the app; other database and file failures (locked, disk full) are left for the caller to describe with
    /// <see cref="FailureText"/>.
    /// </summary>
    public CompanyLedger Open(string companyId)
    {
        LastOpenWarning = null;
        var path = _paths.CompanyFile(companyId);
        if (!File.Exists(path))
        {
            throw new ValidationException("That company could not be found on this computer. It may have been deleted.");
        }
        string name;
        try
        {
            using var connection = CompanyDatabase.OpenFile(path);
            if (CompanyDatabase.GetMeta(connection, MetaKeys.CompanyId) != companyId)
            {
                throw new ValidationException("That file is not a Simple Ledger company, so it can't be opened.");
            }
            Schema.Migrate(connection);
            name = CompanyDatabase.GetMeta(connection, MetaKeys.CompanyName) ?? "Company";
        }
        catch (SqliteException ex) when ((ex.SqliteErrorCode & 0xFF) is 1 or 11 or 26)
        {
            throw new ValidationException(
                "That company file is damaged or is not a Simple Ledger company, so it can't be opened. A backup copy is kept in the Backups folder, so the person who looks after this program can bring it back.",
                ex);
        }

        if (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
        {
            LastOpenWarning = new OpenWarning(
                "This company file is marked read-only, so you can look at it but changes can't be saved. Please ask the person who looks after this program to check the file.",
                null);
        }
        try
        {
            BackUpOncePerDay(companyId, name, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LastOpenWarning ??= new OpenWarning(
                $"Today's backup copy couldn't be made. {FailureText.ForFile(ex, "the backup copy")} You can keep working; Simple Ledger will try again the next time you open this company.",
                ex);
        }
        return new CompanyLedger(path, companyId);
    }

    public void Rename(string companyId, string newName)
    {
        var trimmed = ListRules.RequireName(newName, "company");
        RequireUniqueName(trimmed, companyId);
        Open(companyId).Rename(trimmed);
    }

    /// <summary>Moves the company file into Backups. Nothing is ever truly deleted.</summary>
    public string Delete(string companyId)
    {
        var path = _paths.CompanyFile(companyId);
        if (!File.Exists(path))
        {
            throw new ValidationException("That company could not be found on this computer. It may already have been deleted.");
        }
        var name = List().FirstOrDefault(c => c.Id == companyId)?.Name ?? "Company";
        var backup = NewBackupPath(_paths, companyId, name + " (deleted)");
        File.Move(path, backup);
        if (LastOpenedCompanyId == companyId)
        {
            LastOpenedCompanyId = null;
        }
        return backup;
    }

    public string? LastOpenedCompanyId
    {
        get => _settings.Load().LastCompanyId;
        set => _settings.Update(s => s.LastCompanyId = value);
    }

    /// <summary>Cheap insurance for a user who can't recover from mistakes alone: the first open each day keeps a copy.</summary>
    private void BackUpOncePerDay(string companyId, string companyName, string path)
    {
        Directory.CreateDirectory(_paths.BackupsFolder);
        var today = DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        if (Directory.EnumerateFiles(_paths.BackupsFolder, $"* [{companyId}] {today}-*.db").Any())
        {
            return;
        }
        var backup = NewBackupPath(_paths, companyId, companyName);
        File.Copy(path, backup);
        // A copy of a read-only file is read-only too, and could then never be pruned.
        File.SetAttributes(backup, FileAttributes.Normal);
        PruneBackups(_paths, companyId);
    }

    private void RequireUniqueName(string name, string? exceptId)
    {
        if (List().Any(c => c.Id != exceptId && string.Equals(c.Name, name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new ValidationException($"You already have a company called “{name}”. Please choose a different name.");
        }
    }

    /// <summary>Backups\&lt;name&gt; [&lt;id&gt;] &lt;yyyyMMdd-HHmmss&gt;.db; the id in the name lets old backups be pruned per company.</summary>
    internal static string NewBackupPath(AppPaths paths, string companyId, string companyName)
    {
        Directory.CreateDirectory(paths.BackupsFolder);
        var safeName = string.Concat(companyName.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(paths.BackupsFolder, $"{safeName} [{companyId}] {stamp}.db");
        for (var n = 2; File.Exists(path); n++)
        {
            path = Path.Combine(paths.BackupsFolder, $"{safeName} [{companyId}] {stamp}-{n}.db");
        }
        return path;
    }

    /// <summary>Keeps only the most recent backups for a company.</summary>
    internal static void PruneBackups(AppPaths paths, string companyId)
    {
        var marker = $"[{companyId}] ";
        var old = new DirectoryInfo(paths.BackupsFolder)
            .EnumerateFiles($"* {marker}*.db")
            .Select(f => (File: f, Stamp: Path.GetFileNameWithoutExtension(f.Name)))
            .OrderByDescending(f => f.Stamp[(f.Stamp.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..], StringComparer.Ordinal)
            .Select(f => f.File)
            .Skip(BackupsToKeep);
        foreach (var file in old)
        {
            file.Delete();
        }
    }
}
