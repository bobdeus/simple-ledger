using System.Reflection;

namespace Ledger.App.Diagnostics;

/// <summary>Facts baked into the program when it was built.</summary>
public static class AppInfo
{
    private static readonly Assembly Assembly = typeof(AppInfo).Assembly;

    public const string ProductName = "Simple Ledger";

    /// <summary>"1.1.0": the version from the project file, without any source revision suffix.</summary>
    public static string Version { get; } =
        (Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
         ?? Assembly.GetName().Version?.ToString(3)
         ?? "").Split('+')[0];

    /// <summary>
    /// Where error reports are sent: the SupportEmail build property, baked in as assembly metadata. Empty when the build
    /// wasn't given one, in which case the email draft opens with no recipient.
    /// </summary>
    public static string SupportEmail { get; } =
        Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "SupportEmail")?.Value?.Trim() ?? "";
}
