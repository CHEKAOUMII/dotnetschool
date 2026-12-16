using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.App.Services;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Students;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Correspondence.Documents;

public sealed class SchoolFileLetterOutput(
    IDocumentOutputService preview, ISchoolIdentityStore identity, TimeProvider clock, IMessageService messages)
{
    public async Task OutputAsync(string year, MovementType direction, IReadOnlyList<SchoolFileLetter> letters, bool print, CancellationToken ct)
    {
        if (letters.Count == 0)
        {
            return;
        }
        var first = letters[0];
        string[][] rows = letters.Select(letter => new[] { letter.StudentCode, letter.StudentName, letter.Section }).ToArray();
        var size = new PdfInputSize(rows.Length, rows.Sum(row => row.Sum(value => value.Length)));
        if (!print)
        {
            DocumentOutputService.CheckInputSize(size);
        }
        bool request = direction == MovementType.Arrival;
        string title = request ? "طلب ملف مدرسي" : "إرسال ملف مدرسي";
        var issued = new DateTimeOffset(first.LetterDate.ToDateTime(TimeOnly.MinValue), clock.GetLocalNow().Offset);
        SchoolIdentity school = await identity.GetAsync(ct);
        if (school.FooterText == SchoolIdentity.Defaults.FooterText)
        {
            school = school with { FooterText = "" };
        }
        var metadata = new PdfDocumentMetadata
        {
            Kind = request ? "school-file-request" : "school-file-send", Title = title, SchoolYear = year,
            Context = "", CapturedAt = issued, SuggestedFileName = title + ".pdf", RowCount = rows.Length,
            ShowCaptureDate = false, ShowPageNumbers = false,
            Branding = DocumentBrandingSnapshot.FromIdentity(school, year),
        };
        string recipient = $"إلى السيد(ة) مدير(ة) {first.RecipientSchool}";
        string region = string.Join(" – ", new[] { first.RecipientDirectorate, first.RecipientAcademy }.Where(value => value.Length > 0));
        string subject = request ? "الموضوع: طلب موافاتنا بالملف المدرسي" : "الموضوع: موافاتكم بالملف المدرسي";
        string reference = $"رقم المراسلة: {first.Reference}   |   التاريخ: {FormatDate(first.LetterDate)}";
        string? incoming = first.IncomingRequestReference is { } number && first.IncomingRequestDate is { } date
            ? $"المرجع: طلبكم رقم {number} بتاريخ {FormatDate(date)}" : null;
        string body = (request, rows.Length) switch
        {
            (true, 1) => "يشرفني أن ألتمس منكم موافاتنا بالملف المدرسي للتلميذ(ة) المبين(ة) في الجدول أدناه، قصد استكمال وثائق التسجيل بالمؤسسة.",
            (true, _) => "يشرفني أن ألتمس منكم موافاتنا بالملفات المدرسية للتلاميذ المبينة أسماؤهم في الجدول أدناه، قصد استكمال وثائق التسجيل بالمؤسسة.",
            (false, 1) => "يشرفني أن أوافيكم بالملف المدرسي للتلميذ(ة) المبين(ة) في الجدول أدناه، قصد استكمال وثائق التسجيل بمؤسستكم.",
            _ => "يشرفني أن أوافيكم بالملفات المدرسية للتلاميذ المبينة أسماؤهم في الجدول أدناه، قصد استكمال وثائق التسجيل بمؤسستكم.",
        };
        var content = new LetterContent(recipient, region, subject, reference, incoming, body, rows);
        ct.ThrowIfCancellationRequested();
        if (print)
        {
            await FlowDocumentPrintHelper.PrintWithDialogAsync(PrintDocument(metadata, content), title,
                metadata, ct: ct).ConfigureAwait(true);
        }
        else
        {
            var admission = await preview.TryOpenPreviewAsync(new PdfPreviewRequest(metadata, new LetterPdf(metadata, content), size), ct);
            DocumentPreviewFeedback.NotifyIfClosing(admission, messages);
        }
    }

    private static string FormatDate(DateOnly value) => value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static FlowDocument PrintDocument(PdfDocumentMetadata metadata, LetterContent content)
    {
        var document = new FlowDocument
        {
            FlowDirection = FlowDirection.RightToLeft,
            PagePadding = new Thickness(42),
            ColumnWidth = double.PositiveInfinity,
            FontFamily = FlowDocumentPrintHelper.ResolveDocumentFont(),
            FontSize = 14,
        };
        if (metadata.Branding is { } branding)
        {
            FlowDocumentBrandingBuilder.AddLetterhead(document, branding);
        }
        document.Blocks.Add(new Paragraph(new Run(metadata.Title))
        {
            FontSize = 20, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center,
        });
        foreach (string line in content.Lines())
        {
            document.Blocks.Add(new Paragraph(new Run(line)) { Margin = new Thickness(0, 0, 0, 8) });
        }
        var table = new Table { CellSpacing = 0 };
        table.Columns.Add(new TableColumn());
        table.Columns.Add(new TableColumn { Width = new GridLength(2, GridUnitType.Star) });
        table.Columns.Add(new TableColumn());
        var group = new TableRowGroup();
        group.Rows.Add(PrintRow(LetterContent.Headers, heading: true));
        foreach (string[] row in content.Rows)
        {
            group.Rows.Add(PrintRow(row, heading: false));
        }
        table.RowGroups.Add(group);
        document.Blocks.Add(table);
        document.Blocks.Add(new Paragraph(new Run(LetterContent.Closing)));
        if (metadata.Branding is { } footer)
        {
            FlowDocumentBrandingBuilder.AddApprovalFooter(document, footer, metadata.CapturedAt);
        }
        return document;
    }

    private static TableRow PrintRow(string[] values, bool heading)
    {
        var row = new TableRow { FontWeight = heading ? FontWeights.Bold : FontWeights.Normal };
        for (int index = 0; index < values.Length; index++)
        {
            var paragraph = new Paragraph(new Run(values[index])) { Margin = new Thickness(0) };
            if (!heading && index != 1)
            {
                paragraph.FlowDirection = FlowDirection.LeftToRight;
            }
            row.Cells.Add(new TableCell(paragraph)
            {
                Padding = new Thickness(4), BorderThickness = new Thickness(0.5), BorderBrush = Brushes.Gray,
            });
        }
        return row;
    }

    private sealed record LetterContent(
        string Recipient, string Region, string Subject, string Reference, string? Incoming, string Body, string[][] Rows)
    {
        internal static readonly string[] Headers = ["رمز مسار", "الاسم الكامل", "القسم"];
        internal const string Closing = "وتفضلوا بقبول فائق التقدير والاحترام.";

        internal IEnumerable<string> Lines()
        {
            yield return Reference;
            yield return Recipient;
            if (Region.Length > 0)
            {
                yield return Region;
            }
            yield return Subject;
            if (Incoming is not null)
            {
                yield return Incoming;
            }
            yield return Body;
        }
    }

    private sealed class LetterPdf(PdfDocumentMetadata metadata, LetterContent content) : IDocument
    {
        public void Compose(IDocumentContainer container) => container.Page(page =>
        {
            PdfDocumentTheme.PortraitPage(page, metadata);
            page.Content().PaddingHorizontal(14).PaddingTop(20).Column(column =>
            {
                column.Spacing(12);
                foreach (string line in content.Lines())
                {
                    column.Item().Text(line).FontSize(12);
                }
                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn();
                        columns.RelativeColumn(2);
                        columns.RelativeColumn();
                    });
                    table.Header(header =>
                    {
                        foreach (string label in LetterContent.Headers)
                        {
                            header.Cell().Element(PdfDocumentTheme.TableHeader).Text(label).FontSize(11);
                        }
                    });
                    foreach (string[] row in content.Rows)
                    {
                        for (int index = 0; index < row.Length; index++)
                        {
                            IContainer cell = table.Cell().Element(PdfDocumentTheme.TableCell);
                            if (index != 1)
                            {
                                cell = cell.ContentFromLeftToRight().AlignCenter();
                            }
                            cell.Text(row[index]).FontSize(11);
                        }
                    }
                });
                column.Item().Text(LetterContent.Closing).FontSize(12);
                PdfDocumentTheme.ComposeApprovalFooter(column, metadata);
            });
        });
    }
}
