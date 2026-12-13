using System.Collections.Frozen;

namespace Pencil2.Application.Auth;

/// <summary>
/// The single role → page and role → capability matrix (ADR 0004). Each stored
/// role has one fixed page set and one fixed write-capability set; page visibility
/// and service authorization both read this table. No account, page override or
/// database row can widen or narrow it.
/// </summary>
public static class RoleCapabilities
{
    /// <summary>Every page in the catalog, in navigation order.</summary>
    private static readonly string[] CatalogPages =
    [
        "index",
        "students-list", "students-files", "students-register", "students-movement",
        "students-arrivals", "students-departures", "students-status", "students-access-codes",
        "students-orientation", "student-profile-prototype", "student-support",
        "absence-daily", "absence-students", "absence-weekly", "absence-analytics", "absence-correspondence",
        "school-file-request", "school-file-send",
        "grades-sheets", "periodic-grade-sheets", "exam-paper-tracking", "class-council", "exam-papers",
        "grades-results", "grades-continuous-assessment-marks", "results-hub",
        "exams-schedule", "exams-rooms", "exams-proctors", "exams-tests",
        "teachers-list", "inspectors", "teachers-schedule", "teachers-performance", "teachers-absence",
        "staff-attendance", "staff-daily-report", "staff-work-certificates", "staff-minutes",
        "timetable", "timetable-teachers", "timetable-students", "timetable-rooms", "timetable-redistribution",
        "compensation-tracking", "tracking-teachers-performance", "analytics",
        "reports-forms", "reports-certificates", "reports-semester",
        "settings-school", "settings-imports", "settings-users", "settings-defaults",
        "app-admin", "settings-license", "settings-logs", "settings-sync",
    ];

    private static readonly FrozenSet<Capability> Fixed =
        new[]
        {
            Capability.StudentsWrite,
            Capability.StudentFilesWrite,
            Capability.AbsencesWrite,
            Capability.AbsenceLettersWrite,
            Capability.CorrespondenceWrite,
            Capability.GradesWrite,
            Capability.ExamPaperReceiptWrite,
            Capability.ClassCouncilReview,
            Capability.ClassCouncilApprove,
            Capability.TeachersWrite,
            Capability.TeachersDelete,
            Capability.StaffWrite,
            Capability.InspectorsWrite,
            Capability.ProfileWrite,
            Capability.OrientationWrite,
            Capability.OrientationApprove,
            Capability.ImportWrite,
            Capability.SchoolSettingsWrite,
            Capability.UserAdmin,
            Capability.RuleEdit,
            Capability.YearReopen,
            Capability.TimetableWrite,
        }.ToFrozenSet();

    /// <summary>
    /// The Censeur keeps the former supervisor matrix: class council and
    /// orientation approvals, timetable redistribution, no school settings.
    /// </summary>
    private static readonly string[] CenseurPages =
    [
        "index",
        "students-list", "students-files", "students-register", "students-movement",
        "students-arrivals", "students-departures", "students-status", "students-orientation",
        "student-profile-prototype", "student-support",
        "absence-daily", "absence-students", "absence-weekly", "absence-analytics", "absence-correspondence",
        "school-file-request", "school-file-send",
        "grades-sheets", "periodic-grade-sheets", "exam-paper-tracking", "class-council",
        "grades-results", "grades-continuous-assessment-marks", "results-hub",
        "teachers-list", "inspectors", "teachers-schedule", "teachers-performance", "teachers-absence",
        "staff-attendance", "staff-daily-report", "staff-work-certificates", "staff-minutes",
        "timetable", "timetable-teachers", "timetable-students", "timetable-rooms", "timetable-redistribution",
        "compensation-tracking", "tracking-teachers-performance", "analytics",
        "reports-forms", "reports-certificates", "reports-semester",
        "settings-imports", "settings-sync",
    ];

    /// <summary>
    /// The Surveillant keeps the former external guardian matrix for both former
    /// guardian roles: school settings instead of timetable redistribution, and
    /// class council review without approval.
    /// </summary>
    private static readonly string[] SurveillantPages =
    [
        "index",
        "students-list", "students-files", "students-register", "students-movement",
        "students-arrivals", "students-departures", "students-status", "students-orientation",
        "student-profile-prototype", "student-support",
        "absence-daily", "absence-students", "absence-weekly", "absence-analytics", "absence-correspondence",
        "school-file-request", "school-file-send",
        "grades-sheets", "periodic-grade-sheets", "exam-paper-tracking", "class-council",
        "grades-results", "grades-continuous-assessment-marks", "results-hub",
        "teachers-list", "inspectors", "teachers-schedule", "teachers-performance", "teachers-absence",
        "staff-attendance", "staff-daily-report", "staff-work-certificates", "staff-minutes",
        "timetable", "timetable-teachers", "timetable-students", "timetable-rooms",
        "compensation-tracking", "tracking-teachers-performance", "analytics",
        "reports-forms", "reports-certificates", "reports-semester",
        "settings-school", "settings-imports", "settings-sync",
    ];

