using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using Dapper;
using Ledger.Core.Data;
using Ledger.Core.Settings;
using Microsoft.Data.Sqlite;

namespace Ledger.Core.Sync;

/// <summary>
/// Whole-file snapshot sync of a company. Remote layout: &lt;prefix&gt;companies/&lt;companyId&gt;/ledger-&lt;snapshotId&gt;.db
/// and manifest.json. The manifest names the snapshot (dbKey) and is written last, so it is the commit point: an upload that
/// fails before the manifest is written never disturbs the committed snapshot.
/// </summary>
public sealed class SyncService
{
    private static readonly JsonSerializerOptions ManifestJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly AppPaths _paths;
    private readonly Func<IBlobStore>? _storeFactory;
    private readonly string _prefix;
    private readonly string? _bucketName;
    private readonly string _notConfigured = SyncSettingsText.NotSetUp;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IBlobStore? _store;

    /// <summary>Syncs through S3 using the given settings. If they are incomplete, every call returns NotConfigured.</summary>
    public SyncService(AppPaths paths, SyncSettings settings)
    {
        _paths = paths;
        _prefix = settings.NormalizedKeyPrefix;
        _bucketName = settings.BucketName.Trim();
        _notConfigured = settings.MissingSettingMessage ?? SyncSettingsText.NotSetUp;
        if (settings.IsConfigured)
        {
            var snapshot = settings.Clone();
            _storeFactory = () => new S3BlobStore(snapshot);
        }
    }

    /// <summary>Syncs through any blob store (for example a <see cref="FolderBlobStore"/>).</summary>
    public SyncService(AppPaths paths, IBlobStore store, string keyPrefix = SyncSettings.DefaultKeyPrefix)
    {
        _paths = paths;
        _prefix = SyncSettings.NormalizePrefix(keyPrefix);
        _store = store;
        _storeFactory = () => store;
    }

    public bool IsConfigured => _storeFactory is not null;

