// M6 staff section: daily-report print (rebuild plan §6.5a, D-P: FlowDocument).
// Official A4 institutional Daily Report covering Teachers, Compensations, Students,
// and Day Log (Activities & Visits), ending with the signature block.

using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Pencil2.App.Common.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.UI.Theming;

namespace Pencil2.App.Staff;

public sealed record DailyReportPrintRequest(
    DailyReportDto Report,
    string ContextLabel,
    DateTime PrintedAt)
{
    public DocumentBrandingSnapshot? Branding { get; init; }
    public bool ShowSeal { get; init; }
}

public interface IDailyReportPrintService
{
    Task PrintAsync(DailyReportPrintRequest request, CancellationToken ct = default);
}

public sealed class FlowDocumentDailyReportPrintService(ISchoolIdentityStore? identityStore = null) : IDailyReportPrintService
{
    private static readonly Thickness CellPadding = new(4, 2, 4, 2);
    private static readonly Thickness TableMargin = new(0, 0, 0, 4);

    public async Task PrintAsync(DailyReportPrintRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        DocumentBrandingSnapshot? branding = await StaffReportPrintHelper.ResolveBrandingAsync(
            request.Branding, identityStore, request.Report.SchoolYear, request.ShowSeal, ct).ConfigureAwait(true);
        StaffReportPrintHelper.ShowPrintDialog(BuildDocument(request, branding), "التقرير اليومي");
    }

    internal static FlowDocument BuildDocument(
        DailyReportPrintRequest request,
        DocumentBrandingSnapshot? branding = null)
    {
        DocumentBrandingSnapshot? effectiveBranding = branding ?? request.Branding;
        DailyReportDto report = request.Report;
        string dateText = report.Date.ToString("dd/MM/yyyy", StaffReportPrintHelper.ArabicCulture);
        string printedAt = request.PrintedAt.ToString("dd/MM/yyyy HH:mm", StaffReportPrintHelper.ArabicCulture);
        string contextText = DailyReportService.FormatCycleLabel(request.ContextLabel);
        int compensatedTodayCount = (report.CompensatedToday ?? []).Count;
        FontFamily font = StaffReportPrintHelper.ResolveArabicFont();

        FlowDocument document = StaffReportPrintHelper.CreateDocument(
            font, 42, effectiveBranding, report.SchoolYear,
            "التقرير اليومي للمؤسسة",
            $"التاريخ: {dateText}    السلك: {contextText}    سنة الوثيقة: {report.SchoolYear}", 13, 4,
            $"أساتذة غائبون: {report.AbsentTeachers}    تأخرات: {report.Lates}    ساعات ضائعة: {report.LostHours:0}    " +
            $"حصص معوّضة اليوم: {compensatedTodayCount}    تلاميذ غائبون: {report.AbsentStudents}    " +
            $"أنشطة وزيارات: {report.Tags.Count}");

        AppendStaffSection(document, report, font);
        AppendStudentsSection(document, report.StudentSections ?? [], font);
        AppendDayLogSection(document, report.Tags, font);

        string[] sigLabels = effectiveBranding is null
            ? ["الناظر(ة) / الحارس(ة) العام(ة)", "المدير(ة)"]
            : ["الناظر(ة) / الحارس(ة) العام(ة)"];
        document.Blocks.Add(StaffReportPrintHelper.CreateSignatureTable(font, 20, sigLabels));

        StaffReportPrintHelper.AddFooter(
            document, effectiveBranding, request.PrintedAt, request.ShowSeal,
            $"تاريخ الطباعة: {printedAt}   برنامج التدبير المدرسي — {report.SchoolYear}");

        return document;
    }

    private static void AppendStaffSection(FlowDocument document, DailyReportDto report, FontFamily font)
    {
        document.Blocks.Add(StaffReportPrintHelper.SectionHeading("1. غياب وتأخر الأساتذة والحصص المتضررة", font));
        if (report.Absences.Count == 0)
        {
            document.Blocks.Add(StaffReportPrintHelper.BodyParagraph("✓ لا توجد غيابات للأساتذة مسجلة في هذا اليوم.", font));
        }
        else
        {
            AddSectionTable(
                document, font,
                ["الأستاذ(ة)", "المادة", "الحصص والأقسام المتضررة", "السبب", "السلك"],
                report.Absences.Select(row =>
                {
                    List<DailyReportSessionRow> sessions = [.. report.SessionsNeedingCompensation
                        .Where(s => string.Equals(s.TeacherName, row.TeacherName, StringComparison.Ordinal))];
                    string summary = sessions.Count > 0
                        ? string.Join(" · ", sessions.Select(s => $"{s.PeriodSlot} ({s.Section})"))
                        : string.Join("، ", row.AffectedSections);
                    return new (string?, bool)[]
                    {
                        (row.TeacherName, false), (row.Subject, false), (summary, true),
                        (row.Reason ?? "—", false), (DailyReportService.FormatCycleLabel(row.LinkedCycleLabel), true),
                    };
                }));
        }

        if (report.Tardiness.Count > 0)
        {
            document.Blocks.Add(StaffReportPrintHelper.SectionHeading("تأخرات الأساتذة", font));
            AddSectionTable(
                document, font,
                ["الأستاذ(ة)", "وقت الوصول", "المدة", "السبب"],
                report.Tardiness.Select(row => new (string?, bool)[]
                {
                    (row.TeacherName, false),
                    (row.ArrivalTime ?? "—", true),
                    (row.LateDuration is { } m ? $"{m} دقيقة" : "—", true),
                    (row.Reason ?? "—", false),
                }));
        }

        IReadOnlyList<DailyReportCompensatedSessionRow> compensatedToday = report.CompensatedToday ?? [];
        if (compensatedToday.Count > 0)
        {
            document.Blocks.Add(StaffReportPrintHelper.SectionHeading("الحصص التعويضية المنجزة اليوم", font));
            AddSectionTable(
                document, font,
                ["الأستاذ(ة)", "القسم", "الحصة", "عن غياب بتاريخ"],
                compensatedToday.Select(row => new (string?, bool)[]
                {
                    (row.TeacherName, false),
                    (row.Section, true),
                    (string.IsNullOrWhiteSpace(row.PeriodTime) ? row.PeriodSlot : $"{row.PeriodSlot} ({row.PeriodTime})", true),
                    (row.AbsenceDate.ToString("dd/MM/yyyy", StaffReportPrintHelper.ArabicCulture), true),
                }));
        }
    }