    /// <summary>Home and full editing inside student management and absence management only.</summary>
    private static readonly string[] SpecialistePages =
    [
        "index",
        "students-list", "students-files", "students-register", "students-movement",
        "students-arrivals", "students-departures", "students-status", "students-access-codes",
        "student-profile-prototype", "student-support",
        "absence-daily", "absence-weekly", "absence-students", "absence-correspondence", "absence-analytics",
    ];

    private static readonly Capability[] CenseurCapabilities =
    [
        Capability.StudentsWrite, Capability.StudentFilesWrite, Capability.AbsencesWrite,
        Capability.AbsenceLettersWrite, Capability.CorrespondenceWrite, Capability.GradesWrite,
        Capability.ExamPaperReceiptWrite, Capability.ClassCouncilReview, Capability.ClassCouncilApprove,
        Capability.TeachersWrite, Capability.StaffWrite, Capability.InspectorsWrite, Capability.ProfileWrite,
        Capability.OrientationWrite, Capability.OrientationApprove, Capability.ImportWrite,
        Capability.TimetableWrite,
    ];

    private static readonly Capability[] SurveillantCapabilities =
    [
        Capability.StudentsWrite, Capability.StudentFilesWrite, Capability.AbsencesWrite,
        Capability.AbsenceLettersWrite, Capability.CorrespondenceWrite, Capability.GradesWrite,
        Capability.ExamPaperReceiptWrite, Capability.ClassCouncilReview,
        Capability.TeachersWrite, Capability.StaffWrite, Capability.InspectorsWrite, Capability.ProfileWrite,
        Capability.OrientationWrite, Capability.ImportWrite,
        Capability.TimetableWrite,
    ];

    private static readonly Capability[] SpecialisteCapabilities =
    [
        Capability.StudentsWrite, Capability.StudentFilesWrite, Capability.ProfileWrite,
        Capability.AbsencesWrite, Capability.AbsenceLettersWrite,
    ];

    private static readonly FrozenDictionary<string, FrozenSet<string>> PagesByRole =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [Roles.Directeur] = CatalogPages,
            [Roles.Censeur] = CenseurPages,
            [Roles.Surveillant] = SurveillantPages,
            [Roles.Specialiste] = SpecialistePages,
        }.ToFrozenDictionary(
            pair => pair.Key,
            pair => pair.Value.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, FrozenSet<Capability>> Grants =
        new Dictionary<string, Capability[]>(StringComparer.Ordinal)
        {
            [Roles.Directeur] = [.. Fixed],
            [Roles.Censeur] = CenseurCapabilities,
            [Roles.Surveillant] = SurveillantCapabilities,
            [Roles.Specialiste] = SpecialisteCapabilities,
        }.ToFrozenDictionary(
            pair => pair.Key,
            pair => pair.Value.ToFrozenSet(),
            StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, FrozenSet<string>> RolesByPage =
        CatalogPages.ToFrozenDictionary(
            page => page,
            page => Roles.All.Where(role => PagesByRole[role].Contains(page)).ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> NoPages = Array.Empty<string>().ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<Capability> NoCapabilities = Array.Empty<Capability>().ToFrozenSet();

    /// <summary>Every fixed write capability in the matrix.</summary>
    public static IReadOnlySet<Capability> AllFixed => Fixed;

    /// <summary>All page ids in the matrix, in navigation order.</summary>
    public static IReadOnlyList<string> PageIds => CatalogPages;

    /// <summary>All stored roles.</summary>
    public static IReadOnlyList<string> AllRoles => Roles.All;

    /// <summary>Roles that may see a page. An unknown page has no grants.</summary>
    public static IReadOnlySet<string> RolesForPage(string? pageId) =>
        RolesByPage.TryGetValue(PageAccess.NormalizePageKey(pageId), out FrozenSet<string>? roles) ? roles : NoPages;

    public static bool CanViewPage(string? role, string? pageId) =>
        Roles.Normalize(role) is { } canonical && PagesByRole[canonical].Contains(PageAccess.NormalizePageKey(pageId));

    /// <summary>Every page a stored role may see, in navigation order.</summary>
    public static IReadOnlyList<string> AllowedPages(string? role) =>
        Roles.Normalize(role) is { } canonical
            ? CatalogPages.Where(PagesByRole[canonical].Contains).ToArray()
            : [];

    /// <summary>
    /// Fixed write capabilities of one stored role. Any other value (blank,
    /// unknown, retired or internal) receives nothing.
    /// </summary>
    public static IReadOnlySet<Capability> CapabilitiesFor(string? role) =>
        Roles.Normalize(role) is { } canonical ? Grants[canonical] : NoCapabilities;

    public static bool HasCapability(string? role, Capability capability) =>
        capability.IsPageView
            ? CanViewPage(role, capability.PageId)
            : CapabilitiesFor(role).Contains(capability);
}
