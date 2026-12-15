using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Theming;

namespace Pencil2.App.Grades.Documents;

public interface IPeriodicGradeSheetPrintService
{
    Task PrintAsync(
        PeriodicGradeSheetDocumentData sheet,
        bool showSeal = false,
        CancellationToken ct = default);
}

/// <summary>
/// FlowDocument + PrintDialog printer for periodic grade worksheets with shared institutional branding.
/// </summary>
public sealed class FlowDocumentPeriodicGradeSheetPrintService : IPeriodicGradeSheetPrintService
{
    private readonly ISchoolIdentityStore? _identityStore;

    public FlowDocumentPeriodicGradeSheetPrintService(ISchoolIdentityStore? identityStore = null)
    {
        _identityStore = identityStore;
    }

    public async Task PrintAsync(
        PeriodicGradeSheetDocumentData sheet,
        bool showSeal = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (sheet.IsEmptyClass)
        {
            throw new InvalidOperationException("لا توجد بيانات تلاميذ للطباعة في القسم المحدد.");
        }

        ct.ThrowIfCancellationRequested();

        PdfDocumentMetadata metadata = PeriodicGradeSheetPdfDocument.CreateMetadata(sheet, showSeal: showSeal);
        DocumentBrandingSnapshot? branding = await FlowDocumentPrintHelper.ResolveBrandingAsync(
            metadata,
            _identityStore,
            ct).ConfigureAwait(true);

        FlowDocument document = BuildDocument(sheet, branding, showSeal);
        await FlowDocumentPrintHelper.PrintWithDialogAsync(document, metadata.Title,
            metadata with { Branding = branding }, ct: ct).ConfigureAwait(true);
    }

    internal static FlowDocument BuildDocument(
        PeriodicGradeSheetDocumentData sheet,
        DocumentBrandingSnapshot? branding = null,
        bool showSeal = false)
    {
        ArgumentNullException.ThrowIfNull(sheet);

        FontFamily font = FlowDocumentPrintHelper.ResolveDocumentFont();
        FlowDocument document = FlowDocumentPrintHelper.CreateDocument(font, fontSize: 11.5, pagePadding: 40);
        FlowDocumentPrintHelper.AddLetterhead(document, branding, sheet.SchoolYear);

        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            "ورقة التنقيط الدورية", 18, FontWeights.Bold, 4));

        string subjectDisplay = string.IsNullOrWhiteSpace(sheet.SubjectLabel)
            ? "............................"
            : sheet.SubjectLabel.Trim();
        string teacherDisplay = string.IsNullOrWhiteSpace(sheet.TeacherName)
            ? "............................"
            : sheet.TeacherName.Trim();

        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            $"سنة الوثيقة: {sheet.SchoolYear}   |   السلك: {sheet.CycleLabel}   |   الدورة: {sheet.SemesterLabel}",
            11, FontWeights.Normal, 4));
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            $"القسم: {sheet.Section}   |   المادة: {subjectDisplay}   |   الأستاذ(ة): {teacherDisplay}   |   العدد: {sheet.Students.Count}",
            11, FontWeights.Normal, 10));

        bool includeNotes = sheet.Columns.Count <= 6;
        List<GridLength> widths =
        [
            FlowDocumentPrintHelper.FixedWidth(32),
            FlowDocumentPrintHelper.FixedWidth(105),
            FlowDocumentPrintHelper.StarWidth(1.8),
        ];
        foreach (PeriodicGradeSheetColumn _ in sheet.Columns)
        {
            widths.Add(FlowDocumentPrintHelper.FixedWidth(64));
        }

        if (includeNotes)
        {
            widths.Add(FlowDocumentPrintHelper.FixedWidth(84));
        }

        Table table = FlowDocumentPrintHelper.CreateTable(widths);

        List<TableCell> headerCells =
        [
            FlowDocumentPrintHelper.HeaderCell("#", font),
            FlowDocumentPrintHelper.HeaderCell("رمز مسار", font),
            FlowDocumentPrintHelper.HeaderCell("الاسم الكامل", font),
        ];
        foreach (PeriodicGradeSheetColumn col in sheet.Columns)
        {
            headerCells.Add(FlowDocumentPrintHelper.HeaderCell(col.Header, font));
        }

        if (includeNotes)
        {
            headerCells.Add(FlowDocumentPrintHelper.HeaderCell("ملاحظات", font));
        }

        FlowDocumentPrintHelper.AddHeaderRow(
            table,
            ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke),
            headerCells);

        TableRowGroup body = new();
        foreach (PeriodicGradeSheetStudentRow student in sheet.Students)
        {
            TableRow row = new();
            Thickness bodyMargin = new(2, 4, 2, 4);
            row.Cells.Add(FlowDocumentPrintHelper.BodyCell(student.OrderNumber.ToString(CultureInfo.InvariantCulture), font, centered: true, paragraphMargin: bodyMargin));
            row.Cells.Add(FlowDocumentPrintHelper.BodyCell(string.IsNullOrEmpty(student.StudentCode) ? "-" : student.StudentCode, font, centered: true, paragraphMargin: bodyMargin));
            row.Cells.Add(FlowDocumentPrintHelper.BodyCell(string.IsNullOrEmpty(student.FullName) ? "-" : student.FullName, font, centered: false, paragraphMargin: bodyMargin));

            foreach (PeriodicGradeSheetColumn _ in sheet.Columns)
            {
                row.Cells.Add(FlowDocumentPrintHelper.BodyCell(string.Empty, font, centered: true, paragraphMargin: bodyMargin));
            }

            if (includeNotes)
            {
                row.Cells.Add(FlowDocumentPrintHelper.BodyCell(string.Empty, font, centered: false, paragraphMargin: bodyMargin));
            }

            body.Rows.Add(row);
        }

        table.RowGroups.Add(body);
        document.Blocks.Add(table);

        if (sheet.IncludeGuardianSignature)
        {
            Table signTable = FlowDocumentPrintHelper.CreateTable(
                [FlowDocumentPrintHelper.StarWidth(1), FlowDocumentPrintHelper.StarWidth(1)],
                margin: new Thickness(0, 14, 0, 4));
            TableRow signRow = new();
            signRow.Cells.Add(SignatureCell("توقيع الأستاذ(ة)", font));
            signRow.Cells.Add(SignatureCell("توقيع الحارس العام", font));
            signTable.RowGroups.Add(new TableRowGroup { Rows = { signRow } });
            document.Blocks.Add(signTable);
        }

        if (branding is not null)
        {
            FlowDocumentPrintHelper.AddApprovalFooter(
                document,
                branding,
                sheet.GeneratedAt,
                showSeal,
                includeBrandingShowSeal: true);
        }
        else
        {
            string date = FlowDocumentPrintHelper.FormatArabicDate(sheet.GeneratedAt);
            FlowDocumentPrintHelper.AddLegacyFooter(
                document,
                $"تاريخ الطباعة: {date}   سنة الوثيقة: {sheet.SchoolYear}",
                fontSize: 10,
                topMargin: 12);
        }

        return document;
    }

    private static TableCell SignatureCell(string title, FontFamily font)
    {
        TableCell cell = new();
        cell.Blocks.Add(new Paragraph(new Run(title))
        {
            FontFamily = font,
            FontWeight = FontWeights.Bold,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 20),
        });
        cell.Blocks.Add(new Paragraph(new Run("............................"))
        {
            FontFamily = font,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0),
        });
        return cell;
    }
}
