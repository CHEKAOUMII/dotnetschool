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
        FlowDocumentPrintHelper.PrintWithDialog(document, snapshot.DocumentTitle);
    }

    internal static FlowDocument BuildDocument(ExamPaperTrackingDocumentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        DocumentBrandingSnapshot? effectiveBranding = snapshot.Branding;
        string date = FlowDocumentPrintHelper.FormatArabicDate(snapshot.CapturedAt);
        FontFamily font = FlowDocumentPrintHelper.ResolveDocumentFont();

        FlowDocument document = FlowDocumentPrintHelper.CreateDocument(font, fontSize: 11, pagePadding: 36);
        FlowDocumentPrintHelper.AddLetterhead(document, effectiveBranding, snapshot.DocumentSchoolYear);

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

        List<GridLength> widths =
        [
            FlowDocumentPrintHelper.FixedWidth(28),
            FlowDocumentPrintHelper.StarWidth(1.6),
            FlowDocumentPrintHelper.StarWidth(1.2),
            FlowDocumentPrintHelper.FixedWidth(76),
            FlowDocumentPrintHelper.FixedWidth(86),
        ];
        for (int i = 0; i < snapshot.MaxExamColumns; i++)
        {
            widths.Add(FlowDocumentPrintHelper.FixedWidth(64));
        }

        widths.Add(FlowDocumentPrintHelper.StarWidth(1.2));
        Table table = FlowDocumentPrintHelper.CreateTable(widths);

        List<TableCell> headerCells =
        [
            FlowDocumentPrintHelper.HeaderCell("#", font),
            FlowDocumentPrintHelper.HeaderCell("الأستاذ", font),
            FlowDocumentPrintHelper.HeaderCell("المادة", font),
            FlowDocumentPrintHelper.HeaderCell("القسم", font),
            FlowDocumentPrintHelper.HeaderCell("المستوى", font),
        ];
        for (int i = 1; i <= snapshot.MaxExamColumns; i++)
        {
            headerCells.Add(FlowDocumentPrintHelper.HeaderCell($"ف{i}", font));
        }

        headerCells.Add(FlowDocumentPrintHelper.HeaderCell("ملاحظات", font));
        FlowDocumentPrintHelper.AddHeaderRow(
            table,
            ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke),
            headerCells);

        TableRowGroup body = new();
        for (int i = 0; i < snapshot.Rows.Length; i++)
        {
            ExamPaperTrackingReportRow row = snapshot.Rows[i];
            TableRow tr = new();
            tr.Cells.Add(FlowDocumentPrintHelper.BodyCell((i + 1).ToString(CultureInfo.InvariantCulture), font, centered: true));
            tr.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.TeacherName, font, centered: false));
            tr.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.SubjectLabel, font, centered: false));
            tr.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.Section, font, centered: true));
            tr.Cells.Add(FlowDocumentPrintHelper.BodyCell(row.LevelLabel, font, centered: true));
            for (int c = 0; c < snapshot.MaxExamColumns; c++)
            {
                string status = c < row.ExamStatuses.Length ? row.ExamStatuses[c] : "-";
                tr.Cells.Add(FlowDocumentPrintHelper.BodyCell(status, font, centered: true));
            }
            tr.Cells.Add(FlowDocumentPrintHelper.BodyCell(string.IsNullOrWhiteSpace(row.Note) ? "—" : row.Note, font, centered: false));
            body.Rows.Add(tr);
        }

        table.RowGroups.Add(body);
        document.Blocks.Add(table);

        FlowDocumentPrintHelper.AddApprovalFooter(
            document,
            effectiveBranding,
            snapshot.CapturedAt,
            snapshot.ShowSeal,
            includeBrandingShowSeal: true);

        return document;
    }
}
