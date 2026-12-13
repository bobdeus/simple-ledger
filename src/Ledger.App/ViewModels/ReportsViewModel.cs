using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using Ledger.Core;
using Ledger.Core.Reports;

namespace Ledger.App.ViewModels;

/// <summary>One line of the on-screen Profit &amp; Loss, carrying the same emphasis as the PDF.</summary>
public sealed record PnlLine(string Label, string AmountText, int Indent, PnlRowKind Kind)
{
    public bool IsSectionHeader => Kind == PnlRowKind.SectionHeader;
    public bool IsTotal => Kind is PnlRowKind.Subtotal or PnlRowKind.SectionTotal or PnlRowKind.GrandTotal or PnlRowKind.NetIncome;
    public bool IsBold => IsSectionHeader || IsTotal;
    public bool IsNetIncome => Kind == PnlRowKind.NetIncome;
    public bool StartsSection => IsSectionHeader;
}

public sealed partial class ReportsViewModel : PageViewModel
{
    private const int TopCategories = 8;

    private readonly CompanyContext _context;
    private bool _initialized;
    private bool _suspend;

    public ReportsViewModel(CompanyContext context)
    {
        _context = context;
        PeriodOptions = Periods.Options(includeQuarter: true);
        SelectedPeriod = PeriodOptions.First(p => p.Kind == PeriodKind.ThisYear);
    }

    public override string Title => "Reports";

    public IReadOnlyList<PeriodOption> PeriodOptions { get; }

