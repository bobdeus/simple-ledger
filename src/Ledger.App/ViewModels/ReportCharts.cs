using LiveChartsCore;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Ledger.Core.Reports;
using SkiaSharp;

namespace Ledger.App.ViewModels;

/// <summary>Builds the three report charts. Kept apart from the view model so the numbers and the drawing stay separate.</summary>
internal static class ReportCharts
{
    private static readonly SKColor Income = SKColor.Parse("#15803D");
    private static readonly SKColor Expense = SKColor.Parse("#C2410C");
    private static readonly SKColor Category = SKColor.Parse("#0E7490");
    private static readonly SKColor Loss = SKColor.Parse("#B91C1C");
    private static readonly SKColor Text = SKColor.Parse("#333333");
    private static readonly SKColor Grid = SKColor.Parse("#E2E5EA");

    public static (ISeries[], Axis[], Axis[]) Monthly(IReadOnlyList<MonthlyTotal> months)
    {
        var longRange = months.Count > 13;
        var labels = months.Select(m => new DateTime(m.Year, m.Month, 1).ToString(longRange ? "MMM yy" : "MMM", Formatting.Culture)).ToArray();
        ISeries[] series =
        [
            new ColumnSeries<double>
            {
                Name = "Money in",
                Values = months.Select(m => (double)m.Income).ToArray(),
                Fill = new SolidColorPaint(Income),
                MaxBarWidth = 28,
            },
            new ColumnSeries<double>
            {
                Name = "Money out",
                Values = months.Select(m => (double)m.Expenses).ToArray(),
                Fill = new SolidColorPaint(Expense),
                MaxBarWidth = 28,
            },
        ];
        return (series, [CategoryAxis(labels)], [MoneyAxis()]);
    }

    public static (ISeries[], Axis[], Axis[]) Expenses(IReadOnlyList<AccountTotal> totals)
    {
        // Row charts draw the first value at the bottom; reverse so the largest is on top.
        var ordered = totals.Reverse().ToList();
        ISeries[] series =
        [
            new RowSeries<double>
            {
                Name = "Spent",
                Values = ordered.Select(t => (double)t.Amount).ToArray(),
                Fill = new SolidColorPaint(Category),
                MaxBarWidth = 26,
                DataLabelsPaint = new SolidColorPaint(Text),
                DataLabelsSize = 14,
                DataLabelsPosition = DataLabelsPosition.End,
                DataLabelsFormatter = p => Money(p.Coordinate.PrimaryValue),
            },
        ];
        // Headroom on the right so the largest bar's label isn't cut off.
        var max = ordered.Count == 0 ? 0 : (double)ordered.Max(t => t.Amount);
        return (series, [MoneyAxis(0, max * 1.15)], [CategoryAxis(ordered.Select(t => t.Name).ToArray())]);
    }

    public static (ISeries[], Axis[], Axis[]) ByClass(IReadOnlyList<ClassNet> classes)
    {
        var ordered = classes.OrderBy(c => c.Net).ToList();
        var made = new SolidColorPaint(Income);
        var lost = new SolidColorPaint(Loss);
        var bars = new RowSeries<double>
        {
            Name = "Net income",
            Values = ordered.Select(c => (double)c.Net).ToArray(),
            Fill = made,
            MaxBarWidth = 22,
            DataLabelsPaint = new SolidColorPaint(Text),
            DataLabelsSize = 14,
            DataLabelsPosition = DataLabelsPosition.End,
            DataLabelsFormatter = p => Money(p.Coordinate.PrimaryValue),
        };
        // One series, coloured per bar: green for a class that made money, red for one that lost it.
        bars.PointMeasured += point =>
        {
            if (point.Visual is not null)
            {
                point.Visual.Fill = point.Coordinate.PrimaryValue < 0 ? lost : made;
            }
        };
        var max = ordered.Count == 0 ? 0 : Math.Max(0, (double)ordered.Max(c => c.Net));
        var min = ordered.Count == 0 ? 0 : Math.Min(0, (double)ordered.Min(c => c.Net));
        // Headroom on both sides for the labels drawn past the ends of the bars.
        return ([bars], [MoneyAxis(min * 1.3, max * 1.2)], [CategoryAxis(ordered.Select(c => c.Name).ToArray())]);
    }

    private static Axis CategoryAxis(string[] labels) => new()
    {
        Labels = labels,
        TextSize = 14,
        LabelsPaint = new SolidColorPaint(Text),
        MinStep = 1,
        ForceStepToMin = true,
        SeparatorsPaint = null,
    };

    private static Axis MoneyAxis(double? min = null, double? max = null) => new()
    {
        MinLimit = min,
        MaxLimit = max is > 0 ? max : null,
        Labeler = Money,
        TextSize = 14,
        LabelsPaint = new SolidColorPaint(Text),
        SeparatorsPaint = new SolidColorPaint(Grid),
    };

    private static string Money(double value) =>
        Math.Abs(value) >= 10_000
            ? (value / 1000).ToString("$#,##0K;-$#,##0K", Formatting.Culture)
            : value.ToString("$#,##0;-$#,##0", Formatting.Culture);
}
