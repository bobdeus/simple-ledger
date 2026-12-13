namespace Portage.App;

/// <param name="ReplayFolder"><c>--replay "&lt;folder&gt;"</c>: answer from an earlier export instead of QuickBooks.</param>
/// <param name="OutputFolder"><c>--out "&lt;folder&gt;"</c>: preset where the export is saved.</param>
public sealed record AppOptions(string? ReplayFolder, string? OutputFolder)
{
    public static AppOptions Parse(IReadOnlyList<string> args)
    {
        string? replay = null, output = null;
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (args[i].Equals("--replay", StringComparison.OrdinalIgnoreCase)) replay = args[++i];
            else if (args[i].Equals("--out", StringComparison.OrdinalIgnoreCase)) output = args[++i];
        }
        return new AppOptions(replay, output) { Arguments = args.ToList() };
    }

    /// <summary>The whole command line, handed on to the new version when it restarts after an update.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];
}
