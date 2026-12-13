using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.Runtime.CredentialManagement;
using Amazon.S3;
using Amazon.S3.Model;
using Ledger.Core.Settings;

namespace Ledger.Core.Sync;

/// <summary>Amazon S3, using the bucket, region and credentials from <see cref="SyncSettings"/>.</summary>
public sealed class S3BlobStore : IBlobStore, IDisposable
{
    private readonly AmazonS3Client _client;
    private readonly string _bucket;

    public S3BlobStore(SyncSettings settings)
    {
        if (!settings.IsConfigured)
        {
            throw new SyncFailureException(settings.MissingSettingMessage ?? SyncSettingsText.NotSetUp, SyncFailureKind.Settings);
        }
        _bucket = settings.BucketName.Trim();
        var regionName = settings.Region.Trim();
        // An unknown name would otherwise surface later as "can't reach the cloud".
        var region = RegionEndpoint.EnumerableAllRegions.FirstOrDefault(r => string.Equals(r.SystemName, regionName, StringComparison.OrdinalIgnoreCase))
                     ?? throw new SyncFailureException(
                         $"“{regionName}” isn't an AWS region. Please check the region in sync settings; it usually looks like us-east-1.", SyncFailureKind.Settings);
        _client = new AmazonS3Client(ResolveCredentials(settings), region);
    }

    public async Task PutAsync(string key, Stream content, CancellationToken cancellationToken = default)
    {
        var request = new PutObjectRequest
        {
            BucketName = _bucket,
            Key = key,
            InputStream = content,
            AutoCloseStream = false,
        };
        await _client.PutObjectAsync(request, cancellationToken);
    }

    public async Task<Stream?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _client.GetObjectAsync(_bucket, key, cancellationToken);
            var buffer = new MemoryStream();
            await response.ResponseStream.CopyToAsync(buffer, cancellationToken);
            buffer.Position = 0;
            return buffer;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound && ex.ErrorCode != "NoSuchBucket")
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<string>> ListAsync(string prefix, CancellationToken cancellationToken = default)
    {
        var keys = new List<string>();
        var request = new ListObjectsV2Request { BucketName = _bucket, Prefix = prefix };
        while (true)
        {
            var response = await _client.ListObjectsV2Async(request, cancellationToken);
            keys.AddRange((response.S3Objects ?? []).Select(o => o.Key));
            if (response.IsTruncated != true)
            {
                return keys;
            }
            request.ContinuationToken = response.NextContinuationToken;
        }
    }

    public async Task DeleteAsync(string key, CancellationToken cancellationToken = default) =>
        await _client.DeleteObjectAsync(_bucket, key, cancellationToken);

    public void Dispose() => _client.Dispose();

    private static AWSCredentials ResolveCredentials(SyncSettings settings)
    {
        if (settings.CredentialMode == CredentialMode.Keys)
        {
            var keys = settings.GetKeys()
                       ?? throw new SyncFailureException(
                           "The saved AWS keys can't be read on this computer or by this Windows user. Please enter the access keys again in sync settings.",
                           SyncFailureKind.Settings);
            return new BasicAWSCredentials(keys.AccessKeyId, keys.SecretAccessKey);
        }

        var profile = settings.ProfileName.Trim();
        if (new CredentialProfileStoreChain().TryGetAWSCredentials(profile, out var credentials))
        {
            return credentials;
        }
        throw new SyncFailureException(
            $"The AWS profile “{profile}” wasn't found on this computer. Please check the profile name in sync settings.", SyncFailureKind.Settings);
    }
}
