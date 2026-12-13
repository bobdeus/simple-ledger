namespace Updates.Core;

/// <summary>A newer release that carries this program's file.</summary>
/// <param name="Sha256">The file's SHA-256 in lower-case hex, when the feed gives one.</param>
/// <param name="PageUrl">The release's web page, for downloading by hand; null when the feed doesn't give a usable one.</param>
public sealed record UpdateOffer(Version Version, string DownloadUrl, long Size, string? Sha256, string? PageUrl)
{
    public string VersionText => Version.ToString();
}

/// <summary>The answer to "is there a newer version?".</summary>
public abstract record UpdateCheck
{
    public sealed record UpToDate : UpdateCheck;

    public sealed record Available(UpdateOffer Offer) : UpdateCheck;

    /// <param name="Message">A plain sentence for the user.</param>
    public sealed record Failed(string Message, Exception Error) : UpdateCheck;
}

public enum UpdateStep
{
    Preparing,
    Downloading,
    Verifying,
    Replacing,
    Restarting,
}

/// <summary>
/// Updating failed at <see cref="Step"/>. The message carries the feed, the announced version and the sizes once the caller
/// has filled them in, so a problem report says exactly what happened.
/// </summary>
public sealed class UpdateException(UpdateStep step, string message, Exception? inner = null, bool cannotReplace = false)
    : Exception(message, inner)
{
    public UpdateStep Step { get; } = step;

    /// <summary>The program's folder doesn't let it replace its own file (no permission), so updating by hand is the way.</summary>
    public bool CannotReplace { get; } = cannotReplace;

    public string? FeedUrl { get; set; }
    public UpdateOffer? Offer { get; set; }

    /// <summary>How many bytes had been downloaded when it failed, when that is known.</summary>
    public long? DownloadedBytes { get; set; }

    public override string Message
    {
        get
        {
            var parts = new List<string> { $"step: {Step}" };
            if (FeedUrl is not null)
            {
                parts.Add($"feed: {FeedUrl}");
            }
            if (Offer is not null)
            {
                parts.Add($"announced version: {Offer.VersionText}");
                parts.Add($"expected size: {Offer.Size:N0} bytes");
                parts.Add($"download: {Offer.DownloadUrl}");
            }
            if (DownloadedBytes is { } bytes)
            {
                parts.Add($"downloaded: {bytes:N0} bytes");
            }
            return $"{base.Message} ({string.Join("; ", parts)})";
        }
    }
}
