// M12 + H1: report catalog + renderer abstraction. QuestPDF templates are
// designed from scratch (plan R10): per-document functional parity (fields,
// letterhead/footer, A4/landscape, page breaks), never a visual copy of
// Attadbir Crystal Reports layouts. Spec: main/ipc/reports.js,
// main/reports/**, inventory/reports.md, legacy-behavior/report-matrix.md.
namespace Pencil2.Infrastructure.Reporting;

public enum ReportPageSize
{
    A4Portrait,
    A4Landscape
}

public sealed record ReportDefinition(
    string Id,
    string TitleKey,
    ReportPageSize PageSize,
    bool UsesLetterhead,
    IReadOnlyList<string> RequiredFields);

public static class ReportCatalog
{
    public static readonly IReadOnlyList<ReportDefinition> All = new List<ReportDefinition>
    {
        new("semester-report", "Report_Semester", ReportPageSize.A4Portrait, true,
            new[] { "student", "level", "subjects", "averages", "mention", "decision" }),
        new("transcript", "Report_Transcript", ReportPageSize.A4Portrait, true,
            new[] { "student", "years", "averages" }),
        new("attendance-certificate", "Report_AttendanceCertificate", ReportPageSize.A4Portrait, true,
            new[] { "student", "schoolYear", "level" }),
        new("absence-notice", "Report_AbsenceNotice", ReportPageSize.A4Portrait, true,
            new[] { "student", "period", "hours" }),
        new("correspondence-out", "Report_CorrespondenceOut", ReportPageSize.A4Portrait, true,
            new[] { "recipient", "subject", "body", "reference" }),
        new("exam-invitation", "Report_ExamInvitation", ReportPageSize.A4Portrait, false,
            new[] { "teacher", "session", "room", "dateTime" }),
        new("exam-attendance-sheet", "Report_ExamAttendance", ReportPageSize.A4Landscape, false,
            new[] { "session", "room", "students" }),
        new("class-list", "Report_ClassList", ReportPageSize.A4Landscape, false,
            new[] { "level", "section", "students" }),
        new("timetable-teacher", "Report_TimetableTeacher", ReportPageSize.A4Landscape, false,
            new[] { "teacher", "days", "slots" }),
        new("timetable-class", "Report_TimetableClass", ReportPageSize.A4Landscape, false,
            new[] { "section", "days", "slots" }),
    }.AsReadOnly();

    public static ReportDefinition? Find(string id) =>
        All.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
}

public sealed record ReportData(
    string ReportId,
    IReadOnlyDictionary<string, object?> Fields,
    string SchoolYear,
    string? CycleCode);

/// <summary>
/// Report renderer port. No production implementation is registered: the
/// reports-forms page is hidden until a renderer supplies verified output.
/// </summary>
public interface IReportRenderer
{
    Task<byte[]> RenderPdfAsync(ReportData data, CancellationToken ct = default);
    Task<byte[]> RenderPreviewAsync(ReportData data, int maxPages, CancellationToken ct = default);
}

public static class ReportValidation
{
    /// <summary>Fail closed: every required field must be present before rendering.</summary>
    public static IReadOnlyList<string> MissingFields(ReportData data)
    {
        var def = ReportCatalog.Find(data.ReportId);
        if (def is null)
        {
            return new[] { $"unknown-report:{data.ReportId}" };
        }

        return def.RequiredFields
            .Where(f => !data.Fields.TryGetValue(f, out object? v) || v is null)
            .ToList();
    }
}
