using System.Reflection;

namespace Portage.App;

/// <summary>Name, version and support address of this build, read once from the assembly.</summary>
public static class AppInfo
{
    public const string Name = "Portage";

    private static readonly Assembly Assembly = typeof(AppInfo).Assembly;

    /// <summary>The release version, without the source-revision suffix the SDK appends.</summary>
    public static string Version { get; } =
        (Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
         ?? Assembly.GetName().Version?.ToString() ?? "unknown").Split('+')[0];

    /// <summary>Where problem reports are sent; empty when the build did not supply one.</summary>
    public static string SupportEmail { get; } =
        Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "SupportEmail")?.Value?.Trim() ?? "";
}
