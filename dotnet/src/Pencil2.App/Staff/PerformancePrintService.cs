// M6 staff section: tracking-teachers-performance print (rebuild plan §6.6, D-P:
// FlowDocument). Prints the KPIs, the teacher table, the compensation/support block
// and the inspections/activities list, ending with the director signature line.

using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.UI.Theming;

namespace Pencil2.App.Staff;

public sealed record PerformancePrintRequest(
    PerformanceAnalysis Analysis,
    string SchoolYear,
    string ContextLabel,
    DateTime PrintedAt)
{
    public DocumentBrandingSnapshot? Branding { get; init; }
    public bool ShowSeal { get; init; }
}

public interface IPerformancePrintService
{
    Task PrintAsync(PerformancePrintRequest request, CancellationToken ct = default);
}

public sealed class FlowDocumentPerformancePrintService(ISchoolIdentityStore? identityStore = null) : IPerformancePrintService
{
    private static readonly GridLength[] ColumnWidths =
    [
        new(1, GridUnitType.Star), new(1.4, GridUnitType.Star), new(1.4, GridUnitType.Star),
        new(1, GridUnitType.Star), new(1, GridUnitType.Star), new(1, GridUnitType.Star),
        new(1, GridUnitType.Star), new(1, GridUnitType.Star), new(1, GridUnitType.Star),
    ];

    private static readonly string[] Headers =
        ["الرتبة", "الأستاذ(ة)", "المادة", "الأقسام", "التلاميذ", "المعدل", "النجاح", "التصنيف", "الفرق"];

    private static readonly Thickness CellPadding = new(3, 2, 3, 2);
    private static readonly Thickness TableMargin = new(0, 0, 0, 4);

    public async Task PrintAsync(PerformancePrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        DocumentBrandingSnapshot? branding = await StaffReportPrintHelper.ResolveBrandingAsync(
            request.Branding, identityStore, request.SchoolYear, request.ShowSeal, ct).ConfigureAwait(true);
        StaffReportPrintHelper.ShowPrintDialog(BuildDocument(request, branding), "متابعة الأداء");
    }

    internal static FlowDocument BuildDocument(
        PerformancePrintRequest request,
        DocumentBrandingSnapshot? branding = null)
    {
        DocumentBrandingSnapshot? effectiveBranding = branding ?? request.Branding;
        PerformanceAnalysis analysis = request.Analysis;
        string printedAt = request.PrintedAt.ToString("dd/MM/yyyy HH:mm", StaffReportPrintHelper.ArabicCulture);
        FontFamily font = StaffReportPrintHelper.ResolveArabicFont();

        FlowDocument document = StaffReportPrintHelper.CreateDocument(
            font, 42, effectiveBranding, request.SchoolYear,
            "تقرير متابعة أداء الأساتذة",
            $"سنة الوثيقة: {request.SchoolYear}    السياق: {request.ContextLabel}", 12, 8,
            $"الأساتذة: {analysis.Rows.Count}    المعدل العام: {Average(analysis):0.00}    " +
            $"نسبة النجاح: {PassRate(analysis):0.0}%    التلاميذ: {analysis.Rows.Sum(row => row.StudentsCount)}");

        AppendRankingsTable(document, analysis.Rows, font);
        AppendCompensationAndActivities(document, analysis, font);

        if (effectiveBranding is null)
        {
            document.Blocks.Add(StaffReportPrintHelper.CreateSignatureTable(font, 24, "المدير(ة)"));
        }

        StaffReportPrintHelper.AddFooter(
            document, effectiveBranding, request.PrintedAt, request.ShowSeal,
            $"تاريخ الطباعة: {printedAt}   برنامج التدبير المدرسي — {request.SchoolYear}");

        return document;
    }