    [ObservableProperty]
    public partial IReadOnlyList<Option<long?>> ClassOptions { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomPeriod))]
    public partial PeriodOption SelectedPeriod { get; set; }

    [ObservableProperty]
    public partial DateTime? CustomFrom { get; set; }

    [ObservableProperty]
    public partial DateTime? CustomTo { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowClassChart))]
    public partial Option<long?>? SelectedClass { get; set; }

    public bool IsCustomPeriod => SelectedPeriod.Kind == PeriodKind.Custom;
    public bool ShowClassChart => SelectedClass?.Value is null && ClassNets.Count > 0;

    [ObservableProperty]
    public partial ProfitAndLoss? Report { get; private set; }

    [ObservableProperty]
    public partial string IncomeText { get; private set; } = "";

    [ObservableProperty]
    public partial string ExpensesText { get; private set; } = "";

    [ObservableProperty]
    public partial string NetIncomeText { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsNetPositive { get; private set; }

    [ObservableProperty]
    public partial string PeriodText { get; private set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<PnlLine> Lines { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<MonthlyTotal> Monthly { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<AccountTotal> WhereTheMoneyWent { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowClassChart))]
    public partial IReadOnlyList<ClassNet> ClassNets { get; private set; } = [];

    [ObservableProperty]
    public partial ISeries[] MonthlySeries { get; private set; } = [];

    [ObservableProperty]
    public partial Axis[] MonthlyXAxes { get; private set; } = [];

    [ObservableProperty]
    public partial Axis[] MonthlyYAxes { get; private set; } = [];

    [ObservableProperty]
    public partial ISeries[] ExpenseSeries { get; private set; } = [];

    [ObservableProperty]
    public partial Axis[] ExpenseXAxes { get; private set; } = [];

    [ObservableProperty]
    public partial Axis[] ExpenseYAxes { get; private set; } = [];

    [ObservableProperty]
    public partial ISeries[] ClassSeries { get; private set; } = [];

    [ObservableProperty]
    public partial Axis[] ClassXAxes { get; private set; } = [];

    [ObservableProperty]
    public partial Axis[] ClassYAxes { get; private set; } = [];

    [ObservableProperty]
    public partial bool HasActivity { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SavePdfCommand))]
    public partial bool IsSaving { get; private set; }

    [ObservableProperty]
    public partial string? SavedFileName { get; private set; }

    [ObservableProperty]
    public partial string? SavedPath { get; private set; }

    /// <summary>Set with <see cref="SaveError"/> when saving the PDF failed, offering "Email this report".</summary>
    [ObservableProperty]
    public partial FailureReport? SaveFailure { get; private set; }

    /// <summary>Set when a chart couldn't be built; that chart is left empty and the rest of the page still works.</summary>
    [ObservableProperty]
    public partial FailureReport? ChartFailure { get; private set; }

    [ObservableProperty]
    public partial string? SaveError { get; private set; }

    public (DateOnly? From, DateOnly? To) Range =>
        Periods.Resolve(SelectedPeriod.Kind, DateOnly.FromDateTime(DateTime.Today), Periods.ToDateOnly(CustomFrom), Periods.ToDateOnly(CustomTo));

    public override void Reload()
    {
        _suspend = true;
        if (!_initialized)
        {
            _initialized = true;
            ChooseDefaultPeriod();
        }
        var classId = SelectedClass?.Value;
        ClassOptions = [new("All classes", null), .. _context.Ledger.Classes.List(includeInactive: true).Select(c => new Option<long?>(c.FullName, c.Id))];
        SelectedClass = ClassOptions.FirstOrDefault(o => o.Value == classId) ?? ClassOptions[0];
        _suspend = false;
        Run();
    }

    partial void OnSelectedPeriodChanged(PeriodOption value) => Changed();
    partial void OnCustomFromChanged(DateTime? value) => Changed();
    partial void OnCustomToChanged(DateTime? value) => Changed();
    partial void OnSelectedClassChanged(Option<long?>? value) => Changed();

    /// <summary>Runs every report for the current period and class.</summary>
    public void Run()
    {
        var reports = _context.Ledger.Reports;
        var (from, to) = Range;
        var classId = SelectedClass?.Value;

        var pnl = reports.GetProfitAndLoss(from, to, classId);
        Report = pnl;
        IncomeText = Formatting.Money(pnl.TotalIncome);
        ExpensesText = Formatting.Money(pnl.TotalExpenses);
        NetIncomeText = Formatting.Money(pnl.NetIncome);
        IsNetPositive = pnl.NetIncome >= 0;
        PeriodText = pnl.ClassName is { } name ? $"{pnl.PeriodText} · {name}" : pnl.PeriodText;
        Lines = pnl.Rows.Select(r => new PnlLine(r.Label, r.Amount is { } a ? ReportText.Amount(a) : "", r.Indent, r.Kind)).ToList();
        HasActivity = pnl.TotalIncome != 0 || pnl.TotalExpenses != 0;

        Monthly = reports.GetMonthlyTotals(from, to, classId);
        WhereTheMoneyWent = TopExpenses(reports.GetExpensesByAccount(from, to, classId));
        ClassNets = classId is null ? reports.GetNetByClass(from, to) : [];

        ChartFailure = null;
        (MonthlySeries, MonthlyXAxes, MonthlyYAxes) = Chart("monthly", () => ReportCharts.Monthly(Monthly));
        (ExpenseSeries, ExpenseXAxes, ExpenseYAxes) = Chart("expenses", () => ReportCharts.Expenses(WhereTheMoneyWent));
        (ClassSeries, ClassXAxes, ClassYAxes) = Chart("class", () => ReportCharts.ByClass(ClassNets));
        SavedFileName = null;
        SavedPath = null;
        SaveError = null;
        SaveFailure = null;
    }

    /// <summary>Builds one chart; if that fails, the chart is left empty and a note with "Email this report" is shown instead.</summary>
    private (ISeries[], Axis[], Axis[]) Chart(string name, Func<(ISeries[], Axis[], Axis[])> build)
    {
        try
        {
            return build();
        }
        catch (Exception ex)
        {
            ChartFailure ??= _context.Services.Failure("A chart couldn't be drawn",
                "One of the charts couldn't be drawn. The totals and the statement on this page are still correct.", ex, $"Drawing the {name} chart");
            return ([], [], []);
        }
    }

    [RelayCommand(CanExecute = nameof(CanSavePdf))]
    private async Task SavePdfAsync()
    {
        if (Report is not { } report)
        {
            return;
        }
        IsSaving = true;
        SaveError = null;
        SaveFailure = null;
        _context.Services.Trail.Action("Saving the Profit and Loss as a PDF");
        try
        {
            var folder = _context.Services.ReportsFolder;
            var (from, to) = Range;
            var path = await Task.Run(() =>
            {
                Directory.CreateDirectory(folder);
                var target = UniquePath(folder, PdfFileName(report, from, to));
                ProfitAndLossPdf.Write(report, target);
                return target;
            });
            SavedPath = path;
            SavedFileName = Path.GetFileName(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveError = $"The PDF couldn't be saved. {FailureText.ForFile(ex, "the PDF")} You can choose a different reports folder in Settings.";
            SaveFailure = _context.Services.Failure("Couldn't save the PDF", SaveError, ex, "Saving the Profit and Loss as a PDF");
        }
        finally
        {
            IsSaving = false;
        }
    }

    private bool CanSavePdf() => !IsSaving;

    [RelayCommand]
    private void OpenSaved()
    {
        if (SavedPath is not null)
        {
            var path = SavedPath;
            _context.Services.TryShell(() => _context.Services.Platform.OpenFile(path), "Opening the saved PDF");
        }
    }

    [RelayCommand]
    private void ShowSavedInFolder()
    {
        if (SavedPath is not null)
        {
            var path = SavedPath;
            _context.Services.TryShell(() => _context.Services.Platform.ShowInFolder(path), "Showing the saved PDF");
        }
    }

    /// <summary>"Profit and Loss - Smith Family Rentals - 2025.pdf", with characters Windows forbids replaced.</summary>
    public static string PdfFileName(ProfitAndLoss report, DateOnly? from, DateOnly? to)
    {
        var name = $"Profit and Loss - {report.CompanyName} - {Periods.FileLabel(from, to)}";
        if (report.ClassName is { Length: > 0 } className)
        {
            name += $" - {className}";
        }
        var invalid = Path.GetInvalidFileNameChars();
        return string.Concat(name.Select(c => invalid.Contains(c) ? '-' : c)).Trim() + ".pdf";
    }

    /// <summary>Never overwrites: adds " (2)", " (3)"… when a file of that name exists.</summary>
    public static string UniquePath(string folder, string fileName)
    {
        var path = Path.Combine(folder, fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        for (var n = 2; File.Exists(path); n++)
        {
            path = Path.Combine(folder, $"{stem} ({n}).pdf");
        }
        return path;
    }

    private static List<AccountTotal> TopExpenses(IReadOnlyList<AccountTotal> totals)
    {
        var top = totals.Take(TopCategories).ToList();
        var rest = totals.Skip(TopCategories).Sum(t => t.Amount);
        if (rest != 0)
        {
            top.Add(new AccountTotal(0, "Everything else", rest));
        }
        return top;
    }

    private void Changed()
    {
        if (!_suspend && _initialized)
        {
            Run();
        }
    }

    /// <summary>This year, or the most recent year with data when this year has none yet.</summary>
    private void ChooseDefaultPeriod()
    {
        var range = _context.Ledger.Reports.GetDataDateRange();
        var thisYear = DateTime.Today.Year;
        if (range is null || range.Last.Year >= thisYear)
        {
            SelectedPeriod = PeriodOptions.First(p => p.Kind == PeriodKind.ThisYear);
        }
        else if (range.Last.Year == thisYear - 1)
        {
            SelectedPeriod = PeriodOptions.First(p => p.Kind == PeriodKind.LastYear);
        }
        else
        {
            CustomFrom = new DateTime(range.Last.Year, 1, 1);
            CustomTo = new DateTime(range.Last.Year, 12, 31);
            SelectedPeriod = PeriodOptions.First(p => p.Kind == PeriodKind.Custom);
        }
    }
}
