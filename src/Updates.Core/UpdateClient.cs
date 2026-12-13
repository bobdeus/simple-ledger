using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Updates.Core;

/// <summary>
/// Asks the feed whether a newer release exists, and downloads and checks its file. Sends nothing about the user or the
/// computer: the only identifying header is "&lt;product&gt;/&lt;version&gt;".
/// </summary>
public sealed class UpdateClient : IDisposable
{
    public const string CouldNotCheckMessage = "Couldn't check for updates. Check your internet connection and try again.";

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(15);

    // A download that receives nothing for this long is given up; a slow but moving one carries on.
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly string _product;

    /// <param name="product">The User-Agent product token, such as "SimpleLedger" (no spaces).</param>
    /// <param name="handler">For tests; the default handler follows GitHub's redirect to its file store.</param>
    public UpdateClient(string feedUrl, string product, HttpMessageHandler? handler = null)
    {
        FeedUrl = feedUrl;
        _product = product;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = Timeout.InfiniteTimeSpan;
    }

    public string FeedUrl { get; }

    public async Task<UpdateCheck> CheckAsync(string currentVersion, string assetName, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(CheckTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, FeedUrl);
            AddHeaders(request, currentVersion);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            // GitHub answers 404 while a repository has no published release yet.
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheck.UpToDate();
            }
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync(timeout.Token);
            return Evaluate(json, currentVersion, assetName);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return new UpdateCheck.Failed(CouldNotCheckMessage,
                new TimeoutException($"The update feed {FeedUrl} didn't answer within {CheckTimeout.TotalSeconds:0} seconds.", ex));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or InvalidOperationException
                                       or UriFormatException or FormatException or NotSupportedException)
        {
            return new UpdateCheck.Failed(CouldNotCheckMessage, ex);
        }
    }

    /// <summary>
    /// Reads a release document. A tag that isn't a version, a release that isn't newer, or one without this program's file
    /// all mean "no update"; a document that isn't JSON at all throws.
    /// </summary>
    public static UpdateCheck Evaluate(string json, string currentVersion, string assetName)
    {
        using var document = JsonDocument.Parse(json);
        var release = document.RootElement;
        if (release.ValueKind != JsonValueKind.Object
            || !Version.TryParse(currentVersion, out var current)
            || Text(release, "tag_name") is not { } tag
            || !Version.TryParse(tag.Trim().TrimStart('v', 'V'), out var offered)
            || Normalise(offered) <= Normalise(current)
            || !release.TryGetProperty("assets", out var assets)
            || assets.ValueKind != JsonValueKind.Array)
        {
            return new UpdateCheck.UpToDate();
        }
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object || Text(asset, "name") != assetName)
            {
                continue;
            }
            if (Text(asset, "browser_download_url") is not { Length: > 0 } url
                || !asset.TryGetProperty("size", out var sizeElement)
                || !sizeElement.TryGetInt64(out var size)
                || size <= 0)
            {
                return new UpdateCheck.UpToDate();
            }
            return new UpdateCheck.Available(new UpdateOffer(offered, url, size, Sha256Of(Text(asset, "digest")), WebPage(Text(release, "html_url"))));
        }
        return new UpdateCheck.UpToDate();
    }

    /// <summary>
    /// Downloads the offered file next to the program as "&lt;name&gt;.download" and checks it is the file announced. Returns its
    /// path. Anything wrong deletes the download and throws <see cref="UpdateException"/>; the running program is never touched.
    /// </summary>
    /// <param name="progress">Whole percentages, 0 to 100.</param>
    public async Task<string> DownloadAsync(UpdateOffer offer, string exePath, string currentVersion, IProgress<int>? progress, CancellationToken ct)
    {
        var target = ExeSwap.DownloadPath(exePath);
        long received = 0;
        try
        {
            CheckAddress(offer.DownloadUrl);
            using (var stall = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                stall.CancelAfter(StallTimeout);
                using var request = new HttpRequestMessage(HttpMethod.Get, offer.DownloadUrl);
                AddHeaders(request, currentVersion);
                request.Headers.Accept.ParseAdd("application/octet-stream");
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token);
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(stall.Token);
                await using var file = OpenTarget(target);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                var lastPercent = -1;
                int read;
                while ((read = await source.ReadAsync(buffer, stall.Token)) > 0)
                {
                    stall.CancelAfter(StallTimeout);
                    received += read;
                    if (received > offer.Size)
                    {
                        throw new UpdateException(UpdateStep.Verifying, "The download is bigger than the release says it should be.");
                    }
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), stall.Token);
                    var percent = (int)(received * 100 / offer.Size);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress?.Report(percent);
                    }
                }
                await file.FlushAsync(stall.Token);
                if (received != offer.Size)
                {
                    throw new UpdateException(UpdateStep.Verifying, "The download is smaller than the release says it should be.");
                }
                if (offer.Sha256 is { } expected && Convert.ToHexStringLower(hash.GetHashAndReset()) != expected)
                {
                    throw new UpdateException(UpdateStep.Verifying, "The download's SHA-256 doesn't match the one the release gives.");
                }
            }
            Verify(target, offer);
            return target;
        }
        catch (Exception ex)
        {
            TryDelete(target);
            var failure = ex switch
            {
                UpdateException update => update,
                OperationCanceledException when !ct.IsCancellationRequested =>
                    new UpdateException(UpdateStep.Downloading, $"The download stopped: nothing arrived for {StallTimeout.TotalSeconds:0} seconds.", ex),
                UnauthorizedAccessException =>
                    new UpdateException(UpdateStep.Downloading, "The download couldn't be saved in the program's folder.", ex, cannotReplace: true),
                HttpRequestException or IOException or InvalidOperationException or UriFormatException =>
                    new UpdateException(UpdateStep.Downloading, $"The download failed: {ex.Message}", ex),
                _ => null,
            };
            if (failure is null)
            {
                throw;
            }
            failure.FeedUrl ??= FeedUrl;
            failure.Offer ??= offer;
            failure.DownloadedBytes ??= received;
            throw failure;
        }
    }

    public void Dispose() => _http.Dispose();

    private void AddHeaders(HttpRequestMessage request, string currentVersion) =>
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue(_product, string.IsNullOrWhiteSpace(currentVersion) ? "0" : currentVersion));

    /// <summary>Only GitHub over https, unless the feed itself was replaced for testing.</summary>
    private static void CheckAddress(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
        {
            throw new UpdateException(UpdateStep.Preparing, "The release gives a download address that isn't a web address.");
        }
        if (!UpdateFeed.IsOverridden && (uri.Scheme != Uri.UriSchemeHttps || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)))
        {
            throw new UpdateException(UpdateStep.Preparing, "The release's download address isn't on github.com over https, so it wasn't used.");
        }
    }

    private static FileStream OpenTarget(string path) => new(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

    /// <summary>The checks that need the whole file on disk: it is a Windows program, and it says it is the announced version.</summary>
    private static void Verify(string path, UpdateOffer offer)
    {
        using (var file = File.OpenRead(path))
        {
            if (file.ReadByte() != 'M' || file.ReadByte() != 'Z')
            {
                throw new UpdateException(UpdateStep.Verifying, "The download isn't a Windows program.");
            }
        }
        var productVersion = FileVersionInfo.GetVersionInfo(path).ProductVersion?.Split('+')[0].Trim();
        if (!Version.TryParse(productVersion, out var actual) || Normalise(actual) != Normalise(offer.Version))
        {
            throw new UpdateException(UpdateStep.Verifying,
                $"The downloaded program says it is version {(string.IsNullOrEmpty(productVersion) ? "(none)" : productVersion)}, not the version the release announced.");
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>"sha256:&lt;hex&gt;" as GitHub gives it, as lower-case hex; null for anything else.</summary>
    private static string? Sha256Of(string? digest)
    {
        const string prefix = "sha256:";
        if (digest is null || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var hex = digest[prefix.Length..].Trim().ToLowerInvariant();
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex : null;
    }

    private static string? WebPage(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" ? uri.AbsoluteUri : null;

    /// <summary>"1.2" and "1.2.0" are the same version.</summary>
    private static Version Normalise(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the next start's clean-up.
        }
    }
}
