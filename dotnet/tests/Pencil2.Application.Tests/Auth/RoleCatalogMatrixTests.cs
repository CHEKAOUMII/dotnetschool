using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// ADR 0004: the four stored roles have one fixed page set and one fixed write
/// capability set each. Expected sets are the independent literals in
/// <see cref="FourSchoolRolesExpectedPermissions"/> (transcribed from
/// <c>.scratch/four-school-roles/expected-permissions.json</c>), never derived
/// from the production matrix, so a matrix change needs a deliberate test change.
/// </summary>
public sealed class RoleCatalogMatrixTests
{
    private static readonly string[] RetiredRoles =
    [
        "admin", "principal", "director", "staff", "supervisor",
        "external-guardian", "internal-guardian", "educational-specialist",
        "social-specialist", "teacher", "viewer", "admin-assistant",
        "developer", "owner", "", "   ",
    ];

    private static ActorContext Actor(params string[] roles) =>
        new(7, "C", new HashSet<string>(roles, StringComparer.Ordinal));

    [Fact]
    public void CatalogShapeMatchesTheApprovedCounts()
    {
        Assert.Equal(59, RoleCapabilities.PageIds.Count);
        Assert.Equal(22, RoleCapabilities.AllFixed.Count);
        Assert.Equal(
            FourSchoolRolesExpectedPermissions.CatalogPages.OrderBy(static page => page, StringComparer.Ordinal),
            RoleCapabilities.PageIds.OrderBy(static page => page, StringComparer.Ordinal));
        Assert.Equal(
            FourSchoolRolesExpectedPermissions.DirecteurCapabilities.OrderBy(static c => c, StringComparer.Ordinal),
            RoleCapabilities.AllFixed.Select(static c => c.Name).OrderBy(static c => c, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("directeur")]
    [InlineData("censeur")]
    [InlineData("surveillant")]
    [InlineData("specialiste")]
    public void RolePagesMatchTheExpectedSetExactly(string role)
    {
        string[] expected = FourSchoolRolesExpectedPermissions.PagesFor(role);
        Assert.Equal(
            expected.OrderBy(static page => page, StringComparer.Ordinal),
            RoleCapabilities.AllowedPages(role).OrderBy(static page => page, StringComparer.Ordinal));
        Assert.Equal(
            expected.OrderBy(static page => page, StringComparer.Ordinal),
            RoleCapabilities.PageIds.Where(page => RoleCapabilities.CanViewPage(role, page))
                .OrderBy(static page => page, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("directeur", 59, 22)]
    [InlineData("censeur", 47, 17)]
    [InlineData("surveillant", 47, 15)]
    [InlineData("specialiste", 16, 5)]
    public void RolePageAndCapabilityCountsMatch(string role, int pages, int capabilities)
    {
        Assert.Equal(pages, RoleCapabilities.AllowedPages(role).Count);
        Assert.Equal(capabilities, RoleCapabilities.CapabilitiesFor(role).Count);
    }

    [Theory]
    [InlineData("directeur")]
    [InlineData("censeur")]
    [InlineData("surveillant")]
    [InlineData("specialiste")]
    public void RoleCapabilitiesMatchTheExpectedSetExactly(string role)
    {
        Assert.Equal(
            FourSchoolRolesExpectedPermissions.CapabilitiesFor(role).OrderBy(static c => c, StringComparer.Ordinal),
            RoleCapabilities.CapabilitiesFor(role).Select(static c => c.Name).OrderBy(static c => c, StringComparer.Ordinal));
        foreach (Capability capability in RoleCapabilities.AllFixed)
        {
            bool expected = FourSchoolRolesExpectedPermissions.CapabilitiesFor(role)
                .Contains(capability.Name, StringComparer.Ordinal);
            Assert.Equal(expected, AccessPolicy.IsAllowed(Actor(role), capability));
        }
    }

    [Theory]
    [InlineData("directeur", true)]
    [InlineData("censeur", false)]
    [InlineData("surveillant", false)]
    [InlineData("specialiste", false)]
    public void OnlyDirecteurHoldsUserAdmin(string role, bool expected) =>
        Assert.Equal(expected, RoleCapabilities.HasCapability(role, Capability.UserAdmin));

    [Fact]
    public void RetiredUnknownAndInternalRolesGetNoPagesOrCapabilities()
    {
        foreach (string role in RetiredRoles)
        {
            Assert.Empty(RoleCapabilities.AllowedPages(role));
            Assert.Empty(RoleCapabilities.CapabilitiesFor(role));
            foreach (Capability capability in RoleCapabilities.AllFixed)
            {
                Assert.False(AccessPolicy.IsAllowed(Actor(role), capability), $"{role}/{capability.Name}");
            }

            Assert.False(RoleCapabilities.CanViewPage(role, "index"));
            Assert.False(AccessPolicy.IsAllowed(Actor(role), Capability.PageView("index")));
        }
    }

    [Fact]
    public void FormerSupervisorKeepsApprovalsAndRedistributionButNotSchoolSettings()
    {
        Assert.True(RoleCapabilities.HasCapability(Roles.Censeur, Capability.ClassCouncilApprove));
        Assert.True(RoleCapabilities.HasCapability(Roles.Censeur, Capability.OrientationApprove));
        Assert.True(RoleCapabilities.CanViewPage(Roles.Censeur, "timetable-redistribution"));
        Assert.False(RoleCapabilities.CanViewPage(Roles.Censeur, "settings-school"));
        Assert.False(RoleCapabilities.HasCapability(Roles.Censeur, Capability.SchoolSettingsWrite));
    }

    [Fact]
    public void FormerExternalGuardianReviewsWithoutApprovingAndKeepsSchoolSettingsPage()
    {
        Assert.True(RoleCapabilities.HasCapability(Roles.Surveillant, Capability.ClassCouncilReview));
        Assert.False(RoleCapabilities.HasCapability(Roles.Surveillant, Capability.ClassCouncilApprove));
        Assert.False(RoleCapabilities.HasCapability(Roles.Surveillant, Capability.OrientationApprove));
        Assert.True(RoleCapabilities.CanViewPage(Roles.Surveillant, "settings-school"));
        Assert.False(RoleCapabilities.CanViewPage(Roles.Surveillant, "timetable-redistribution"));
        Assert.False(RoleCapabilities.HasCapability(Roles.Surveillant, Capability.SchoolSettingsWrite));
    }

    [Fact]
    public void SpecialisteWritesParentLettersButNotSchoolFileCorrespondenceOrGrades()
    {
        Assert.True(RoleCapabilities.HasCapability(Roles.Specialiste, Capability.AbsenceLettersWrite));
        Assert.False(RoleCapabilities.HasCapability(Roles.Specialiste, Capability.CorrespondenceWrite));
        Assert.False(RoleCapabilities.HasCapability(Roles.Specialiste, Capability.GradesWrite));
        Assert.False(RoleCapabilities.HasCapability(Roles.Specialiste, Capability.ImportWrite));
        Assert.False(RoleCapabilities.HasCapability(Roles.Specialiste, Capability.UserAdmin));
        Assert.True(RoleCapabilities.HasCapability(Roles.Specialiste, Capability.StudentsWrite));
        Assert.True(RoleCapabilities.CanViewPage(Roles.Specialiste, "students-access-codes"));
        Assert.False(RoleCapabilities.CanViewPage(Roles.Specialiste, "school-file-request"));
        Assert.False(RoleCapabilities.CanViewPage(Roles.Specialiste, "grades-sheets"));
    }

    [Fact]
    public void EveryRoleRetainingParentLettersAlsoHoldsAbsenceLettersWrite()
    {
        foreach (string role in Roles.All)
        {
            if (RoleCapabilities.HasCapability(role, Capability.CorrespondenceWrite))
            {
                Assert.True(
                    RoleCapabilities.HasCapability(role, Capability.AbsenceLettersWrite),
                    $"{role} keeps CorrespondenceWrite without AbsenceLettersWrite");
            }
        }
    }

    [Theory]
    [InlineData("directeur", "مدير المؤسسة")]
    [InlineData("censeur", "الناظر")]
    [InlineData("surveillant", "الحارس العام")]
    [InlineData("specialiste", "المختص")]
    public void StoredRolesCarryTheirArabicLabels(string role, string label)
    {
        Assert.Equal(role, Roles.Normalize(role));
        Assert.Equal(label, Roles.LabelFor(role));
        Assert.Equal(label, Roles.LabelFor(" " + role.ToUpperInvariant() + " "));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("principal")]
    [InlineData("supervisor")]
    [InlineData("external-guardian")]
    [InlineData("internal-guardian")]
    [InlineData("educational-specialist")]
    [InlineData("social-specialist")]
    [InlineData("teacher")]
    [InlineData("viewer")]
    [InlineData("developer")]
    [InlineData("")]
    [InlineData(null)]
    public void NormalizeRejectsRetiredUnknownAndInternalRoles(string? role)
    {
        Assert.Null(Roles.Normalize(role));
        Assert.False(Roles.IsStored(role));
        Assert.Null(Roles.LabelFor(role));
    }

    [Fact]
    public void RoleLookupIsTrimmedAndCaseInsensitiveForStoredRoles()
    {
        Assert.Equal(Roles.Directeur, Roles.Normalize(" Directeur "));
        Assert.Equal(Roles.Censeur, Roles.Normalize("CENSEUR"));
        Assert.Equal(Roles.Surveillant, Roles.Normalize("Surveillant"));
        Assert.Equal(Roles.Specialiste, Roles.Normalize("SPECIALISTE"));
        Assert.True(AccessPolicy.IsAllowed(Actor("DIRECTEUR"), Capability.UserAdmin));
        Assert.True(RoleCapabilities.CanViewPage("Specialiste", "absence-daily"));
    }
}
