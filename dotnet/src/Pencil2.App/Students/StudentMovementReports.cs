using System.Printing;
using System.Windows;
using System.Windows.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Students;

public sealed class StudentMovementReports(IDocumentOutputService documents, ISchoolIdentityStore identity, TimeProvider clock)
{
    public async Task OutputAsync(
        string title, string year, string[] headers, string[][] rows, bool print, CancellationToken ct)
    {
        if (rows.Length == 0)
        {
            return;
        }
        var size = new PdfInputSize(rows.Length, rows.Sum(row => row.Sum(value => value.Length)));
        if (!print)
        {
            DocumentOutputService.CheckInputSize(size);
        }
        SchoolIdentity school = await identity.GetAsync(ct);
        var metadata = new PdfDocumentMetadata
        {
            Title = title, SchoolYear = year, Kind = "student-movements", Context = "", RowCount = rows.Length,
            CapturedAt = clock.GetLocalNow(), SuggestedFileName = title + ".pdf",
            Branding = DocumentBrandingSnapshot.FromIdentity(school, year),
        };
        ct.ThrowIfCancellationRequested();
        if (print)
        {
            await PrintAsync(metadata, headers, rows, ct).ConfigureAwait(true);
        }
        else
        {
            await documents.TryOpenPreviewAsync(new PdfPreviewRequest(metadata, new ReportPdf(metadata, headers, rows), size), ct);
        }
    }

    private static async Task PrintAsync(PdfDocumentMetadata metadata, string[] headers, string[][] rows, CancellationToken ct)
    {
        var document = new FlowDocument
        {
            FlowDirection = FlowDirection.RightToLeft, PagePadding = new Thickness(24), ColumnWidth = double.PositiveInfinity,
            FontFamily = FlowDocumentPrintHelper.ResolveDocumentFont(), FontSize = 11,
        };
        if (metadata.Branding is { } branding)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(document, branding);
        }
        document.Blocks.Add(new Paragraph(new Run(metadata.Title))
        {
            FontWeight = FontWeights.Bold, FontSize = 16, TextAlignment = TextAlignment.Center,
        });
        var table = new Table { CellSpacing = 2 };
        foreach (string _ in headers)
        {
            table.Columns.Add(new TableColumn());
        }
        var group = new TableRowGroup();
        table.RowGroups.Add(group);
        var heading = new TableRow { FontWeight = FontWeights.Bold };
        foreach (string value in headers)
        {
            heading.Cells.Add(new TableCell(new Paragraph(new Run(value))));
        }
        group.Rows.Add(heading);
        foreach (string[] values in rows)
        {
            var row = new TableRow();
            foreach (string value in values)
            {
                row.Cells.Add(new TableCell(new Paragraph(new Run(value)) { Margin = new Thickness(0) }));
            }
            group.Rows.Add(row);
        }
        document.Blocks.Add(table);
        await FlowDocumentPrintHelper.PrintWithDialogAsync(document, metadata.Title, metadata,
            orientation: PageOrientation.Landscape, ct: ct).ConfigureAwait(true);
    }

    private sealed class ReportPdf(PdfDocumentMetadata metadata, string[] headers, string[][] rows) : IDocument
    {
        public void Compose(IDocumentContainer container) => container.Page(page =>
        {
            PdfDocumentTheme.LandscapePage(page, metadata);
            page.Content().Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    foreach (string header in headers)
                    {
                        columns.RelativeColumn(header.Contains("المؤسسة", StringComparison.Ordinal)
                            || header.Contains("مؤسسة", StringComparison.Ordinal) || header.Contains("الاسم", StringComparison.Ordinal) ? 1.6f : 1);
                    }
                });
                table.Header(heading =>
                {
                    foreach (string label in headers)
                    {
                        heading.Cell().Element(PdfDocumentTheme.TableHeader).Text(label);
                    }
                });
                foreach (string[] row in rows)
                {
                    foreach (string value in row)
                    {
                        table.Cell().Element(PdfDocumentTheme.TableCell).Text(value);
                    }
                }
            });
        });
    }
}
