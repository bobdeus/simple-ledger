namespace Ledger.App.Services;

/// <summary>Appends unexpected errors to Logs\error-yyyy-MM-dd.log in the data folder.</summary>
public sealed class ErrorLog(string folder)
{
    private readonly Lock _gate = new();

    public void Write(string source, Exception exception)
    {
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, $"error-{DateTime.Now:yyyy-MM-dd}.log");
                File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {source}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logging must never become a second failure.
        }
    }
}
