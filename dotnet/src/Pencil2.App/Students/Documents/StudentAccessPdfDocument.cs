using Pencil2.App.Common.Documents;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Students.Documents;

internal sealed class StudentAccessPdfDocument(StudentAccessReport report, PdfDocumentMetadata metadata) : IDocument
{
    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        PdfDocumentTheme.PortraitPage(page, metadata);
        page.Content().Element(report.Cards ? ComposeCards : ComposeList);
    });

    internal static IContainer Cell(IContainer container) => PdfDocumentTheme.TableCell(container).AlignMiddle();

    private void ComposeList(IContainer container) => container.Table(table =>
    {
        table.ColumnsDefinition(columns =>
        {
            foreach (int index in report.ListColumns)
            {
                switch (index)
                {
                    case 0: columns.ConstantColumn(27); break;
                    case 1: columns.ConstantColumn(61); break;
                    case 5: columns.ConstantColumn(35); break;
                    case 6: columns.ConstantColumn(58); break;
                    case 7: columns.ConstantColumn(61); break;
                    case 8: columns.ConstantColumn(112); break;
                    case 9: columns.ConstantColumn(66); break;
                    default: columns.RelativeColumn(); break;
                }
            }
        });
        table.Header(header =>
        {
            foreach (int index in report.ListColumns)
            {
                header.Cell().Element(PdfDocumentTheme.TableHeader).AlignCenter().Text(StudentAccessReport.Headers[index]);
            }
        });
        foreach (string[] row in report.Values)
        {
            foreach (int index in report.ListColumns)
            {
                IContainer cell = table.Cell().Element(Cell);
                if (index is 0 or 1 or 6 or 7 or 8 or 9)
                {
                    cell = cell.ContentFromLeftToRight().AlignCenter();
                }
                cell.Text(row[index]).FontSize(8.5f);
            }
        }
    });

    private void ComposeCards(IContainer container) => container.Column(column =>
    {
        foreach (string[][] pair in report.Values.Chunk(2))
        {
            column.Item().ShowEntire().PaddingBottom(8).Row(row =>
            {
                row.Spacing(8);
                foreach (string[] student in pair)
                {
                    row.RelativeItem().Border(0.75f).BorderColor(Colors.Grey.Darken1).Padding(8).Column(card =>
                    {
                        card.Spacing(3);
                        card.Item().Row(heading =>
                        {
                            heading.Spacing(6);
                            heading.RelativeItem().Column(name =>
                            {
                                name.Item().Text(student[4]).FontSize(11).Bold();
                                name.Item().Text($"{student[0]}   |   {student[7]}").FontSize(8);
                            });
                            if (report.PhotoFor(student) is { } photo)
                            {
                                heading.ConstantItem(36).Height(41).Image(photo).FitArea();
                            }
                        });
                        card.Item().ContentFromLeftToRight().AlignCenter().Text(StudentAccessReport.Portal).FontSize(8);
                        card.Item().Row(field =>
                        {
                            field.ConstantItem(65).Text("اسم المستخدم");
                            field.RelativeItem().ContentFromLeftToRight().Text(student[8]).Bold();
                        });
                        card.Item().Row(field =>
                        {
                            field.ConstantItem(65).Text("كلمة المرور");
                            field.RelativeItem().ContentFromLeftToRight().Text(student[9]).Bold();
                        });
                    });
                }
                if (pair.Length == 1)
                {
                    row.RelativeItem();
                }
            });
        }
    });
}
