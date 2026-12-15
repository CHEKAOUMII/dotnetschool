// M5 students-list — print: all filtered rows (A4 portrait, RTL, school-year
// meta). FlowDocument via PrintDialog. The shared IPrintService/QuestPDF path is
// NotConfigured today — it should replace this when Reporting lands (see the
// shared-file needs in the slice report).

using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.UI.Theming;

namespace Pencil2.App.Students;

public sealed record StudentListPrintRequest(
    IReadOnlyList<StudentDto> Rows,
    string ClassLabel,
    string SchoolYear,
    DateTime PrintedAt)
{
    public DocumentBrandingSnapshot? Branding { get; init; }
    public bool ShowSeal { get; init; }
    public StudentListDocumentSnapshot? Snapshot { get; init; }
}

public interface IStudentListPrintService
{
    Task PrintAsync(StudentListPrintRequest request, CancellationToken ct = default);
}

/// <summary>PrintDialog + FlowDocument list printing with shared institutional branding.</summary>
public sealed class FlowDocumentStudentListPrintService : IStudentListPrintService
{
    private static readonly string[] TableHeaders =
        ["#", "رمز مسار", "الاسم الكامل", "القسم", "الجنس", "تاريخ الازدياد"];

    private readonly ISchoolIdentityStore? _identityStore;

    public FlowDocumentStudentListPrintService(ISchoolIdentityStore? identityStore = null)
    {
        _identityStore = identityStore;
    }

    public async Task PrintAsync(StudentListPrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        StudentListDocumentSnapshot snapshot = StudentListDocumentSnapshot.FromPrintRequest(request);
        DocumentBrandingSnapshot? branding = await FlowDocumentPrintHelper.ResolveBrandingAsync(
            snapshot.ToPdfMetadata(),
            _identityStore,
            ct).ConfigureAwait(true);

        FlowDocument document = BuildDocument(snapshot with { Branding = branding });
        await FlowDocumentPrintHelper.PrintWithDialogAsync(document, StudentListDocumentSnapshot.DocumentTitle,
            snapshot.ToPdfMetadata() with { Branding = branding }, ct: ct).ConfigureAwait(true);
    }

    internal static FlowDocument BuildDocument(
        StudentListPrintRequest request,
        DocumentBrandingSnapshot? branding = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        return BuildDocument(StudentListDocumentSnapshot.FromPrintRequest(request, branding));
    }

    internal static FlowDocument BuildDocument(StudentListDocumentSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        DocumentBrandingSnapshot? effectiveBranding = snapshot.Branding;
        string date = FlowDocumentPrintHelper.FormatArabicDate(snapshot.CapturedAt);
        FontFamily font = FlowDocumentPrintHelper.ResolveDocumentFont();

        FlowDocument document = FlowDocumentPrintHelper.CreateDocument(font, fontSize: 12, pagePadding: 48);
        FlowDocumentPrintHelper.AddLetterhead(document, effectiveBranding, snapshot.DocumentSchoolYear);

        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            StudentListDocumentSnapshot.DocumentTitle, 20, FontWeights.Bold, 4));
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            string.IsNullOrEmpty(snapshot.ClassLabel) ? "كل الأقسام" : snapshot.ClassLabel,
            14, FontWeights.Normal, 8));
        document.Blocks.Add(FlowDocumentPrintHelper.CenteredParagraph(
            $"سنة الوثيقة: {snapshot.DocumentSchoolYear}   العدد: {snapshot.Students.Length}   التاريخ: {date}",
            11, FontWeights.Normal, 12));

        Table table = FlowDocumentPrintHelper.CreateTable(
        [
            FlowDocumentPrintHelper.FixedWidth(36),
            FlowDocumentPrintHelper.FixedWidth(110),
            FlowDocumentPrintHelper.StarWidth(1),
            FlowDocumentPrintHelper.FixedWidth(110),
            FlowDocumentPrintHelper.FixedWidth(70),
            FlowDocumentPrintHelper.FixedWidth(110),
        ]);

        FlowDocumentPrintHelper.AddHeaderRow(
            table,
            ThemeBrushes.Get("Pencil.SurfaceAlt", Colors.WhiteSmoke),
            TableHeaders.Select(text => FlowDocumentPrintHelper.HeaderCell(text, font)));

        TableRowGroup body = new();
        int index = 1;
        foreach (StudentDto row in snapshot.Students)
        {
            TableRow tableRow = new();
            tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(index.ToString(CultureInfo.InvariantCulture), font, true));
            tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(string.IsNullOrEmpty(row.Code) ? "-" : row.Code, font, false));
            tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(string.IsNullOrEmpty(row.FullName) ? "-" : row.FullName, font, false));
            tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(string.IsNullOrEmpty(row.Section) ? "-" : row.Section, font, true));
            tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(StudentGender.Label(row.Gender), font, true));
            tableRow.Cells.Add(FlowDocumentPrintHelper.BodyCell(string.IsNullOrEmpty(row.BirthDate) ? "-" : row.BirthDate, font, true));
            body.Rows.Add(tableRow);
            index++;
        }

        table.RowGroups.Add(body);
        document.Blocks.Add(table);

        if (effectiveBranding is not null)
        {
            FlowDocumentPrintHelper.AddApprovalFooter(
                document,
                effectiveBranding,
                snapshot.CapturedAt,
                snapshot.ShowSeal,
                includeBrandingShowSeal: true);
        }
        else
        {
            FlowDocumentPrintHelper.AddLegacyFooter(
                document,
                $"تاريخ الطباعة: {date}   برنامج التدبير المدرسي — {snapshot.DocumentSchoolYear}",
                fontSize: 10,
                topMargin: 12);
        }

        return document;
    }
}
