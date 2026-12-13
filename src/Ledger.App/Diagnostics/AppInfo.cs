using System.Reflection;

namespace Ledger.App.Diagnostics;

/// <summary>Facts baked into the program when it was built.</summary>
public static class AppInfo
{
    private static readonly Assembly Assembly = typeof(AppInfo).Assembly;

    public const string ProductName = "Simple Ledger";

    /// <summary>"1.2.0": the version from the build properties, without any source revision suffix.</summary>
    public static string Version { get; } =
        (Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
         ?? Assembly.GetName().Version?.ToString(3)
         ?? "").Split('+')[0];

    /// <summary>
    /// The SupportEmail build property, baked in as assembly metadata; empty when the build wasn't given one. Reports go to
    /// <see cref="ViewModels.AppServices.SupportEmail"/>, which falls back to the address saved in the data folder.
    /// </summary>
    public static string SupportEmail { get; } = Metadata("SupportEmail");

    /// <summary>"owner/repository" on GitHub that updates come from (the UpdateRepository build property); empty switches updating off.</summary>
    public static string UpdateRepository { get; } = Metadata("UpdateRepository");

    private static string Metadata(string key) =>
        Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value?.Trim() ?? "";
}
