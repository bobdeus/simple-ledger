using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.App.Diagnostics;
using Ledger.Core;

namespace Ledger.App.ViewModels;

public sealed partial class SettingsViewModel : PageViewModel
{
    private readonly CompanyContext _context;
    private readonly ShellViewModel _shell;

    public SettingsViewModel(CompanyContext context, ShellViewModel shell)
    {
        _context = context;
        _shell = shell;
        Sync = new SyncSettingsViewModel(context.Services, context.SettingsChanged);
        PaymentMethods = new PaymentMethodsViewModel(context);
    }

    public override string Title => "Settings";

    public SyncSettingsViewModel Sync { get; }
    public PaymentMethodsViewModel PaymentMethods { get; }

    [ObservableProperty]
    public partial string ReportsFolder { get; set; } = "";

    [ObservableProperty]
    public partial string? ReportsFolderMessage { get; private set; }

    public string Version => "Version " + AppInfo.Version;

    public UpdateViewModel Updates => _shell.Updates;

    public string DataFolder => _context.Services.Paths.Root;

    public override void Reload()
    {
        // Typed but unsaved sync settings survive moving to another page and back.
        if (!Sync.HasUnsavedChanges)
        {
            Sync.Load();
        }
        PaymentMethods.Reload();
        ReportsFolder = _context.Services.ReportsFolder;
        ReportsFolderMessage = null;
    }

    [RelayCommand]
    private void ChangeReportsFolder()
    {
        if (_context.Services.Platform.PickFolder("Choose where to save reports", ReportsFolder) is { } folder)
        {
            ReportsFolder = folder;
            SaveReportsFolder();
        }
    }

    [RelayCommand]
    private void SaveReportsFolder()
    {
        var folder = ReportsFolder.Trim();
        if (folder.Length == 0 || !Path.IsPathFullyQualified(folder))
        {
            ReportsFolderMessage = "Please enter a full folder path, such as C:\\Users\\You\\Documents\\Reports.";
            return;
        }
        try
        {
            _context.Services.Settings.Update(s => s.ReportsFolder = folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _context.Services.NotifyFailure("Couldn't save the setting", FailureText.ForFile(ex, "the settings file")!, ex, "Saving the reports folder");
            return;
        }
        ReportsFolder = folder;
        ReportsFolderMessage = "Saved.";
    }

    [RelayCommand]
    private void OpenDataFolder() => _context.Services.TryShell(() => _context.Services.Platform.OpenFolder(DataFolder), "Opening the data folder");

    [RelayCommand]
    private void ReportProblem()
    {
        _context.Services.Trail.Action("Report a problem");
        _context.Services.Dialogs.ShowDialog(ErrorReportViewModel.ProblemReport(_context.Services));
    }

    [RelayCommand]
    private Task ImportDataAsync() => _shell.RunImportWizardAsync();
}
