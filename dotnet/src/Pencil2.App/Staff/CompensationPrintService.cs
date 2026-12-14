// M6 staff section: compensation list printing (rebuild plan §5.1 D-P: FlowDocument,
// no QuestPDF). Columns mirror the legacy print: date, section, teacher, subject,
// period, status. Print is enabled only when the page has at least one merged row.

using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;

namespace Pencil2.App.Staff;

public sealed record CompensationPrintRow(
    string Date,
    string Section,
    string TeacherName,
    string Subject,
    string Period,
    bool Done);

public sealed record CompensationPrintRequest(
    IReadOnlyList<CompensationPrintRow> Rows,
    string FilterLabel,
    string SchoolYear,
    DateTime PrintedAt)
{
    public DocumentBrandingSnapshot? Branding { get; init; }
    public bool ShowSeal { get; init; }
}

public interface ICompensationPrintService
{
    Task PrintAsync(CompensationPrintRequest request, CancellationToken ct = default);
}

/// <summary>PrintDialog + FlowDocument list printing (same path as the students list).</summary>
public sealed class FlowDocumentCompensationPrintService(ISchoolIdentityStore? identityStore = null) : ICompensationPrintService
{
    private static readonly GridLength[] ColumnWidths =
    [
        new(100), new(90), new(1, GridUnitType.Star), new(140), new(130), new(90),
    ];

    private static readonly string[] Headers = ["التاريخ", "القسم", "الأستاذ(ة)", "المادة", "الحصة", "الحالة"];
    private static readonly Thickness CellPadding = new(4, 2, 4, 2);

    public async Task PrintAsync(CompensationPrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        DocumentBrandingSnapshot? branding = await StaffReportPrintHelper.ResolveBrandingAsync(
            request.Branding, identityStore, request.SchoolYear, request.ShowSeal, ct).ConfigureAwait(true);
        StaffReportPrintHelper.ShowPrintDialog(BuildDocument(request, branding), "الحصص التعويضية");
    }

    internal static FlowDocument BuildDocument(
        CompensationPrintRequest request,
        DocumentBrandingSnapshot? branding = null)
    {
        DocumentBrandingSnapshot? effectiveBranding = branding ?? request.Branding;
        string date = request.PrintedAt.ToString("dd/MM/yyyy", StaffReportPrintHelper.ArabicCulture);
        FontFamily font = StaffReportPrintHelper.ResolveArabicFont();

        FlowDocument document = StaffReportPrintHelper.CreateDocument(
            font, 48, effectiveBranding, request.SchoolYear,
            "الحصص التعويضية", request.FilterLabel, 14, 8,
            $"سنة الوثيقة: {request.SchoolYear}   العدد: {request.Rows.Count}   التاريخ: {date}");

        Table table = StaffReportPrintHelper.CreateTable(font, ColumnWidths, Headers, fontSize: null, CellPadding);
        TableRowGroup body = new();
        foreach (CompensationPrintRow row in request.Rows)
        {
            body.Rows.Add(StaffReportPrintHelper.CreateRow(
                font, fontSize: null, CellPadding,
                (row.Date, true),
                (row.Section, true),
                (row.TeacherName, false),
                (row.Subject, false),
                (row.Period, true),
                (row.Done ? "مكتمل" : "قيد الانتظار", true)));
        }

        table.RowGroups.Add(body);
        document.Blocks.Add(table);

        StaffReportPrintHelper.AddFooter(
            document, effectiveBranding, request.PrintedAt, request.ShowSeal,
            $"تاريخ الطباعة: {date}   برنامج التدبير المدرسي — {request.SchoolYear}",
            legacyFontSize: 10, legacyTopMargin: 12, mutedLegacy: false);

        return document;
    }
}
