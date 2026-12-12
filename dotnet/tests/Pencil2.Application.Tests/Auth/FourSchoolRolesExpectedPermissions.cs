using Pencil2.Application.Auth;

namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// Independent literal copy of the approved four-role permission matrix (ADR 0004).
/// Transcribed from the reviewed catalog as literal test data: it is never loaded
/// from disk and never generated from <c>RoleCapabilities</c>, so a production
/// matrix change has to be a deliberate test change too.
/// </summary>
internal static class FourSchoolRolesExpectedPermissions
{
    internal static readonly string[] DirecteurPages =
    [
        "index", "students-list", "students-files", "students-register",
        "students-movement", "students-arrivals", "students-departures", "students-status",
        "students-access-codes", "students-orientation", "student-profile-prototype", "student-support",
        "absence-daily", "absence-students", "absence-weekly", "absence-analytics",
        "absence-correspondence", "school-file-request", "school-file-send", "grades-sheets",
        "periodic-grade-sheets", "exam-paper-tracking", "class-council", "exam-papers",
        "grades-results", "grades-continuous-assessment-marks", "results-hub", "exams-schedule",
        "exams-rooms", "exams-proctors", "exams-tests", "teachers-list",
        "inspectors", "teachers-schedule", "teachers-performance", "teachers-absence",
        "staff-attendance", "staff-daily-report", "staff-work-certificates", "staff-minutes",
        "timetable", "timetable-teachers", "timetable-students", "timetable-rooms",
        "timetable-redistribution", "compensation-tracking", "tracking-teachers-performance", "analytics",
        "reports-forms", "reports-certificates", "reports-semester", "settings-school",
        "settings-imports", "settings-users", "settings-defaults", "app-admin",
        "settings-license", "settings-logs", "settings-sync",
    ];

    internal static readonly string[] DirecteurCapabilities =
    [
        "StudentsWrite", "StudentFilesWrite", "AbsencesWrite", "CorrespondenceWrite",
        "GradesWrite", "ExamPaperReceiptWrite", "ClassCouncilReview", "ClassCouncilApprove",
        "TeachersWrite", "TeachersDelete", "StaffWrite", "InspectorsWrite",
        "ProfileWrite", "OrientationWrite", "OrientationApprove", "ImportWrite",
        "SchoolSettingsWrite", "UserAdmin", "RuleEdit", "YearReopen",
        "TimetableWrite", "AbsenceLettersWrite",
    ];

    internal static readonly string[] CenseurPages =
    [
        "index", "students-list", "students-files", "students-register",
        "students-movement", "students-arrivals", "students-departures", "students-status",
        "students-orientation", "student-profile-prototype", "student-support", "absence-daily",
        "absence-students", "absence-weekly", "absence-analytics", "absence-correspondence",
        "school-file-request", "school-file-send", "grades-sheets", "periodic-grade-sheets",
        "exam-paper-tracking", "class-council", "grades-results", "grades-continuous-assessment-marks",
        "results-hub", "teachers-list", "inspectors", "teachers-schedule",
        "teachers-performance", "teachers-absence", "staff-attendance", "staff-daily-report",
        "staff-work-certificates", "staff-minutes", "timetable", "timetable-teachers",
        "timetable-students", "timetable-rooms", "timetable-redistribution", "compensation-tracking",
        "tracking-teachers-performance", "analytics", "reports-forms", "reports-certificates",
        "reports-semester", "settings-imports", "settings-sync",
    ];

    internal static readonly string[] CenseurCapabilities =
    [
        "StudentsWrite", "StudentFilesWrite", "AbsencesWrite", "CorrespondenceWrite",
        "GradesWrite", "ExamPaperReceiptWrite", "ClassCouncilReview", "ClassCouncilApprove",
        "TeachersWrite", "StaffWrite", "InspectorsWrite", "ProfileWrite",
        "OrientationWrite", "OrientationApprove", "ImportWrite", "TimetableWrite",
        "AbsenceLettersWrite",
    ];

    internal static readonly string[] SurveillantPages =
    [
        "index", "students-list", "students-files", "students-register",
        "students-movement", "students-arrivals", "students-departures", "students-status",
        "students-orientation", "student-profile-prototype", "student-support", "absence-daily",
        "absence-students", "absence-weekly", "absence-analytics", "absence-correspondence",
        "school-file-request", "school-file-send", "grades-sheets", "periodic-grade-sheets",
        "exam-paper-tracking", "class-council", "grades-results", "grades-continuous-assessment-marks",
        "results-hub", "teachers-list", "inspectors", "teachers-schedule",
        "teachers-performance", "teachers-absence", "staff-attendance", "staff-daily-report",
        "staff-work-certificates", "staff-minutes", "timetable", "timetable-teachers",
        "timetable-students", "timetable-rooms", "compensation-tracking", "tracking-teachers-performance",
        "analytics", "reports-forms", "reports-certificates", "reports-semester",
        "settings-school", "settings-imports", "settings-sync",
    ];

    internal static readonly string[] SurveillantCapabilities =
    [
        "StudentsWrite", "StudentFilesWrite", "AbsencesWrite", "CorrespondenceWrite",
        "GradesWrite", "ExamPaperReceiptWrite", "ClassCouncilReview", "TeachersWrite",
        "StaffWrite", "InspectorsWrite", "ProfileWrite", "OrientationWrite",
        "ImportWrite", "TimetableWrite", "AbsenceLettersWrite",
    ];

    internal static readonly string[] SpecialistePages =
    [
        "index", "students-list", "students-files", "students-register",
        "students-movement", "students-arrivals", "students-departures", "students-status",
        "students-access-codes", "student-profile-prototype", "student-support", "absence-daily",
        "absence-weekly", "absence-students", "absence-correspondence", "absence-analytics",
    ];

    internal static readonly string[] SpecialisteCapabilities =
    [
        "StudentsWrite", "StudentFilesWrite", "ProfileWrite", "AbsencesWrite",
        "AbsenceLettersWrite",
    ];

    private static readonly Dictionary<string, string[]> PagesByRole =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["directeur"] = DirecteurPages,
            ["censeur"] = CenseurPages,
            ["surveillant"] = SurveillantPages,
            ["specialiste"] = SpecialistePages,
        };

    private static readonly Dictionary<string, string[]> CapabilitiesByRole =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["directeur"] = DirecteurCapabilities,
            ["censeur"] = CenseurCapabilities,
            ["surveillant"] = SurveillantCapabilities,
            ["specialiste"] = SpecialisteCapabilities,
        };

    /// <summary>The Directeur sees every catalog page, so its list is the page catalog.</summary>
    internal static IReadOnlyList<string> CatalogPages => DirecteurPages;

    internal static string[] PagesFor(string role) => PagesByRole[role];

    internal static string[] CapabilitiesFor(string role) => CapabilitiesByRole[role];

    /// <summary>Resolves a fixed capability by name through reflection, independently of the production catalog.</summary>
    internal static Capability Fixed(string name) =>
        (Capability)(typeof(Capability).GetProperty(name)
            ?? throw new InvalidOperationException($"No fixed capability named '{name}'.")).GetValue(null)!;
}