    private static void AppendRankingsTable(FlowDocument document, IReadOnlyList<TeacherPerformanceRow> rows, FontFamily font)
    {
        if (rows.Count == 0)
        {
            document.Blocks.Add(new Paragraph(new Run("لا توجد معطيات تطابق الفلاتر الحالية.")) { FontSize = 11 });
            return;
        }

        document.Blocks.Add(StaffReportPrintHelper.SectionHeading("ترتيب الأساتذة", font));
        Table table = StaffReportPrintHelper.CreateTable(font, ColumnWidths, Headers, 9.5, CellPadding, TableMargin);
        TableRowGroup body = new();
        foreach (TeacherPerformanceRow row in rows.OrderBy(item => item.Rank))
        {
            body.Rows.Add(StaffReportPrintHelper.CreateRow(
                font, 9.5, CellPadding,
                (row.Rank.ToString(CultureInfo.InvariantCulture), true),
                (row.TeacherName, false),
                (row.Subject, false),
                (row.Sections.Count.ToString(CultureInfo.InvariantCulture), true),
                (row.StudentsCount.ToString(CultureInfo.InvariantCulture), true),
                (row.Average.ToString("F2", CultureInfo.InvariantCulture), true),
                (row.PassRate.ToString("F1", CultureInfo.InvariantCulture) + "%", true),
                (row.Rating, true),
                (row.SemesterDiff is { } diff ? diff.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) : "—", true)));
        }

        table.RowGroups.Add(body);
        document.Blocks.Add(table);
    }

    private static void AppendCompensationAndActivities(FlowDocument document, PerformanceAnalysis analysis, FontFamily font)
    {
        document.Blocks.Add(StaffReportPrintHelper.SectionHeading("التعويض والدعم", font));
        document.Blocks.Add(new Paragraph(new Run(
            $"نسبة التعويض: {analysis.CompSupport.CompletionPercent}%    " +
            $"قيد الانتظار: {analysis.CompSupport.Pending}    " +
            $"حصص الدعم: {analysis.CompSupport.SupportSessions}    " +
            $"ساعات الدعم: {analysis.CompSupport.SupportHours:0.#}"))
        {
            FontSize = 11,
            Margin = new Thickness(0, 0, 0, 2),
        });

        if (analysis.CompSupport.TopSections.Count > 0)
        {
            document.Blocks.Add(new Paragraph(new Run(
                "أكثر الأقسام دعماً: " + string.Join("، ",
                    analysis.CompSupport.TopSections.Select(section => $"{section.Section} ({section.Average:0.#} س)"))))
            {
                FontSize = 10,
                Margin = new Thickness(0, 0, 0, 4),
                Foreground = ThemeBrushes.Get("Pencil.TextMuted", Colors.DimGray),
            });
        }

        document.Blocks.Add(StaffReportPrintHelper.SectionHeading("الزيارات والأنشطة", font));
        if (analysis.Activities.Count == 0)
        {
            document.Blocks.Add(new Paragraph(new Run("لا توجد زيارات أو أنشطة مسجلة.")) { FontSize = 11 });
            return;
        }

        foreach (PerformanceActivityItem activity in analysis.Activities)
        {
            string date = activity.Date?.ToString("dd/MM/yyyy", StaffReportPrintHelper.ArabicCulture) ?? "—";
            string kind = activity.Kind == "inspection" ? "زيارة تفتيشية" : "نشاط";
            document.Blocks.Add(new Paragraph(new Run($"• {date} — {kind}: {activity.Title}"))
            {
                FontSize = 10.5,
                Margin = new Thickness(0, 0, 0, 2),
            });
        }
    }

    private static double Average(PerformanceAnalysis analysis) =>
        analysis.Rows.Count == 0 ? 0 : Math.Round(analysis.Rows.Average(row => row.Average), 2);

    private static double PassRate(PerformanceAnalysis analysis) =>
        analysis.Rows.Count == 0 ? 0 : Math.Round(analysis.Rows.Average(row => row.PassRate), 1);
}
