using System.Collections.Immutable;
using System.Globalization;
using Pencil2.App.Common.Documents;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace Pencil2.App.Students;

public sealed record StudentPdfRow(string Code, string FullName, string Section, string Gender, string BirthDate);

public sealed class StudentListPdfDocument : ISealToggleablePdfDocument
{
    private static readonly string[] Headers = ["#", "رمز مسار", "الاسم الكامل", "القسم", "الجنس", "تاريخ الازدياد"];

    public StudentListPdfDocument(PdfDocumentMetadata metadata, ImmutableArray<StudentPdfRow> rows)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (rows.IsDefaultOrEmpty) { throw new ArgumentException("Rows must not be empty.", nameof(rows)); }
        Metadata = metadata;
        Rows = rows;
        InputSize = new(rows.Length, metadata.Kind.Length + metadata.Title.Length + metadata.SchoolYear.Length + metadata.Context.Length + metadata.SuggestedFileName.Length + metadata.Cycle.Length + rows.Sum(r => r.Code.Length + r.FullName.Length + r.Section.Length + r.Gender.Length + r.BirthDate.Length));
    }

    public PdfDocumentMetadata Metadata { get; }
    public ImmutableArray<StudentPdfRow> Rows { get; }
    public PdfInputSize InputSize { get; }
    public bool CanToggleSeal => Metadata.Branding?.HasSeal == true;

    public ISealToggleablePdfDocument WithSeal(bool showSeal) =>
        new StudentListPdfDocument(
            Metadata with
            {
                ShowSeal = showSeal,
                Branding = Metadata.Branding?.WithSeal(showSeal),
            },
            Rows);

    public void Compose(IDocumentContainer container) => container.Page(page =>
    {
        PdfDocumentTheme.PortraitPage(page, Metadata);
        page.Content().Column(column =>
        {
            column.Item().Table(table =>
            {
                table.ColumnsDefinition(columns => { columns.RelativeColumn(0.5f); columns.RelativeColumn(1.2f); columns.RelativeColumn(2); columns.RelativeColumn(1); columns.RelativeColumn(0.8f); columns.RelativeColumn(1.2f); });
                table.Header(header =>
                {
                    foreach (string label in Headers) { header.Cell().Element(PdfDocumentTheme.TableHeader).Text(label); }
                });
                for (int i = 0; i < Rows.Length; i++)
                {
                    StudentPdfRow row = Rows[i];
                    foreach (string value in new[] { (i + 1).ToString(CultureInfo.InvariantCulture), row.Code, row.FullName, row.Section, row.Gender, row.BirthDate }) { table.Cell().Element(PdfDocumentTheme.TableCell).Text(string.IsNullOrEmpty(value) ? "-" : value); }
                }
            });

            PdfDocumentTheme.ComposeApprovalFooter(column, Metadata);
        });
    });
}

