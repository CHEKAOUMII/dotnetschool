// Sidebar structure: the 13-section accordion of the legacy app (SIDEBAR_MENUS.md)
// mapped onto the pages that exist in PageRegistry. Sections whose pages are not
// built yet (councils, canteen, boarding, finance, Riyada, support) are not
// listed; they appear automatically once their page ids are added below.
// Staff-section rebuild (staff-section-rebuild-plan.md §2): the staff section lists
// the six legacy pages in legacy order (js\sidebar.js L37-46); "teachers-absence"
// is not in the legacy sidebar (removed, Q2) and "teachers-performance" moved to
// the reports section at its legacy position (sidebar.js L94, between
// reports-forms and reports-semester).
namespace Pencil2.App.Shell;

/// <summary>One accordion section: icon (Segoe MDL2 glyph) and its ordered page ids.</summary>
public sealed record SidebarSection(string Id, string Glyph, IReadOnlyList<string> PageIds);

public static class SidebarMenu
{
    public const string HomePageId = "index";
    public const string HomeGlyph = "\uE80F";
    public const string OtherSectionId = "more";

    public static IReadOnlyList<SidebarSection> Sections { get; } =
    [
        new("students", "\uE77B",
            ["students-list", "students-files", "students-register", "students-movement",
             "students-arrivals", "students-departures",
             "students-status", "students-access-codes", "student-profile-prototype", "student-support"]),
        new("correspondence", "\uE715",
            ["school-file-request", "school-file-send"]),
        new("sessions", "\uE121",
            ["timetable", "timetable-redistribution"]),

        new("absences", "\uE7BA",
            ["absence-daily", "absence-weekly", "absence-students", "absence-correspondence", "absence-analytics"]),
        new("exams", "\uE70F",
            ["exams-schedule", "exams-rooms", "exams-proctors", "exams-tests", "exam-papers"]),
        new("results", "\uE8A5",
            ["grades-sheets", "periodic-grade-sheets", "exam-paper-tracking", "grades-results",
             "grades-continuous-assessment-marks", "class-council", "students-orientation", "results-hub"]),
        new("staff", "\uE716",
            ["teachers-list", "inspectors", "tracking-teachers-performance", "staff-attendance",
             "staff-daily-report", "compensation-tracking", "staff-work-certificates", "staff-minutes"]),
        new("reports", "\uE8F1",
            ["analytics", "reports-forms", "reports-certificates", "teachers-performance", "reports-semester"]),
        new("settings", "\uE713",
            ["settings-school", "settings-imports", "settings-users", "settings-defaults",
             "settings-sync", "settings-license", "settings-logs", "app-admin"]),
    ];

    /// <summary>
    /// Returns the sections that still have at least one allowed page, in menu order.
    /// Allowed pages not listed in any section (other than Home) land in a trailing
    /// "more" section so a new registry page is never unreachable.
    /// </summary>
    public static IReadOnlyList<SidebarSection> Build(IEnumerable<string> allowedPageIds)
    {
        HashSet<string> allowed = new(allowedPageIds, StringComparer.OrdinalIgnoreCase);
        List<SidebarSection> result = [];
        HashSet<string> placed = new(StringComparer.OrdinalIgnoreCase) { HomePageId };

        foreach (SidebarSection section in Sections)
        {
            string[] visible = section.PageIds.Where(allowed.Contains).ToArray();
            placed.UnionWith(section.PageIds);
            if (visible.Length > 0)
            {
                result.Add(section with { PageIds = visible });
            }
        }

        string[] orphans = allowed.Where(id => !placed.Contains(id)).Order(StringComparer.Ordinal).ToArray();
        if (orphans.Length > 0)
        {
            result.Add(new SidebarSection(OtherSectionId, "\uE712", orphans));
        }

        return result;
    }
}