    private static void AppendStudentsSection(FlowDocument document, IReadOnlyList<DailyReportStudentSectionRow> sections, FontFamily font)
    {
        document.Blocks.Add(StaffReportPrintHelper.SectionHeading("2. ملخص غياب التلاميذ والحصص اليومي حسب الأقسام", font));
        if (sections.Count == 0)
        {
            document.Blocks.Add(StaffReportPrintHelper.BodyParagraph("✓ لم يُسجّل غياب للتلاميذ في هذا اليوم.", font));
            return;
        }

        AddSectionTable(
            document, font,
            ["القسم", "عدد الغائبين", "غير مبرر (س)", "مبرر (س)", "ملاحظات / حصص غير منجزة"],
            sections.Select(row =>
            {
                List<string> notes = [];
                if (row.UnheldSlots.Count > 0)
                {
                    notes.Add($"غير منجزة: {string.Join("، ", row.UnheldSlots)}");
                }
                if (row.FullDayStudents.Count > 0)
                {
                    notes.Add($"يوم كامل: {string.Join("، ", row.FullDayStudents)}");
                }

                return new (string?, bool)[]
                {
                    (row.Section, true), ($"{row.AbsentStudents}", true),
                    ($"{row.UnjustifiedHours:0.#}", true), ($"{row.JustifiedHours:0.#}", true),
                    (notes.Count == 0 ? "—" : string.Join(" | ", notes), false),
                };
            }));
    }

    private static void AppendDayLogSection(FlowDocument document, IReadOnlyList<DailyReportTagRow> tags, FontFamily font)
    {
        document.Blocks.Add(StaffReportPrintHelper.SectionHeading("3. سجل اليوم (الأنشطة، الزيارات، والوقائع)", font));
        if (tags.Count == 0)
        {
            document.Blocks.Add(StaffReportPrintHelper.BodyParagraph("لا توجد أنشطة أو زيارات مسجلة في هذا اليوم.", font));
            return;
        }

        foreach (DailyReportTagRow tag in tags)
        {
            string time = string.IsNullOrEmpty(tag.EventTime) ? string.Empty : $" [{tag.EventTime}]";
            string title = string.IsNullOrWhiteSpace(tag.Title) ? string.Empty : $" — {tag.Title}";
            string mentions = tag.Mentions.Count == 0 ? string.Empty : $"  ({string.Join("، ", tag.Mentions)})";
            document.Blocks.Add(new Paragraph(new Run($"• {tag.TagLabel}{time}{title}{mentions}"))
            {
                FontSize = 11,
                Margin = new Thickness(0, 0, 0, 2),
            });
            if (!string.IsNullOrWhiteSpace(tag.NoteText))
            {
                document.Blocks.Add(new Paragraph(new Run(tag.NoteText))
                {
                    FontSize = 10,
                    Margin = new Thickness(16, 0, 0, 6),
                    Foreground = ThemeBrushes.Get("Pencil.TextMuted", Colors.DimGray),
                });
            }
        }
    }

    private static void AddSectionTable(
        FlowDocument document,
        FontFamily font,
        IReadOnlyList<string> headers,
        IEnumerable<(string? Text, bool Centered)[]> rows)
    {
        GridLength[] widths = [.. Enumerable.Range(0, headers.Count)
            .Select(i => new GridLength(i == 0 ? 1.4 : 1, GridUnitType.Star))];
        Table table = StaffReportPrintHelper.CreateTable(font, widths, headers, 10, CellPadding, TableMargin);
        TableRowGroup body = new();
        foreach ((string? Text, bool Centered)[] cells in rows)
        {
            body.Rows.Add(StaffReportPrintHelper.CreateRow(font, 10, CellPadding, cells));
        }

        table.RowGroups.Add(body);
        document.Blocks.Add(table);
    }
}
