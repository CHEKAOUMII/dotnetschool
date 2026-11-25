using System.Collections.Immutable;
using System.Globalization;
using Pencil2.App.Common.Documents;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Teachers;

public sealed record TeacherPdfRow(string FullName, string Ppr, string Subject, string Cadre, string Grade, string Phone, bool IsSurplus);

public sealed class TeacherListPdfDocument : ISealToggleablePdfDocument
{
    private static readonly string[] Headers = ["#", "ر.ت", "الاسم الكامل", "الإطار", "الدرجة", "الهاتف", "فائض", "التوقيع"];

    public TeacherListPdfDocument(PdfDocumentMetadata metadata, ImmutableArray<TeacherPdfRow> rows)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (rows.IsDefaultOrEmpty) { throw new ArgumentException("Rows must not be empty.", nameof(rows)); }
        Metadata = metadata;
        Rows = rows;
        InputSize = new(rows.Length, metadata.Kind.Length + metadata.Title.Length + metadata.SchoolYear.Length + metadata.Context.Length + metadata.SuggestedFileName.Length + metadata.Cycle.Length + rows.Sum(r => r.FullName.Length + r.Ppr.Length + r.Subject.Length + r.Cadre.Length + r.Grade.Length + r.Phone.Length));
    }

    public PdfDocumentMetadata Metadata { get; }
    public ImmutableArray<TeacherPdfRow> Rows { get; }
    public PdfInputSize InputSize { get; }
    public bool CanToggleSeal => Metadata.Branding?.HasSeal == true;

    public ISealToggleablePdfDocument WithSeal(bool showSeal) =>
        new TeacherListPdfDocument(
            Metadata with
            {
                ShowSeal = showSeal,
                Branding = Metadata.Branding?.WithSeal(showSeal),
            },
            Rows);

    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        PdfDocumentTheme.LandscapePage(page, Metadata);
        StringComparer comparer = StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), false);
        page.Content().Column(column =>
        {
            foreach (var group in Rows.GroupBy(r => string.IsNullOrWhiteSpace(r.Subject) ? "غير محدد" : r.Subject.Trim()).OrderBy(g => g.Key, comparer))
            {
                column.Item().PaddingTop(8).Table(table =>
                {
                    table.ColumnsDefinition(columns => { columns.RelativeColumn(0.5f); columns.RelativeColumn(1); columns.RelativeColumn(2); columns.RelativeColumn(1.2f); columns.RelativeColumn(1.1f); columns.RelativeColumn(1.3f); columns.RelativeColumn(0.8f); columns.RelativeColumn(1.2f); });
                    table.Header(header =>
                    {
                        header.Cell().ColumnSpan(8).Element(PdfDocumentTheme.TableHeader).Text($"المادة: {group.Key}  ({group.Count()})").Bold();
                        foreach (string label in Headers) { header.Cell().Element(PdfDocumentTheme.TableHeader).Text(label); }
                    });
                    int index = 0;
                    foreach (TeacherPdfRow row in group.OrderBy(r => r.FullName, comparer))
                    {
                        foreach (string value in new[] { (++index).ToString(CultureInfo.InvariantCulture), row.Ppr, row.FullName, row.Cadre, row.Grade, row.Phone, row.IsSurplus ? "فائض" : "", "" }) { table.Cell().Element(PdfDocumentTheme.TableCell).Text(value); }
                    }
                });
            }

            PdfDocumentTheme.ComposeApprovalFooter(column, Metadata);
        });
    });
}