    public async Task<ConnectionTestResult> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            return new ConnectionTestResult(false, _notConfigured);
        }
        try
        {
            await Store.ListAsync(_prefix + "companies/", cancellationToken);
            return new ConnectionTestResult(true, _bucketName is { Length: > 0 }
                ? $"Connected to “{_bucketName}”. Sync is ready to use."
                : "Connected. Sync is ready to use.");
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return new ConnectionTestResult(false, Describe(ex).Message, ex);
        }
    }

    public async Task<SyncStatus> GetStatusAsync(CompanyLedger ledger, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            return new SyncStatus(SyncState.NotConfigured, _notConfigured);
        }
        try
        {
            var remote = await ReadManifestAsync(ledger.Id, cancellationToken);
            var local = ReadLocalState(ledger);
            return Decide(remote, local) switch
            {
                Action.Upload when remote is null => new SyncStatus(SyncState.NotInCloud, "This company hasn't been saved to the cloud yet."),
                Action.Upload => new SyncStatus(SyncState.LocalChanges, "This computer has changes that aren't in the cloud yet.", remote),
                Action.None => new SyncStatus(SyncState.UpToDate, "Everything is up to date.", remote),
                Action.Download => new SyncStatus(SyncState.CloudChanges, $"There is a newer copy in the cloud, saved from {remote!.MachineName}.", remote),
                _ => ConflictStatus(remote!, local),
            };
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            var (message, kind) = Describe(ex);
            return new SyncStatus(SyncState.Failed, message, FailureKind: kind, Error: ex);
        }
    }

    /// <summary>
    /// Brings this computer and the cloud together. A conflict changes nothing and is returned for the user to decide;
    /// call again with a <paramref name="choice"/> to resolve it.
    /// </summary>
    public async Task<SyncResult> SyncAsync(CompanyLedger ledger, ConflictChoice? choice = null, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            return new SyncResult.NotConfigured(_notConfigured);
        }
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var remote = await ReadManifestAsync(ledger.Id, cancellationToken);
            var local = ReadLocalState(ledger);
            var action = Decide(remote, local);
            if (action == Action.Conflict)
            {
                action = choice switch
                {
                    ConflictChoice.KeepThisComputer => Action.Upload,
                    ConflictChoice.KeepCloud => Action.Download,
                    _ => Action.Conflict,
                };
            }

            return action switch
            {
                Action.Upload => await UploadAsync(ledger, remote, cancellationToken),
                Action.Download => await DownloadAsync(ledger, remote!, cancellationToken),
                Action.None => new SyncResult.UpToDate(),
                _ => new SyncResult.Conflict(ConflictDetails(remote!, local)),
            };
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return Failed(ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The companies in the cloud, so a second computer can pull one it doesn't have yet.</summary>
    public async Task<RemoteCompaniesResult> ListRemoteCompaniesAsync(CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            return new RemoteCompaniesResult([], _notConfigured);
        }
        try
        {
            var keys = await Store.ListAsync(_prefix + "companies/", cancellationToken);
            var result = new List<RemoteCompany>();
            foreach (var key in keys.Where(k => k.EndsWith("/manifest.json", StringComparison.Ordinal)))
            {
                if (await ReadManifestByKeyAsync(key, cancellationToken) is { } manifest)
                {
                    result.Add(new RemoteCompany(manifest, File.Exists(_paths.CompanyFile(manifest.CompanyId))));
                }
            }
            return new RemoteCompaniesResult(result.OrderBy(r => r.Manifest.CompanyName, StringComparer.CurrentCultureIgnoreCase).ToList(), null);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return new RemoteCompaniesResult([], Describe(ex).Message, ex);
        }
    }

    /// <summary>Downloads a company that is in the cloud but not on this computer.</summary>
    public async Task<SyncResult> DownloadNewAsync(string companyId, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            return new SyncResult.NotConfigured(_notConfigured);
        }
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var target = _paths.CompanyFile(companyId);
            if (File.Exists(target))
            {
                return new SyncResult.Failed("This company is already on this computer. Open it and use Sync instead.", SyncFailureKind.LocalFile);
            }
            var remote = await ReadManifestAsync(companyId, cancellationToken);
            if (remote is null)
            {
                return new SyncResult.Failed("That company could not be found in the cloud.", SyncFailureKind.CloudCopy);
            }

            var temp = await FetchSnapshotAsync(companyId, remote, cancellationToken);
            Directory.CreateDirectory(_paths.CompaniesFolder);
            File.Move(temp, target);
            return new SyncResult.Downloaded(remote, null);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return Failed(ex);
        }
        finally
        {
            _gate.Release();
        }
    }

    private IBlobStore Store => _store ??= _storeFactory!();

    private string CompanyPrefix(string companyId) => $"{_prefix}companies/{companyId}/";
    private string SnapshotKey(string companyId, string snapshotId) => CompanyPrefix(companyId) + $"ledger-{snapshotId}.db";
    private string ManifestKey(string companyId) => CompanyPrefix(companyId) + "manifest.json";

    private enum Action { None, Upload, Download, Conflict }

    private sealed record LocalState(string BaseSnapshotId, bool Dirty, DateTime? LastModifiedUtc);

    private static LocalState ReadLocalState(CompanyLedger ledger) => ledger.Database.Read(c =>
    {
        var meta = CompanyDatabase.ReadAllMeta(c);
        var modified = meta.GetValueOrDefault(MetaKeys.LastModifiedAt);
        return new LocalState(
            meta.GetValueOrDefault(MetaKeys.BaseSnapshotId, ""),
            meta.GetValueOrDefault(MetaKeys.Dirty) == "1",
            string.IsNullOrEmpty(modified) ? null : DbText.ToTimestamp(modified));
    });

    /// <summary>The decision table: the whole sync policy in one place.</summary>
    private static Action Decide(SyncManifest? remote, LocalState local)
    {
        if (remote is null)
        {
            return Action.Upload;
        }
        if (remote.SnapshotId == local.BaseSnapshotId)
        {
            return local.Dirty ? Action.Upload : Action.None;
        }
        return local.Dirty ? Action.Conflict : Action.Download;
    }

    private static SyncConflict ConflictDetails(SyncManifest remote, LocalState local) =>
        new(remote.MachineName, remote.UploadedAtUtc, local.LastModifiedUtc);

    private static SyncStatus ConflictStatus(SyncManifest remote, LocalState local)
    {
        var details = ConflictDetails(remote, local);
        return new SyncStatus(SyncState.Conflict, details.Message, remote, details);
    }

    private async Task<SyncResult> UploadAsync(CompanyLedger ledger, SyncManifest? previous, CancellationToken cancellationToken)
    {
        var temp = _paths.NewTempFile();
        try
        {
            // A consistent snapshot, taken without touching the local file.
            using (var connection = ledger.Database.Open())
            {
                connection.Execute("VACUUM INTO @temp", new { temp });
            }

            var snapshotId = Guid.NewGuid().ToString();
            long revision;
            string companyName;
            using (var connection = CompanyDatabase.OpenFile(temp))
            {
                revision = long.Parse(CompanyDatabase.GetMeta(connection, MetaKeys.Revision) ?? "0");
                companyName = CompanyDatabase.GetMeta(connection, MetaKeys.CompanyName) ?? "";
                CompanyDatabase.SetMeta(connection, MetaKeys.BaseSnapshotId, snapshotId);
                CompanyDatabase.SetMeta(connection, MetaKeys.Dirty, "0");
            }

            var dbKey = SnapshotKey(ledger.Id, snapshotId);
            var manifest = new SyncManifest(ledger.Id, companyName, snapshotId, dbKey, revision, DateTime.UtcNow, Environment.MachineName, AppVersion);
            await using (var db = File.OpenRead(temp))
            {
                await Store.PutAsync(dbKey, db, cancellationToken);
            }
            using (var json = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJson)))
            {
                await Store.PutAsync(ManifestKey(ledger.Id), json, cancellationToken);
            }

            // Only now, with both uploads done, does the local file learn about the snapshot.
            // Changes made while uploading keep it dirty so they go up next time.
            ledger.Database.RecordUploadedSnapshot(snapshotId, revision);
            await DeleteSupersededAsync(previous, dbKey);
            return new SyncResult.Uploaded(manifest);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>
    /// Best effort: a snapshot left behind costs a little storage, never correctness. Only the snapshot the old manifest named is
    /// removed; anything else may be another computer's upload whose manifest is about to land.
    /// </summary>
    private async Task DeleteSupersededAsync(SyncManifest? previous, string currentKey)
    {
        if (previous is null || previous.DbKey == currentKey)
        {
            return;
        }
        try
        {
            await Store.DeleteAsync(previous.DbKey);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            // Not a sync failure; the cloud's committed state is already correct.
        }
    }

    private async Task<SyncResult> DownloadAsync(CompanyLedger ledger, SyncManifest remote, CancellationToken cancellationToken)
    {
        var temp = await FetchSnapshotAsync(ledger.Id, remote, cancellationToken);
        try
        {
            var backup = CompanyStore.NewBackupPath(_paths, ledger.Id, ledger.Name);
            File.Copy(ledger.FilePath, backup);
            File.Move(temp, ledger.FilePath, overwrite: true);
            CompanyStore.PruneBackups(_paths, ledger.Id);
            return new SyncResult.Downloaded(remote, backup);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>Downloads exactly the snapshot the manifest names to a temp file and checks it is a usable copy of the same company.</summary>
    private async Task<string> FetchSnapshotAsync(string companyId, SyncManifest manifest, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(manifest.DbKey) || !manifest.DbKey.StartsWith(CompanyPrefix(companyId), StringComparison.Ordinal))
        {
            throw new SyncFailureException("The cloud copy's description file is damaged. Try syncing from the other computer again.", SyncFailureKind.CloudCopy);
        }
        var temp = _paths.NewTempFile();
        try
        {
            await using (var content = await Store.GetAsync(manifest.DbKey, cancellationToken)
                                       ?? throw new SyncFailureException("The cloud copy of this company is incomplete, so it can't be downloaded. Try syncing from the other computer again.", SyncFailureKind.CloudCopy))
            await using (var file = File.Create(temp))
            {
                await content.CopyToAsync(file, cancellationToken);
            }

            if (CompanyDatabase.TryReadCompanyId(temp) != companyId)
            {
                throw new SyncFailureException("The cloud copy is damaged or belongs to a different company, so it wasn't downloaded. Nothing was changed.", SyncFailureKind.CloudCopy);
            }
            using (var connection = CompanyDatabase.OpenFile(temp))
            {
                Schema.Migrate(connection);
            }
            return temp;
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    private Task<SyncManifest?> ReadManifestAsync(string companyId, CancellationToken cancellationToken) =>
        ReadManifestByKeyAsync(ManifestKey(companyId), cancellationToken);

    private async Task<SyncManifest?> ReadManifestByKeyAsync(string key, CancellationToken cancellationToken)
    {
        await using var stream = await Store.GetAsync(key, cancellationToken);
        if (stream is null)
        {
            return null;
        }
        try
        {
            return await JsonSerializer.DeserializeAsync<SyncManifest>(stream, ManifestJson, cancellationToken);
        }
        catch (JsonException)
        {
            throw new SyncFailureException("The cloud copy's description file is damaged. Try syncing from the other computer again.", SyncFailureKind.CloudCopy);
        }
    }

    private static string AppVersion =>
        typeof(SyncService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(SyncService).Assembly.GetName().Version?.ToString()
        ?? "";

    private static bool IsExpected(Exception ex) => ex is not (OperationCanceledException { CancellationToken.IsCancellationRequested: true }
        or OutOfMemoryException or StackOverflowException);

    /// <summary>
    /// A failed sync or download. Nothing on this computer is replaced until a download has fully arrived and checked out,
    /// so the message says the local copy is unchanged.
    /// </summary>
    private static SyncResult.Failed Failed(Exception ex)
    {
        var (message, kind) = Describe(ex);
        if (!message.Contains("Nothing was changed", StringComparison.Ordinal) && !message.Contains("unchanged", StringComparison.Ordinal))
        {
            message += " The company on this computer is unchanged.";
        }
        return new SyncResult.Failed(message, kind, ex);
    }

    /// <summary>Turns any sync failure into a sentence for the user, and says what kind of failure it was.</summary>
    internal static (string Message, SyncFailureKind Kind) Describe(Exception ex)
    {
        switch (ex)
        {
            case SyncFailureException failure:
                return (failure.Message, failure.Kind);
            case ValidationException:
                return (ex.Message, SyncFailureKind.Other);
            case AmazonS3Exception s3:
                return s3.ErrorCode switch
                {
                    "NoSuchBucket" => ("The cloud storage bucket in sync settings doesn't exist. Please check the bucket name.", SyncFailureKind.Settings),
                    "InvalidBucketName" => ("The bucket name in sync settings isn't a valid name. Please check it.", SyncFailureKind.Settings),
                    "AccessDenied" or "AllAccessDisabled" => ("Your AWS account isn't allowed to use this bucket. Please check the credentials in sync settings.", SyncFailureKind.Settings),
                    "InvalidAccessKeyId" => ("The AWS access key isn't recognized. Please check the access key in sync settings.", SyncFailureKind.Settings),
                    "SignatureDoesNotMatch" => ("The AWS secret key is wrong. Please enter it again in sync settings.", SyncFailureKind.Settings),
                    "ExpiredToken" or "TokenRefreshRequired" => ("Your AWS sign-in has expired. Please refresh your AWS credentials and try again.", SyncFailureKind.Settings),
                    "PermanentRedirect" or "AuthorizationHeaderMalformed" or "IllegalLocationConstraintException" =>
                        ("The bucket is in a different AWS region than the one in sync settings. Please check the region.", SyncFailureKind.Settings),
                    "RequestTimeTooSkewed" =>
                        ("This computer's clock is wrong, so the cloud refused the request. Please correct the date and time and try again.", SyncFailureKind.Settings),
                    "SlowDown" or "ServiceUnavailable" or "InternalError" =>
                        ("The cloud storage is busy right now. Please try again in a few minutes.", SyncFailureKind.Connection),
                    _ when s3.StatusCode == System.Net.HttpStatusCode.Forbidden =>
                        ("Your AWS account isn't allowed to use this bucket. Please check the credentials in sync settings.", SyncFailureKind.Settings),
                    _ when s3.StatusCode == System.Net.HttpStatusCode.MovedPermanently =>
                        ("The bucket is in a different AWS region than the one in sync settings. Please check the region.", SyncFailureKind.Settings),
                    _ => ($"The cloud storage reported a problem ({s3.ErrorCode ?? s3.StatusCode.ToString()}). Please try again later.", SyncFailureKind.Other),
                };
        }

        if (ex is TaskCanceledException or TimeoutException || FindInner<TimeoutException>(ex) is not null)
        {
            return ("The cloud took too long to answer. Please check your internet connection and try again.", SyncFailureKind.Connection);
        }
        if (FindInner<HttpRequestException>(ex) is not null || FindInner<SocketException>(ex) is not null)
        {
            return ("Couldn't reach the cloud. Please check your internet connection and try again.", SyncFailureKind.Connection);
        }
        if (ex is AmazonClientException or AmazonServiceException)
        {
            return ("Couldn't connect to the cloud with the AWS credentials in sync settings. Please check them and try again.", SyncFailureKind.Settings);
        }
        if (ex is SqliteException)
        {
            return ((FailureText.ForCompanyFile(ex) ?? "The company file couldn't be read.") + " Nothing was changed.", SyncFailureKind.LocalFile);
        }
        if (ex is IOException or UnauthorizedAccessException)
        {
            return ((FailureText.ForFile(ex, "a file needed for syncing") ?? "A file needed for syncing couldn't be read or written.") + " Nothing was changed.", SyncFailureKind.LocalFile);
        }
        return ("Something went wrong while syncing, and nothing was changed. Please try again.", SyncFailureKind.Other);
    }

    private static T? FindInner<T>(Exception ex) where T : Exception
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is T match)
            {
                return match;
            }
        }
        return null;
    }
}
