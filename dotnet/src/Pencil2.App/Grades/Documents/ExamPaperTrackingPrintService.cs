using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Theming;

namespace Pencil2.App.Grades.Documents;

public interface IExamPaperTrackingPrintService
{
    Task PrintAsync(ExamPaperTrackingDocumentSnapshot snapshot, CancellationToken ct = default);
}

public sealed class FlowDocumentExamPaperTrackingPrintService : IExamPaperTrackingPrintService
{
    private readonly ISchoolIdentityStore? _identityStore;

    public FlowDocumentExamPaperTrackingPrintService(ISchoolIdentityStore? identityStore = null)
    {
        _identityStore = identityStore;
    }

    public async Task PrintAsync(ExamPaperTrackingDocumentSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ct.ThrowIfCancellationRequested();

        DocumentBrandingSnapshot? branding = await FlowDocumentPrintHelper.ResolveBrandingAsync(
            snapshot.ToPdfMetadata(),
            _identityStore,
            ct).ConfigureAwait(true);

        FlowDocument document = BuildDocument(snapshot with { Branding = branding });
        await FlowDocumentPrintHelper.PrintWithDialogAsync(document, snapshot.DocumentTitle,
            snapshot.ToPdfMetadata() with { Branding = branding }, ct: ct).ConfigureAwait(true);
    }

    internal static FlowDocument BuildDocument(ExamPaperTrackingDocumentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        string date = FlowDocumentPrintHelper.FormatArabicDate(snapshot.CapturedAt);
        FontFamily font = FlowDocumentPrintHelper.ResolveDocumentFont();

        FlowDocument document = FlowDocumentPrintHelper.CreateDocument(font, fontSize: 11, pagePadding: 36);
        FlowDocumentPrintHelper.AddLetterhead(document, snapshot.Branding, snapshot.DocumentSchoolYear);
        AddHeading(document, snapshot, date);
        document.Blocks.Add(BuildTable(snapshot, font));
        FlowDocumentPrintHelper.AddApprovalFooter(
            document, snapshot.Branding, snapshot.CapturedAt, snapshot.ShowSeal, includeBrandingShowSeal: true);
        return document;
    }

    private static void AddHeading(FlowDocument document, ExamPaperTrackingDocumentSnapshot snapshot, string date)
    {
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            snapshot.DocumentTitle, 18, FontWeights.Bold, 4));
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            $"سنة الوثيقة: {snapshot.DocumentSchoolYear}   |   السلك: {snapshot.CycleLabel}   |   {snapshot.SemesterLabel}   |   التاريخ: {date}",
            11, FontWeights.Normal, 4));
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            $"نطاق التصفية: {snapshot.FilterContext}", 10, FontWeights.Normal, 6));
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            $"المتوقع: {snapshot.Kpis.ExpectedCount}   |   المتوصل به: {snapshot.Kpis.ReceivedCount}   |   في الانتظار: {snapshot.Kpis.PendingCount}   |   الصفوف: {snapshot.Rows.Length}",
            11, FontWeights.SemiBold, 10));
    }

    private static Table BuildTable(ExamPaperTrackingDocumentSnapshot snapshot, FontFamily font)
    {
        int examColumns = snapshot.MaxExamColumns;
        Table table = FlowDocumentPrintHelper.CreateTable(BuildColumnWidths(examColumns));
        FlowDocumentPrintHelper.AddHeaderRow(
            table, ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke), BuildHeaderCells(examColumns, font));

        TableRowGroup body = new();
        for (int i = 0; i < snapshot.Rows.Length; i++)
        {
            body.Rows.Add(BuildRow(snapshot.Rows[i], i + 1, examColumns, font));
        }

        table.RowGroups.Add(body);
        return table;
    }

    private static List<GridLength> BuildColumnWidths(int examColumns)
    {
        List<GridLength> widths =
        [
            FlowDocumentPrintHelper.FixedWidth(28),
            FlowDocumentPrintHelper.StarWidth(1.6),
            FlowDocumentPrintHelper.StarWidth(1.2),
            FlowDocumentPrintHelper.FixedWidth(76),
            FlowDocumentPrintHelper.FixedWidth(86),
        ];
        for (int i = 0; i < examColumns; i++)
        {
            widths.Add(FlowDocumentPrintHelper.FixedWidth(64));
        }

        widths.Add(FlowDocumentPrintHelper.StarWidth(1.2));
        return widths;
    }

    private static List<TableCell> BuildHeaderCells(int examColumns, FontFamily font)
    {
        List<TableCell> headerCells =
        [
            FlowDocumentPrintHelper.HeaderCell("#", font),
            FlowDocumentPrintHelper.HeaderCell("الأستاذ", font),
            FlowDocumentPrintHelper.HeaderCell("المادة", font),
            FlowDocumentPrintHelper.HeaderCell("القسم", font),
            FlowDocumentPrintHelper.HeaderCell("المستوى", font),
        ];
        for (int i = 1; i <= examColumns; i++)
        {
            headerCells.Add(FlowDocumentPrintHelper.HeaderCell($"ف{i}", font));
        }

        headerCells.Add(FlowDocumentPrintHelper.HeaderCell("ملاحظات", font));
        return headerCells;
    }

    private static TableRow BuildRow(ExamPaperTrackingReportRow row, int rowNumber, int examColumns, FontFamily font)
    {
        TableRow tableRow = new();
        tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(rowNumber.ToString(CultureInfo.InvariantCulture), font, centered: true));
        tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.TeacherName, font, centered: false));
        tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.SubjectLabel, font, centered: false));
        tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.Section, font, centered: true));
        tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.LevelLabel, font, centered: true));
        for (int column = 0; column < examColumns; column++)
        {
            string status = column < row.ExamStatuses.Length ? row.ExamStatuses[column] : "-";
            tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(status, font, centered: true));
        }

        string note = string.IsNullOrWhiteSpace(row.Note) ? "—" : row.Note;
        tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(note, font, centered: false));
        return tableRow;
    }
}
