using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ledger.Core.Settings;

public sealed class SettingsStore(AppPaths paths)
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Reads settings.json, falling back to defaults when it is missing or can't be read. <see cref="CheckAtStartup"/> is what
    /// tells the user about a bad file; after that, a damaged file has been moved aside.
    /// </summary>
    public AppSettings Load()
    {
        try
        {
            return Read() ?? new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    /// <summary>
    /// Run once at startup. A damaged settings.json is kept as settings.damaged-&lt;time&gt;.json and removed, so the app starts
    /// with defaults; returns what happened so the user can be told, or null when the file is fine (or absent).
    /// </summary>
    public SettingsProblem? CheckAtStartup()
    {
        try
        {
            Read();
            return null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            var kept = Path.Combine(paths.Root, $"settings.damaged-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            try
            {
                File.Move(paths.SettingsFile, kept, overwrite: true);
                return new SettingsProblem(ex, kept);
            }
            catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException)
            {
                return new SettingsProblem(ex, null);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SettingsProblem(ex, null);
        }
    }

    private AppSettings? Read() =>
        File.Exists(paths.SettingsFile)
            ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(paths.SettingsFile), JsonOptions)
            : null;

    /// <summary>Writes to a temp file first so a crash mid-write never leaves a half-written settings file.</summary>
    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(paths.Root);
        var temp = paths.SettingsFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temp, paths.SettingsFile, overwrite: true);
    }

    public void Update(Action<AppSettings> change)
    {
        var settings = Load();
        change(settings);
        Save(settings);
    }
}

/// <summary>settings.json couldn't be used. <see cref="KeptCopyPath"/> is where the damaged file was kept, if it could be moved.</summary>
public sealed record SettingsProblem(Exception Error, string? KeptCopyPath);
