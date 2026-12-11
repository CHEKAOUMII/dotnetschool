using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Colors = QuestPDF.Helpers.Colors;

namespace Pencil2.App.Staff;

internal sealed class StaffMinutesDocument(
    StaffMinutesStaffDocument content, DocumentBrandingSnapshot branding) : IDocument
{
    private readonly StaffMinutesRosterDetails _roster = content.Roster;
    private string School => $"المؤسسة: {StaffFlowDocumentHelper.PlaceholderOrTrim(branding.SchoolName)}";

    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        page.Size(PageSizes.A4.Landscape());
        page.Margin(12, Unit.Millimetre);
        page.PageColor(Colors.White);
        page.ContentFromRightToLeft();
        page.DefaultTextStyle(style => style.FontFamily(PdfDocumentTheme.ArabicFontFamily)
            .FontSize(10).FontColor(Colors.Black));

        page.Header().PaddingBottom(10).Column(header =>
        {
            if (branding.HasLetterheadLogos)
            {
                header.Item().ShowOnce().PaddingBottom(8).Element(letterhead =>
                    PdfDocumentTheme.ComposeLetterhead(letterhead, branding, content.SchoolYear));
            }
            header.Item().AlignCenter().MaxWidth(700).CornerRadius(12).Border(0.8f).BorderColor(Colors.Grey.Darken1)
                .PaddingHorizontal(22).PaddingVertical(4)
                .Text($"{content.Heading} {content.SchoolYear}").AlignCenter().FontSize(16).Bold();
            header.Item().PaddingTop(7).Text(School).FontSize(12).Bold();
        });

        page.Content().Table(table =>
        {
            table.ColumnsDefinition(columns =>
            {
                columns.RelativeColumn(0.48f);
                foreach (StaffMinutesColumn column in _roster.Columns)
                {
                    columns.RelativeColumn(Width(column));
                }
            });
            table.Header(header =>
            {
                foreach (string label in content.Headers)
                {
                    header.Cell().Background(Colors.Grey.Lighten2).Element(Cell).MinHeight(31)
                        .AlignMiddle().Text(label).AlignCenter().Bold();
                }
            });
            foreach (string[] row in content.Rows)
            {
                for (int index = 0; index < row.Length; index++)
                {
                    string value = row[index];
                    IContainer cell = table.Cell().Element(Cell).MinHeight(30).AlignMiddle();
                    if (IsLeftToRightCell(index, value))
                    {
                        cell = cell.ContentFromLeftToRight();
                    }
                    cell.Text(value).AlignCenter();
                }
            }
        });

        page.Footer().PaddingTop(9).Column(footer =>
        {
            footer.Item().Row(row =>
            {
                row.RelativeItem().Row(date =>
                {
                    date.Spacing(5);
                    date.AutoItem().Text(StaffMinutesStaffDocument.DateLabel).Bold();
                    date.AutoItem().ContentFromLeftToRight().Text(_roster.DateText);
                });
                row.RelativeItem().AlignCenter().Text(content.Signatures[0]).Bold();
            });
            footer.Item().PaddingTop(13).AlignCenter().ContentFromLeftToRight().Text(pageNumber =>
            {
                pageNumber.CurrentPageNumber();
                pageNumber.Span(" / ");
                pageNumber.TotalPages();
            });
        });
    });

    public FlowDocument BuildPrintDocument()
    {
        FlowDocument document = StaffFlowDocumentHelper.CreateDocument(FlowDirection.RightToLeft, 13, pagePadding: 28);
        if (branding.HasLetterheadLogos)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(document, branding, documentSchoolYear: content.SchoolYear);
        }
        document.Blocks.Add(new Paragraph(new Run(content.Heading))
        {
            TextAlignment = TextAlignment.Center, FontSize = 21, FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 9),
            Inlines = { new Run(" "), StaffFlowDocumentHelper.LeftToRight(content.SchoolYear) },
        });
        document.Blocks.Add(new Paragraph(new Run(School))
        {
            FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 5), KeepWithNext = true,
        });
        Table table = StaffFlowDocumentHelper.CreateStarTable(
            [0.48, .. _roster.Columns.Select(column => (double)Width(column))]);
        var cellPadding = new Thickness(4, 7, 4, 7);
        TableRowGroup rows = table.RowGroups[0];
        rows.Rows.Add(StaffFlowDocumentHelper.CreateHeaderRow(content.Headers, cellPadding, 0.45, TextAlignment.Center));
        foreach (string[] row in content.Rows)
        {
            IEnumerable<Inline> cells = row.Select((text, index) =>
                IsLeftToRightCell(index, text) ? (Inline)StaffFlowDocumentHelper.LeftToRight(text) : new Run(text));
            rows.Rows.Add(StaffFlowDocumentHelper.CreateDataRow(cells, cellPadding, 0.45, TextAlignment.Center));
        }
        document.Blocks.Add(table);
        document.Blocks.Add(new Paragraph(new Run(StaffMinutesStaffDocument.DateLabel))
        {
            Inlines = { new Run(" "), StaffFlowDocumentHelper.LeftToRight(_roster.DateText) },
            Margin = new Thickness(0, 12, 0, 0),
            KeepWithNext = true,
        });
        document.Blocks.Add(new Paragraph(new Run(content.Signatures[0]))
        {
            TextAlignment = TextAlignment.Right, FontWeight = FontWeights.Bold, Margin = new Thickness(0),
        });
        return document;
    }

    private bool IsLeftToRightCell(int index, string text) =>
        index == 0
        || _roster.Columns[index - 1] is StaffMinutesColumn.Ppr or StaffMinutesColumn.Cin or StaffMinutesColumn.Phone
        || (!text.Any(IsArabicLetter)
            && text.FirstOrDefault(char.IsLetter) is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '\u00C0' and <= '\u024F');

    private static bool IsArabicLetter(char ch) =>
        ch is (>= '\u0600' and <= '\u06FF') or (>= '\u0750' and <= '\u077F') or (>= '\u08A0' and <= '\u08FF');

    private static IContainer Cell(IContainer cell) =>
        cell.Border(0.45f).BorderColor(Colors.Grey.Darken2).PaddingHorizontal(4).PaddingVertical(2);

    private static float Width(StaffMinutesColumn column) => column switch
    {
        StaffMinutesColumn.Name => 1.65f,
        StaffMinutesColumn.Ppr or StaffMinutesColumn.Cin => 1.08f,
        StaffMinutesColumn.Specialty or StaffMinutesColumn.Function => 1.25f,
        StaffMinutesColumn.Address => 2.55f,
        StaffMinutesColumn.Phone => 1.25f,
        StaffMinutesColumn.Signature => 1.38f,
        StaffMinutesColumn.Notes => 1.65f,
        _ => 1,
    };
}
