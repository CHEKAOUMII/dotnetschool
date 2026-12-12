using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// ADR 0004: <see cref="PageAccess"/> and <see cref="RoleCapabilities"/> read the
/// same fixed matrix. Expected page sets are the independent literals in
/// <see cref="FourSchoolRolesExpectedPermissions"/>; retired roles see nothing
/// and <c>settings-users</c> belongs to the Directeur alone.
/// </summary>
public sealed class PageVisibilityParityTests
{
    private static readonly string[] RetiredRoles =
    [
        "admin", "principal", "director", "staff", "supervisor",
        "external-guardian", "internal-guardian", "educational-specialist",
        "social-specialist", "teacher", "viewer", "admin-assistant",
        "developer", "owner", string.Empty,
    ];

    [Theory]
    [InlineData("directeur")]
    [InlineData("censeur")]
    [InlineData("surveillant")]
    [InlineData("specialiste")]
    public void PageAccessMatchesTheFixedMatrixForEveryStoredRole(string role)
    {
        string[] expected = FourSchoolRolesExpectedPermissions.PagesFor(role);
        Assert.Equal(
            expected.OrderBy(static page => page, StringComparer.Ordinal),
            PageAccess.GetAllowedPages(role).OrderBy(static page => page, StringComparer.Ordinal));

        foreach (string page in RoleCapabilities.PageIds)
        {
            bool shouldSee = expected.Contains(page, StringComparer.Ordinal);
            Assert.Equal(shouldSee, PageAccess.CanAccessPage(role, page));
            Assert.Equal(shouldSee, RoleCapabilities.CanViewPage(role, page));
        }
    }

    [Fact]
    public void RetiredRolesSeeNoPages()
    {
        foreach (string role in RetiredRoles)
        {
            Assert.Empty(PageAccess.GetAllowedPages(role));
            foreach (string page in RoleCapabilities.PageIds)
            {
                Assert.False(PageAccess.CanAccessPage(role, page), $"{role}/{page}");
            }
        }
    }

    [Fact]
    public void SettingsUsersIsDirecteurOnly()
    {
        Assert.Equal(new[] { Roles.Directeur }, RoleCapabilities.RolesForPage("settings-users").OrderBy(static r => r, StringComparer.Ordinal));
        Assert.Equal(new[] { Roles.Directeur }, PageAccess.GetEffectivePageRoles("settings-users"));
        Assert.True(RoleCapabilities.CanViewPage("directeur", "settings-users"));
        Assert.False(RoleCapabilities.CanViewPage("admin", "settings-users"));
        Assert.False(RoleCapabilities.CanViewPage("developer", "settings-users"));
        Assert.False(RoleCapabilities.CanViewPage("censeur", "settings-users"));
        Assert.False(RoleCapabilities.CanViewPage("principal", "settings-users"));
        Assert.False(RoleCapabilities.CanViewPage("specialiste", "settings-users"));
        Assert.False(RoleCapabilities.CanViewPage("teacher", "settings-users"));
    }

    [Fact]
    public void PageVisibilityIsCaseInsensitiveForStoredRoles()
    {
        Assert.True(RoleCapabilities.CanViewPage("DIRECTEUR", "settings-users"));
        Assert.True(RoleCapabilities.CanViewPage("Specialiste", "students-list"));
        Assert.True(RoleCapabilities.CanViewPage("SURVEILLANT", "settings-school"));
        Assert.False(RoleCapabilities.CanViewPage("Censeur", "settings-school"));
        Assert.False(RoleCapabilities.CanViewPage("ADMIN", "settings-users"));
        Assert.False(RoleCapabilities.CanViewPage("Teacher", "students-list"));
    }

    [Fact]
    public void UnknownPagesAreVisibleToNobody()
    {
        foreach (string role in Roles.All)
        {
            Assert.False(RoleCapabilities.CanViewPage(role, "not-a-page"));
            Assert.Empty(RoleCapabilities.RolesForPage("not-a-page"));
        }
    }

    [Fact]
    public void ResultsAndCouncilPagesFollowTheFourRoleMatrix()
    {
        // Former teacher-only pages are now part of the broad guardian matrices;
        // the Spécialiste keeps only student and absence pages.
        Assert.True(RoleCapabilities.CanViewPage(Roles.Censeur, "periodic-grade-sheets"));
        Assert.True(RoleCapabilities.CanViewPage(Roles.Surveillant, "exam-paper-tracking"));
        Assert.True(RoleCapabilities.CanViewPage(Roles.Censeur, "class-council"));
        Assert.True(RoleCapabilities.CanViewPage(Roles.Surveillant, "class-council"));
        Assert.False(RoleCapabilities.CanViewPage(Roles.Specialiste, "class-council"));
        Assert.False(RoleCapabilities.CanViewPage(Roles.Specialiste, "periodic-grade-sheets"));
        Assert.True(RoleCapabilities.CanViewPage(Roles.Specialiste, "students-register"));
        Assert.True(RoleCapabilities.CanViewPage(Roles.Specialiste, "absence-correspondence"));
    }
}
