using System.Globalization;
using Ledger.Core.Settings;

namespace Ledger.Core.Sync;

/// <summary>Describes the snapshot stored in the cloud. Written after the database, so it is the commit point.</summary>
public sealed record SyncManifest(
    string CompanyId,
    string CompanyName,
    string SnapshotId,
    string DbKey,
    long Revision,
    DateTime UploadedAtUtc,
    string MachineName,
    string AppVersion);

public enum ConflictChoice
{
    /// <summary>Upload this computer's copy, replacing the cloud copy.</summary>
    KeepThisComputer,

    /// <summary>Download the cloud copy, replacing this computer's copy (a backup is kept).</summary>
    KeepCloud,
}

public sealed record SyncConflict(string CloudMachineName, DateTime CloudUploadedAtUtc, DateTime? LocalLastChangedUtc)
{
    public string Message =>
        $"This computer and the cloud both have changes. The cloud copy was saved from {CloudMachineName} on {SyncText.When(CloudUploadedAtUtc)}"
        + (LocalLastChangedUtc is { } local ? $", and this computer's copy was last changed on {SyncText.When(local)}." : ".")
        + " Please choose which copy to keep.";
}

/// <summary>The outcome of a sync. Every case carries a plain-English <see cref="Message"/>.</summary>
public abstract record SyncResult
{
    public abstract string Message { get; }

    public sealed record Uploaded(SyncManifest Manifest) : SyncResult
    {
        public override string Message => "Your changes were saved to the cloud.";
    }

    public sealed record Downloaded(SyncManifest Manifest, string? BackupPath) : SyncResult
    {
        public override string Message =>
            $"The latest copy, saved from {Manifest.MachineName} on {SyncText.When(Manifest.UploadedAtUtc)}, was downloaded.";
    }

    public sealed record UpToDate : SyncResult
    {
        public override string Message => "Everything is already up to date.";
    }

    public sealed record Conflict(SyncConflict Details) : SyncResult
    {
        public override string Message => Details.Message;
    }

    /// <summary>The bucket, region or credentials are blank; <see cref="Reason"/> says which.</summary>
    public sealed record NotConfigured(string Reason = SyncSettingsText.NotSetUp) : SyncResult
    {
        public override string Message => Reason;
    }

    /// <summary>A sync that didn't happen. <see cref="Error"/> is kept for error reports; it is null for a failure the app detected itself.</summary>
    public sealed record Failed(string Reason, SyncFailureKind Kind = SyncFailureKind.Other, Exception? Error = null) : SyncResult
    {
        public override string Message => Reason;
    }
}

public enum SyncState
{
    NotConfigured,

    /// <summary>The company has never been uploaded; syncing will upload it.</summary>
    NotInCloud,

    UpToDate,

    /// <summary>This computer has changes; syncing will upload them.</summary>
    LocalChanges,

    /// <summary>The cloud has a newer copy; syncing will download it.</summary>
    CloudChanges,

    Conflict,
    Failed,
}

/// <summary>What kind of thing went wrong, so the app can word its one-line status.</summary>
public enum SyncFailureKind
{
    /// <summary>Something in sync settings is wrong: profile, keys, bucket, region, permissions.</summary>
    Settings,

    /// <summary>The cloud couldn't be reached: no internet, timeout, service unavailable.</summary>
    Connection,

    /// <summary>A file on this computer couldn't be read or written.</summary>
    LocalFile,

    /// <summary>The copy in the cloud is damaged or incomplete.</summary>
    CloudCopy,

    Other,
}

public sealed record SyncStatus(SyncState State, string Message, SyncManifest? Remote = null, SyncConflict? Conflict = null,
    SyncFailureKind? FailureKind = null, Exception? Error = null);

public sealed record RemoteCompany(SyncManifest Manifest, bool IsOnThisComputer);

public sealed record RemoteCompaniesResult(IReadOnlyList<RemoteCompany> Companies, string? Error, Exception? Exception = null)
{
    public bool Succeeded => Error is null;
}

public sealed record ConnectionTestResult(bool Succeeded, string Message, Exception? Error = null);

/// <summary>A sync problem whose message is already fit to show the user.</summary>
public sealed class SyncFailureException(string message, SyncFailureKind kind = SyncFailureKind.Other, Exception? innerException = null)
    : Exception(message, innerException)
{
    public SyncFailureKind Kind { get; } = kind;
}

internal static class SyncText
{
    public static string When(DateTime utc) =>
        utc.ToLocalTime().ToString("MMMM d, yyyy 'at' h:mm tt", CultureInfo.GetCultureInfo("en-US"));
}
