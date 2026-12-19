namespace Portage.App;

/// <param name="ReplayFolder"><c>--replay "&lt;folder&gt;"</c>: answer from an earlier export instead of QuickBooks.</param>
/// <param name="OutputFolder"><c>--out "&lt;folder&gt;"</c>: preset where the export is saved.</param>
/// <param name="Debug"><c>--debug</c>: open the debug log window at startup.</param>
/// <param name="DebugXml"><c>--debug-xml</c>: save every raw QuickBooks request and reply beside the debug log from the start.</param>
public sealed record AppOptions(string? ReplayFolder, string? OutputFolder, bool Debug = false, bool DebugXml = false)
{
    public static AppOptions Parse(IReadOnlyList<string> args)
    {
        string? replay = null, output = null;
        bool debug = false, debugXml = false;
        for (var i = 0; i < args.Count; i++)
        {
            var hasValue = i < args.Count - 1;
            if (args[i].Equals("--replay", StringComparison.OrdinalIgnoreCase) && hasValue) replay = args[++i];
            else if (args[i].Equals("--out", StringComparison.OrdinalIgnoreCase) && hasValue) output = args[++i];
            else if (args[i].Equals("--debug", StringComparison.OrdinalIgnoreCase)) debug = true;
            else if (args[i].Equals("--debug-xml", StringComparison.OrdinalIgnoreCase)) debugXml = true;
        }
        return new AppOptions(replay, output, debug, debugXml) { Arguments = args.ToList() };
    }

    /// <summary>The whole command line, handed on to the new version when it restarts after an update.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];
}
