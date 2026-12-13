using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace Ledger.Core.Reports;

/// <summary>Writes a Profit &amp; Loss to a US Letter portrait PDF.</summary>
public static class ProfitAndLossPdf
{
    private const string FontName = "Arial";
    private static readonly Color RuleColor = Colors.Black;
    private static readonly Lock FontSetupLock = new();
    private static bool _fontsConfigured;

    public static void Write(ProfitAndLoss report, string path)
    {
        EnsureWindowsFonts();
        var renderer = new PdfDocumentRenderer { Document = BuildDocument(report) };
        renderer.RenderDocument();
        renderer.PdfDocument.Save(path);
    }

    // PDFsharp allows this global to be touched (even read) only once per process, so track it ourselves.
    private static void EnsureWindowsFonts()
    {
        lock (FontSetupLock)
        {
            if (_fontsConfigured)
            {
                return;
            }
            GlobalFontSettings.UseWindowsFontsUnderWindows = true;
            _fontsConfigured = true;
        }
    }

    private static Document BuildDocument(ProfitAndLoss report)
    {
        var document = new Document();
        document.Info.Title = $"{report.CompanyName} - Profit & Loss";
        document.Info.Author = "Simple Ledger";

        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = FontName;
        normal.Font.Size = 9.5;

        var section = document.AddSection();
        var setup = section.PageSetup;
        setup.PageFormat = PageFormat.Letter;
        setup.Orientation = Orientation.Portrait;
        setup.PageWidth = Unit.FromInch(8.5);
        setup.PageHeight = Unit.FromInch(11);
        setup.TopMargin = Unit.FromInch(0.75);
        setup.BottomMargin = Unit.FromInch(0.75);
        setup.LeftMargin = Unit.FromInch(1);
        setup.RightMargin = Unit.FromInch(1);
        setup.FooterDistance = Unit.FromInch(0.4);

        AddTitle(section, report);
        AddFooter(section);
        AddTable(section, report);
        return document;
    }

    private static void AddTitle(Section section, ProfitAndLoss report)
    {
        var company = section.AddParagraph(report.CompanyName);
        company.Format.Alignment = ParagraphAlignment.Center;
        company.Format.Font.Size = 14;
        company.Format.Font.Bold = true;

        var title = section.AddParagraph("Profit & Loss");
        title.Format.Alignment = ParagraphAlignment.Center;
        title.Format.Font.Size = 13;
        title.Format.Font.Bold = true;
        title.Format.SpaceBefore = Unit.FromPoint(2);

        var period = section.AddParagraph(report.PeriodText);
        period.Format.Alignment = ParagraphAlignment.Center;
        period.Format.Font.Size = 10;
        period.Format.SpaceBefore = Unit.FromPoint(2);

        if (report.ClassName is { Length: > 0 } className)
        {
            var filter = section.AddParagraph($"Class: {className}");
            filter.Format.Alignment = ParagraphAlignment.Center;
            filter.Format.Font.Size = 10;
        }

        var gap = section.AddParagraph();
        gap.Format.SpaceAfter = Unit.FromPoint(10);
    }

    private static void AddFooter(Section section)
    {
        var footer = section.Footers.Primary;
        var table = footer.AddTable();
        table.Borders.Top.Width = Unit.FromPoint(0.5);
        table.Borders.Top.Color = Colors.Gray;
        table.AddColumn(Unit.FromInch(3.25));
        table.AddColumn(Unit.FromInch(3.25));
        var row = table.AddRow();
        row.TopPadding = Unit.FromPoint(4);

        var generated = row.Cells[0].AddParagraph($"Generated {DateTime.Now.ToString("MMMM d, yyyy h:mm tt", ReportText.Culture)}");
        generated.Format.Font.Size = 8;
        generated.Format.Font.Color = Colors.DimGray;

        var page = row.Cells[1].AddParagraph();
        page.Format.Alignment = ParagraphAlignment.Right;
        page.Format.Font.Size = 8;
        page.Format.Font.Color = Colors.DimGray;
        page.AddText("Page ");
        page.AddPageField();
        page.AddText(" of ");
        page.AddNumPagesField();
    }

    private static void AddTable(Section section, ProfitAndLoss report)
    {
        var table = section.AddTable();
        table.Borders.Width = 0;
        table.LeftPadding = 0;
        table.RightPadding = 0;
        table.AddColumn(Unit.FromInch(5.0));
        var amountColumn = table.AddColumn(Unit.FromInch(1.5));
        amountColumn.Format.Alignment = ParagraphAlignment.Right;

        var header = table.AddRow();
        header.HeadingFormat = true;
        header.Format.Font.Bold = true;
        header.BottomPadding = Unit.FromPoint(3);
        header.Borders.Bottom.Width = Unit.FromPoint(0.75);
        header.Borders.Bottom.Color = RuleColor;
        header.Cells[1].AddParagraph("Amount");

        var rows = report.Rows;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Kind == PnlRowKind.SectionHeader && i > 0)
            {
                table.AddRow().Height = Unit.FromPoint(6);
            }
            var next = i + 1 < rows.Count ? rows[i + 1] : null;
            AddRow(table, rows[i], keepWithNext: rows[i].Kind is PnlRowKind.SectionHeader or PnlRowKind.NetIncome || IsTotal(next));
        }
    }

    private static bool IsTotal(PnlRow? row) =>
        row?.Kind is PnlRowKind.Subtotal or PnlRowKind.SectionTotal or PnlRowKind.GrandTotal or PnlRowKind.NetIncome;

    /// <param name="keepWithNext">Keeps a total on the same page as the rows above it, so no total is ever stranded alone.</param>
    private static void AddRow(Table table, PnlRow line, bool keepWithNext)
    {
        var row = table.AddRow();
        row.TopPadding = Unit.FromPoint(1.5);
        row.BottomPadding = Unit.FromPoint(1.5);
        row.KeepWith = keepWithNext ? 1 : 0;

        var label = row.Cells[0].AddParagraph(line.Label);
        label.Format.LeftIndent = Unit.FromPoint(14 * line.Indent);

        if (line.Amount is { } amount)
        {
            row.Cells[1].AddParagraph(ReportText.Amount(amount));
        }

        var isTotal = IsTotal(line);
        if (line.Kind == PnlRowKind.SectionHeader || isTotal)
        {
            row.Format.Font.Bold = true;
        }
        if (isTotal)
        {
            // The rule sits above the amount only, the way accountants draw a column total.
            row.Cells[1].Borders.Top.Width = Unit.FromPoint(0.75);
            row.Cells[1].Borders.Top.Color = RuleColor;
        }
        if (line.Kind is PnlRowKind.GrandTotal or PnlRowKind.NetIncome)
        {
            row.TopPadding = Unit.FromPoint(4);
        }
        if (line.Kind == PnlRowKind.NetIncome)
        {
            // MigraDoc has no double border, so the double rule is two thin rules around a 2pt spacer row.
            row.Cells[1].Borders.Bottom.Width = Unit.FromPoint(0.75);
            row.Cells[1].Borders.Bottom.Color = RuleColor;
            var spacer = table.AddRow();
            spacer.Height = Unit.FromPoint(2);
            spacer.HeightRule = RowHeightRule.Exactly;
            spacer.TopPadding = 0;
            spacer.BottomPadding = 0;
            spacer.Cells[1].Borders.Bottom.Width = Unit.FromPoint(0.75);
            spacer.Cells[1].Borders.Bottom.Color = RuleColor;
        }
    }
}
