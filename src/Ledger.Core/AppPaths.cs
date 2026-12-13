namespace Ledger.Core;

/// <summary>The folder layout under the application root. Always passed in explicitly so tests can point it elsewhere.</summary>
public sealed record AppPaths(string Root)
{
    public static AppPaths Default { get; } =
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleLedger"));

    public string CompaniesFolder => Path.Combine(Root, "Companies");
    public string BackupsFolder => Path.Combine(Root, "Backups");
    public string TempFolder => Path.Combine(Root, "Temp");
    public string SettingsFile => Path.Combine(Root, "settings.json");

    public string CompanyFile(string companyId) => Path.Combine(CompaniesFolder, companyId + ".db");

    public void EnsureFolders()
    {
        Directory.CreateDirectory(CompaniesFolder);
        Directory.CreateDirectory(BackupsFolder);
        Directory.CreateDirectory(TempFolder);
    }

    internal string NewTempFile(string extension = ".db")
    {
        Directory.CreateDirectory(TempFolder);
        return Path.Combine(TempFolder, Guid.NewGuid().ToString("N") + extension);
    }
}
