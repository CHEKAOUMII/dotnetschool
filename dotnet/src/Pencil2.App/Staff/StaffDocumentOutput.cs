using System.IO;
using System.Windows;
using System.Windows.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.App.Services;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Domain.Common;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Staff;

public enum StaffOutputFormat
{
    Preview,
    Print,
    Word,
    Excel,
}

public sealed class StaffDocumentOutput(
    IDocumentOutputService previews,
    ISchoolIdentityStore identities,
    IMessageService messages,
    TimeProvider clock,
    IStaffOfficeExporter exporter,
    IStaffSaveFileDialog? saveDialog = null)
{
    internal async Task ShowAsync(IStaffDocument content, StaffOutputFormat format, CancellationToken ct)
    {
        CheckOutputSize(content, format);
        SchoolIdentity identity = await identities.GetAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        DocumentBrandingSnapshot branding = DocumentBrandingSnapshot.FromIdentity(identity, content.SchoolYear);

        switch (format)
        {
            case StaffOutputFormat.Preview:
                var metadata = new PdfDocumentMetadata
                {
                    Kind = content.Kind,
                    Title = content.Title,
                    Context = content.Context,
                    SchoolYear = content.SchoolYear,
                    CapturedAt = clock.GetLocalNow(),
                    SuggestedFileName = content.SuggestedFileName() + ".pdf",
                    Branding = branding,
                    RowCount = content.ShowRowCount ? content.RowCount : null,
                };
                var request = new PdfPreviewRequest(metadata, content.CreatePdfDocument(metadata), content.InputSize());
                DocumentPreviewFeedback.NotifyIfClosing(
                    await previews.TryOpenPreviewAsync(request, ct).ConfigureAwait(true), messages);
                break;
            case StaffOutputFormat.Print:
                FlowDocumentPrintHelper.PrintWithDialog(
                    content.BuildPrintDocument(branding),
                    content.Title,
                    content.Landscape ? System.Printing.PageOrientation.Landscape : System.Printing.PageOrientation.Portrait);
                break;
            case StaffOutputFormat.Word:
            case StaffOutputFormat.Excel:
                await ExportAsync(content, branding, format, ct).ConfigureAwait(true);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    private static void CheckOutputSize(IStaffDocument content, StaffOutputFormat format)
    {
        if (content.RowCount == 0)
        {
            throw new BusinessRuleException("لا توجد بيانات لإخراج الوثيقة.");
        }

        if (format == StaffOutputFormat.Preview)
        {
            DocumentOutputService.CheckInputSize(content.InputSize());
        }
    }

    private async Task ExportAsync(
        IStaffDocument content, DocumentBrandingSnapshot branding, StaffOutputFormat format, CancellationToken ct)
    {
        bool excel = format == StaffOutputFormat.Excel;
        string extension = excel ? ".xlsx" : ".docx";
        IStaffSaveFileDialog dialog = saveDialog ?? new WpfStaffSaveFileDialog();
        string? path = dialog.ShowSaveDialog(
            excel ? "Excel (*.xlsx)|*.xlsx" : "Word (*.docx)|*.docx",
            extension,
            content.SuggestedFileName() + extension);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (!string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException($"اختر اسم ملف بالامتداد {extension}.");
        }

        StaffOfficeDocument officeDocument = content.ToOfficeDocument(branding);
        StaffOfficeFormat officeFormat = excel ? StaffOfficeFormat.Excel : StaffOfficeFormat.Word;
        await Task.Run(() => exporter.Write(path, officeDocument, officeFormat, ct), ct).ConfigureAwait(true);
        messages.Toast("تم حفظ الوثيقة.", MessageSeverity.Success);
    }

    internal static FlowDocument BuildPrintDocument(IStaffDocument content, DocumentBrandingSnapshot branding) =>
        content.BuildPrintDocument(branding);
}

internal static class StaffTabularPrintBuilder
{
    public static FlowDocument Build(TabularStaffDocument content, DocumentBrandingSnapshot branding)
    {
        FlowDocument document = StaffFlowDocumentHelper.CreateDocument(FlowDirection.RightToLeft, 13, pagePadding: 35);
        FlowDocumentBrandingBuilder.AddLetterhead(document, branding, document.Foreground, content.SchoolYear);
        document.Blocks.Add(new Paragraph(new Run(content.Title))
        {
            FontSize = 20, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center,
        });
        if (content.Context.Length > 0)
        {
            document.Blocks.Add(new Paragraph(new Run(content.Context)) { TextAlignment = TextAlignment.Center });
        }
        if (content.Statement is { } statement)
        {
            document.Blocks.Add(new Paragraph(new Run(statement)));
        }

        Table table = StaffFlowDocumentHelper.CreateStarTable(
            content.Headers.Select(header => header == "الاسم الكامل" ? 1.6 : 1.0));
        table.FontSize = content.Landscape ? 10 : 12;
        var padding = new Thickness(4);
        TableRowGroup group = table.RowGroups[0];
        group.Rows.Add(StaffFlowDocumentHelper.CreateHeaderRow(content.Headers, padding));
        foreach (string[] row in content.Rows)
        {
            group.Rows.Add(StaffFlowDocumentHelper.CreateDataRow(row.Select(cell => (Inline)new Run(cell)), padding));
        }
        document.Blocks.Add(table);
        if (content.Signatures.Count > 0)
        {
            document.Blocks.Add(new Paragraph(new Run(string.Join("                    ", content.Signatures)))
            {
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 28, 0, 42),
                KeepTogether = true,
            });
        }
        return document;
    }
}

internal sealed class StaffTabularPdfDocument(TabularStaffDocument content, PdfDocumentMetadata metadata) : IDocument
{
    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        if (content.Landscape)
        {
            PdfDocumentTheme.LandscapePage(page, metadata);
        }
        else
        {
            PdfDocumentTheme.PortraitPage(page, metadata);
        }

        page.Content().Column(column =>
        {
            column.Spacing(12);
            if (content.Statement is { } statement)
            {
                column.Item().PaddingVertical(8).Text(statement).FontSize(12);
            }

            column.Item().Table(table =>
            {
                table.ColumnsDefinition(columns =>
                {
                    foreach (string header in content.Headers)
                    {
                        columns.RelativeColumn(header == "الاسم الكامل" ? 1.6f : 1);
                    }
                });
                table.Header(headers =>
                {
                    foreach (string label in content.Headers)
                    {
                        headers.Cell().Element(PdfDocumentTheme.TableHeader).Text(label);
                    }
                });
                foreach (string[] row in content.Rows)
                {
                    foreach (string value in row)
                    {
                        table.Cell().Element(PdfDocumentTheme.TableCell).MinHeight(20).Text(value);
                    }
                }
            });
            if (content.Signatures.Count > 0)
            {
                column.Item().PaddingTop(12).MinHeight(60).ShowEntire().Row(row =>
                {
                    foreach (string signature in content.Signatures)
                    {
                        row.RelativeItem().AlignCenter().Text(signature).Bold();
                    }
                });
            }
        });
    });
}
