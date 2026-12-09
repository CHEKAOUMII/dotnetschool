using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// D-RF2b: page visibility moves to <see cref="RoleCapabilities"/> but stays
/// identical to the legacy <see cref="PageAccess"/> matrix for every role and
/// page, with the single deliberate exception of settings-users (admin only).
/// </summary>
public sealed class PageVisibilityParityTests
{
    private static readonly string[] PageIds =
    [
        "index", "students-list", "students-files", "students-register", "students-movement",
        "students-arrivals", "students-departures", "students-status", "students-access-codes", "students-orientation", "student-profile-prototype", "student-support",
        "absence-daily", "absence-students", "absence-weekly", "absence-analytics", "absence-correspondence",
        "school-file-request", "school-file-send", "grades-sheets", "exam-papers", "grades-results", "results-hub", "exams-schedule",
        "exams-rooms", "exams-proctors", "exams-tests", "teachers-list", "inspectors",
        "teachers-schedule", "teachers-performance", "teachers-absence", "staff-attendance",
        "staff-daily-report", "timetable", "timetable-teachers", "timetable-students",
        "timetable-rooms", "timetable-redistribution", "compensation-tracking",
        "tracking-teachers-performance", "analytics", "reports-forms", "reports-certificates",
        "reports-semester", "settings-school", "settings-imports", "settings-users",
        "settings-defaults", "app-admin", "settings-license", "settings-logs", "settings-sync",
    ];

    private static readonly string[] RolesUnderTest =
    [
        .. Roles.AllowedRoles,
        Roles.Developer,
        "director",
        "staff",
        "owner",
        string.Empty,
    ];

    [Fact]
    public void PageVisibilityMatchesTheLegacyMatrixExceptSettingsUsers()
    {
        Assert.Equal(53, PageIds.Length);
        Assert.Equal(59, RoleCapabilities.PageIds.Count);

        foreach (string role in RolesUnderTest)
        {
            foreach (string page in PageIds)
            {
                bool expected = page == "settings-users"
                    ? IsAdminOrDeveloper(role)
                    : PageAccess.CanAccessPage(role, page);
                bool actual = RoleCapabilities.CanViewPage(role, page);
                Assert.True(
                    expected == actual,
                    $"role '{role}', page '{page}': expected {expected} but was {actual}");
            }
        }
    }

    [Fact]
    public void SettingsUsersIsAdminOnly()
    {
        Assert.Empty(RoleCapabilities.RolesForPage("settings-users"));
        Assert.True(RoleCapabilities.CanViewPage("admin", "settings-users"));
        Assert.True(RoleCapabilities.CanViewPage("developer", "settings-users"));
        Assert.False(RoleCapabilities.CanViewPage("principal", "settings-users"));
        Assert.False(RoleCapabilities.CanViewPage("director", "settings-users"));
        Assert.False(RoleCapabilities.CanViewPage("staff", "settings-users"));
        Assert.False(RoleCapabilities.CanViewPage("teacher", "settings-users"));
    }

    [Fact]
    public void PageVisibilityIsCaseInsensitiveForRealRoles()
    {
        Assert.True(RoleCapabilities.CanViewPage("ADMIN", "settings-users"));
        Assert.True(RoleCapabilities.CanViewPage("Teacher", "students-list"));
        Assert.True(RoleCapabilities.CanViewPage("PRINCIPAL", "settings-school"));
        Assert.False(RoleCapabilities.CanViewPage("VIEWER", "students-register"));
    }

    [Fact]
    public void NewResultsManagementPagesFollowConfiguredRoles()
    {
        Assert.True(RoleCapabilities.CanViewPage(Roles.Teacher, "periodic-grade-sheets"));
        Assert.False(RoleCapabilities.CanViewPage(Roles.AdminAssistant, "periodic-grade-sheets"));

        Assert.True(RoleCapabilities.CanViewPage(Roles.AdminAssistant, "exam-paper-tracking"));
        Assert.False(RoleCapabilities.CanViewPage(Roles.Teacher, "exam-paper-tracking"));

        Assert.True(RoleCapabilities.CanViewPage(Roles.EducationalSpecialist, "class-council"));
        Assert.False(RoleCapabilities.CanViewPage(Roles.Teacher, "class-council"));

        Assert.True(RoleCapabilities.CanViewPage(Roles.Teacher, "grades-continuous-assessment-marks"));
        Assert.True(RoleCapabilities.CanViewPage(Roles.Viewer, "grades-continuous-assessment-marks"));
        Assert.False(RoleCapabilities.CanViewPage(Roles.AdminAssistant, "grades-continuous-assessment-marks"));
    }

    private static bool IsAdminOrDeveloper(string role) =>
        string.Equals(role, Roles.Admin, StringComparison.OrdinalIgnoreCase)
        || string.Equals(role, Roles.Developer, StringComparison.OrdinalIgnoreCase);
}
