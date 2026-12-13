using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ledger.Core;
using Ledger.Core.Import;

namespace Ledger.App.ViewModels;

public sealed record CountRow(string Label, string Count);

public sealed record MismatchRow(string AccountName, string ExportBalance, string OurBalance);

/// <summary>"Bring in data from QuickBooks": choose the folder, check what will come in, then see the result.</summary>
public sealed partial class ImportWizardViewModel(AppServices services) : DialogViewModel
{
    private static readonly string[] HeaderFiles =
        ["Account", "Class", "Customer", "Vendor", "Employee", "OtherName", "PaymentMethod", "Check", "CreditCardCharge", "CreditCardCredit", "Deposit"];

    private readonly ExportImporter _importer = new(services.Store);

    public override string Title => "Bring in data from QuickBooks";
    public override string WindowAutomationId => "ImportWizardWindow";
    public override double DialogWidth => 760;
    public override double? DialogHeight => 680;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep1), nameof(IsStep2), nameof(IsStep3), nameof(StepText))]
    public partial int Step { get; private set; } = 1;

    public bool IsStep1 => Step == 1;
    public bool IsStep2 => Step == 2;
    public bool IsStep3 => Step == 3;
    public string StepText => $"Step {Step} of 3";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial string FolderPath { get; set; } = "";

    [ObservableProperty]
    public partial string? FolderHint { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand))]
    public partial bool IsFolderValid { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportCommand))]
    public partial string CompanyName { get; set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<CountRow> PreviewCounts { get; private set; } = [];

    [ObservableProperty]
    public partial string? IgnoredText { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<CountRow> ResultCounts { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<string> Warnings { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<MismatchRow> Mismatches { get; private set; } = [];

    [ObservableProperty]
    public partial string? ResultHeadline { get; private set; }

    [ObservableProperty]
    public partial bool AllMatch { get; private set; }

    public ImportResult? Result { get; private set; }
    public string? ImportedCompanyId { get; private set; }

    partial void OnFolderPathChanged(string value)
    {
        var folder = value.Trim().Trim('"');
        if (folder.Length == 0)
        {
            IsFolderValid = false;
            FolderHint = null;
        }
        else if (!Directory.Exists(folder))
        {
            IsFolderValid = false;
            FolderHint = "That folder can't be found. Please check the spelling, or use Browse.";
        }
        else if (!File.Exists(Path.Combine(folder, "Account.csv")))
        {
            IsFolderValid = false;
            FolderHint = "That folder doesn't have the QuickBooks files in it. Look for the folder that has Account.csv inside.";
        }
        else
        {
            IsFolderValid = true;
            FolderHint = "Found the QuickBooks files.";
        }
    }

    [RelayCommand]
    private void Browse()
    {
        if (services.Platform.PickFolder("Choose the folder with the QuickBooks export", IsFolderValid ? FolderPath : null) is { } folder)
        {
            FolderPath = folder;
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        ErrorText = null;
        var folder = FolderPath.Trim().Trim('"');
        var preview = await RunAsync("Reading the files…", "Import: reading the files", () => _importer.Preview(folder));
        if (preview is null)
        {
            return;
        }
        CompanyName = preview.CompanyName ?? "";
        var counts = preview.Files.ToDictionary(f => Path.GetFileNameWithoutExtension(f.FileName), StringComparer.OrdinalIgnoreCase);
        PreviewCounts = HeaderFiles
            .Where(counts.ContainsKey)
            .Select(f => new CountRow(Capitalize(counts[f].Description), counts[f].Records.ToString("N0")))
            .ToList();
        IgnoredText = preview.IgnoredFiles.Count == 0 ? null : $"Not needed, so left out: {string.Join(", ", preview.IgnoredFiles)}";
        Step = 2;
    }

    private bool CanGoNext() => IsFolderValid;

    [RelayCommand]
    private void Back()
    {
        ErrorText = null;
        Step = 1;
    }

    [RelayCommand(CanExecute = nameof(CanImport))]
    private async Task ImportAsync()
    {
        ErrorText = null;
        if (string.IsNullOrWhiteSpace(CompanyName))
        {
            ErrorText = "Please enter a name for the company.";
            return;
        }
        var folder = FolderPath.Trim().Trim('"');
        var name = CompanyName.Trim();
        // A name she has to change is a plain message, not a failure to report.
        try
        {
            services.Store.CheckNewName(name);
        }
        catch (ValidationException ex)
        {
            ErrorText = ex.Message;
            return;
        }
        var outcome = await RunAsync("Bringing in your data. This can take a minute…", "Import: bringing in the data", () => _importer.Import(folder, name));
        if (outcome is null)
        {
            return;
        }
        services.Trail.Action("Import finished");
        ImportedCompanyId = outcome.Ledger.Id;
        ShowResult(outcome.Result);
        Step = 3;
    }

    private bool CanImport() => !string.IsNullOrWhiteSpace(CompanyName);

    [RelayCommand]
    private void OpenCompany() => Close(true);

    public override bool ConfirmClose() =>
        Step != 2 || services.Confirm("Stop bringing in data?", "Nothing has been brought in yet. Close anyway?", "Close", "Keep going");

    private void ShowResult(ImportResult result)
    {
        Result = result;
        var c = result.Counts;
        ResultCounts = new List<CountRow>
            {
                new("Accounts", c.Accounts.ToString("N0")),
                new("Classes", c.Classes.ToString("N0")),
                new("Customers", c.Customers.ToString("N0")),
                new("Vendors", c.Vendors.ToString("N0")),
                new("Employees", c.Employees.ToString("N0")),
                new("Other names", c.OtherNames.ToString("N0")),
                new("Names added from transactions", c.AutoCreatedNames.ToString("N0")),
                new("Payment methods", c.PaymentMethods.ToString("N0")),
                new("Checks", c.Checks.ToString("N0")),
                new("Card charges", c.CardCharges.ToString("N0")),
                new("Card refunds", c.CardCredits.ToString("N0")),
                new("Deposits", c.Deposits.ToString("N0")),
            }
            .Where(r => r.Count != "0" || r.Label is "Accounts" or "Checks" or "Deposits")
            .ToList();
        Warnings = result.Warnings;
        Mismatches = result.Reconciliation.Where(r => !r.Matches)
            .Select(r => new MismatchRow(r.AccountName, Formatting.Money(r.ExportBalance), Formatting.Money(r.OurBalance)))
            .ToList();
        AllMatch = result.AllBalancesMatch;
        var total = result.Reconciliation.Count;
        ResultHeadline = AllMatch
            ? $"Everything matches QuickBooks ({total} of {total} account balances)"
            : $"Some balances don't match QuickBooks ({total - Mismatches.Count} of {total} match)";
    }

    /// <summary>
    /// Runs an import step off the UI thread. The files' own problems (in the importer's words) and disk problems (in plain
    /// words) are shown in the banner with "Email this report"; anything else goes to the unexpected-error dialog. A failed
    /// import never leaves a company behind.
    /// </summary>
    private async Task<T?> RunAsync<T>(string busyText, string step, Func<T> work) where T : class
    {
        BusyText = busyText;
        IsBusy = true;
        services.Trail.Action(step);
        try
        {
            return await Task.Run(work);
        }
        catch (ValidationException ex)
        {
            ShowFailure(services.Failure("Import failed", ex.Message, ex, step));
            return null;
        }
        catch (Exception ex) when (FailureText.IsFileProblem(ex))
        {
            ShowFailure(services.Failure("Import failed", $"{FailureText.ForCompanyFile(ex)} No company was created.", ex, step));
            return null;
        }
        catch (Exception ex)
        {
            ErrorText = "Something went wrong while bringing in the data, so no company was created.";
            services.ReportUnexpected(ex, step);
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpper(text[0]) + text[1..];
}
