namespace Updates.Core;

/// <summary>
/// Where problem reports go, kept in a file in the data folder so the address survives an update. A privately built copy
/// has the address built in; the public release has none. When the private copy updates itself from the public release,
/// the address it wrote down earlier is still found here. Both programs share the file.
/// </summary>
public static class SupportContact
{
    public const string FileName = "support-contact.txt";

    private const int MaxLength = 200;

    /// <summary>The built-in address when there is one, otherwise the one saved in the data folder, otherwise "".</summary>
    public static string Effective(string builtIn, string dataHome)
    {
        if (!string.IsNullOrWhiteSpace(builtIn))
        {
            return builtIn.Trim();
        }
        try
        {
            var path = Path.Combine(dataHome, FileName);
            if (!File.Exists(path))
            {
                return "";
            }
            var saved = File.ReadAllText(path);
            saved = saved.EndsWith("\r\n", StringComparison.Ordinal) ? saved[..^2] : saved.EndsWith('\n') ? saved[..^1] : saved;
            return IsAcceptable(saved) ? saved : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return "";
        }
    }

    /// <summary>Saves the built-in address in the data folder when it is missing or different there. Best effort; never throws.</summary>
    public static void Remember(string builtIn, string dataHome)
    {
        var address = builtIn.Trim();
        if (!IsAcceptable(address))
        {
            return;
        }
        try
        {
            var path = Path.Combine(dataHome, FileName);
            if (File.Exists(path) && File.ReadAllText(path) == address)
            {
                return;
            }
            Directory.CreateDirectory(dataHome);
            File.WriteAllText(path, address);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Only matters after an update to a build without an address; nothing for the user to do now.
        }
    }

    /// <summary>
    /// One address, safe to put into a mailto: link as is: one line, under 200 characters, exactly one "@", and no spaces,
    /// control characters or characters with a meaning in a link.
    /// </summary>
    public static bool IsAcceptable(string? address) =>
        address is { Length: > 0 and < MaxLength }
        && address.Count(c => c == '@') == 1
        && !address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '?' or '&' or ',' or ';' or '%');
}
