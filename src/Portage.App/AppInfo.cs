using System.Reflection;
using Portage.Core;
using Updates.Core;

namespace Portage.App;

/// <summary>Name, version, support address and update source of this build, read once from the assembly.</summary>
public static class AppInfo
{
    public const string Name = "Portage";

    private static readonly Assembly Assembly = typeof(AppInfo).Assembly;

    /// <summary>The release version, without the source-revision suffix the SDK appends.</summary>
    public static string Version { get; } =
        (Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
         ?? Assembly.GetName().Version?.ToString() ?? "unknown").Split('+')[0];

    /// <summary>The address this build was given; empty when it was given none. Reports go to <see cref="SupportEmail"/>.</summary>
    public static string BuiltInSupportEmail { get; } = Metadata("SupportEmail");

    /// <summary>
    /// Where problem reports are sent: the built-in address, else the one saved in Simple Ledger's data folder (which outlives
    /// an update to a build without one); empty when there is neither.
    /// </summary>
    public static string SupportEmail { get; } = EffectiveSupportEmail();

    /// <summary>"owner/repository" on GitHub that updates come from; empty switches updating off.</summary>
    public static string UpdateRepository { get; } = Metadata("UpdateRepository");

    private static string EffectiveSupportEmail()
    {
        try
        {
            return SupportContact.Effective(BuiltInSupportEmail, ReportStore.DataHome);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or System.IO.IOException)
        {
            // SIMPLE_LEDGER_HOME isn't a usable path; reports can still go to the built-in address.
            return BuiltInSupportEmail;
        }
    }

    private static string Metadata(string key) =>
        Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value?.Trim() ?? "";
}
