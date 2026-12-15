using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// D-RF2 adjusted to ADR 0004: one frozen four-role capability matrix. Exact
/// per-role sets live in <see cref="RoleCatalogMatrixTests"/>; this class keeps
/// the union, alias and page-view semantics of <see cref="AccessPolicy"/>.
/// </summary>
public sealed class CapabilityMatrixTests
{
    private static ActorContext Actor(params string[] roles) =>
        new(7, "C", new HashSet<string>(roles, StringComparer.Ordinal));

    [Theory]
    [InlineData("directeur")]
    [InlineData("censeur")]
    [InlineData("surveillant")]
    [InlineData("specialiste")]
    public void FixedCapabilitiesMatchTheExpectedSetForEveryStoredRole(string role)
    {
        HashSet<string> expected = new(FourSchoolRolesExpectedPermissions.CapabilitiesFor(role), StringComparer.Ordinal);
        foreach (Capability capability in RoleCapabilities.AllFixed)
        {
            Assert.Equal(
                expected.Contains(capability.Name),
                AccessPolicy.IsAllowed(Actor(role), capability));
        }
    }

    [Fact]
    public void UnknownBlankAndRetiredRolesGetNoCapabilities()
    {
        foreach (string role in new[] { string.Empty, "   ", "owner", "admin", "teacher", "viewer", "developer" })
        {
            foreach (Capability capability in RoleCapabilities.AllFixed)
            {
                Assert.False(AccessPolicy.IsAllowed(Actor(role), capability), $"{role}/{capability.Name}");
            }

            Assert.False(AccessPolicy.IsAllowed(Actor(role), Capability.PageView("students-list")));
        }
    }

    [Fact]
    public void MixedRoleSetsUnionTheirCapabilities()
    {
        // A retired slug in the set contributes nothing; the stored role still applies.
        Assert.True(AccessPolicy.IsAllowed(Actor("viewer", "directeur"), Capability.UserAdmin));
        Assert.True(AccessPolicy.IsAllowed(Actor("specialiste", "censeur"), Capability.GradesWrite));
        Assert.False(AccessPolicy.IsAllowed(Actor("specialiste", "surveillant"), Capability.UserAdmin));
        Assert.False(AccessPolicy.IsAllowed(Actor("owner", "specialiste"), Capability.GradesWrite));
        Assert.True(AccessPolicy.IsAllowed(Actor("owner", "specialiste"), Capability.AbsenceLettersWrite));
    }

    [Fact]
    public void StoredRoleSlugsResolveCaseInsensitivelyAndTrim()
    {
        Assert.True(AccessPolicy.IsAllowed(Actor("DIRECTEUR"), Capability.UserAdmin));
        Assert.True(AccessPolicy.IsAllowed(Actor(" Censeur "), Capability.ClassCouncilApprove));
        Assert.True(AccessPolicy.IsAllowed(Actor("Surveillant"), Capability.ClassCouncilReview));
        Assert.False(AccessPolicy.IsAllowed(Actor("TeAcHeR"), Capability.GradesWrite));
        Assert.False(AccessPolicy.IsAllowed(Actor("ADMIN"), Capability.UserAdmin));
    }

    [Fact]
    public void PageViewCapabilityFollowsPageVisibility()
    {
        Assert.True(AccessPolicy.IsAllowed(Actor("specialiste"), Capability.PageView("students-list")));
        Assert.False(AccessPolicy.IsAllowed(Actor("specialiste"), Capability.PageView("settings-users")));
        Assert.True(AccessPolicy.IsAllowed(Actor("directeur"), Capability.PageView("settings-users")));
        Assert.False(AccessPolicy.IsAllowed(Actor("developer"), Capability.PageView("settings-users")));
        Assert.True(AccessPolicy.IsAllowed(Actor("surveillant"), Capability.PageView("settings-school")));
        Assert.False(AccessPolicy.IsAllowed(Actor("censeur"), Capability.PageView("settings-users")));
        Assert.False(AccessPolicy.IsAllowed(Actor("directeur"), Capability.PageView("not-a-page")));
        Assert.False(AccessPolicy.IsAllowed(Actor("censeur"), Capability.PageView("not-a-page")));
        Assert.True(AccessPolicy.IsAllowed(Actor("censeur"), Capability.PageView("Students-List.html")));
    }

    [Fact]
    public void PageViewIsAValueWithANormalizedPageId()
    {
        Assert.Equal(Capability.PageView("students-list"), Capability.PageView(" Students-List.html "));
        Assert.NotEqual(Capability.PageView("students-list"), Capability.PageView("students-register"));
        Assert.True(Capability.PageView("students-list").IsPageView);
        Assert.False(Capability.StudentsWrite.IsPageView);
        Assert.Equal("PageView(students-list)", Capability.PageView("Students-List.html").ToString());
    }

    [Fact]
    public void RequireReportsForbiddenForAMissingCapability()
    {
        AuthorizationException error = Assert.Throws<AuthorizationException>(
            () => AccessPolicy.Require(Actor("specialiste"), Capability.GradesWrite));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
    }
}
