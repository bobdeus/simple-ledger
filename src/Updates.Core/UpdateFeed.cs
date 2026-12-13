namespace Updates.Core;

/// <summary>Where the programs look for a newer version.</summary>
public static class UpdateFeed
{
    /// <summary>
    /// A full URL to a document shaped like GitHub's "latest release" answer, used instead of the repository's feed. Meant for
    /// testing: it also lifts the rule that downloads must come from github.com over https.
    /// </summary>
    public const string OverrideVariable = "SIMPLE_LEDGER_UPDATE_FEED";

    public static bool IsOverridden => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OverrideVariable));

    /// <summary>The feed to check, or null when updating is switched off (no repository was built in and there is no override).</summary>
    /// <param name="repository">"owner/repository" on GitHub, from the UpdateRepository build property.</param>
    public static string? Url(string? repository)
    {
        if (Environment.GetEnvironmentVariable(OverrideVariable) is { } custom && !string.IsNullOrWhiteSpace(custom))
        {
            return custom.Trim();
        }
        return string.IsNullOrWhiteSpace(repository) ? null : $"https://api.github.com/repos/{repository.Trim()}/releases/latest";
    }
}
