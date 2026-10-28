using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// D-RF2: capability checks are least-privilege. Unknown and empty role sets
/// fail closed; mixed sets receive the union; aliases resolve to principal.
/// </summary>
public sealed class AccessPolicyTests
{
    private static ActorContext Actor(params string[] roles) =>
        new(7, "C", new HashSet<string>(roles, StringComparer.Ordinal));

    [Theory]
    [InlineData("admin", true)]
    [InlineData("principal", true)]
    [InlineData("director", true)]
    [InlineData("staff", true)]
    [InlineData("supervisor", true)]
    [InlineData("external-guardian", true)]
    [InlineData("internal-guardian", true)]
    [InlineData("admin-assistant", true)]
    [InlineData("educational-specialist", true)]
    [InlineData("social-specialist", true)]
    [InlineData("teacher", true)]
    [InlineData("developer", true)]
    [InlineData("viewer", false)]
    [InlineData("VIEWER", false)]
    [InlineData("owner", false)]
    public void StudentFilesWriteMatchesTheNonViewerStaffRule(string role, bool expected)
    {
        Assert.Equal(expected, AccessPolicy.IsAllowed(Actor(role), Capability.StudentFilesWrite));
    }

    [Theory]
    [InlineData("admin", true)]
    [InlineData("principal", true)]
    [InlineData("director", true)]
    [InlineData("staff", true)]
    [InlineData("supervisor", true)]
    [InlineData("external-guardian", true)]
    [InlineData("admin-assistant", true)]
    [InlineData("internal-guardian", false)]
    [InlineData("educational-specialist", false)]
    [InlineData("teacher", false)]
    [InlineData("viewer", false)]
    [InlineData("developer", true)]
    [InlineData("owner", false)]
    public void StudentsWriteIsLimitedToTheRegisterRoles(string role, bool expected)
    {
        Assert.Equal(expected, AccessPolicy.IsAllowed(Actor(role), Capability.StudentsWrite));
    }

    [Fact]
    public void AnEmptyRoleSetCannotWrite()
    {
        ActorContext actor = Actor();
        Assert.False(AccessPolicy.IsAllowed(actor, Capability.StudentFilesWrite));
        Assert.False(AccessPolicy.IsAllowed(actor, Capability.StudentsWrite));
        Assert.False(AccessPolicy.IsAllowed(actor, Capability.ImportWrite));
    }

    [Fact]
    public void AViewerMixedWithAnotherRoleCanUseThatRole()
    {
        ActorContext actor = Actor("viewer", "teacher");
        Assert.True(AccessPolicy.IsAllowed(actor, Capability.StudentFilesWrite));
        Assert.True(AccessPolicy.IsAllowed(actor, Capability.GradesWrite));
        Assert.False(AccessPolicy.IsAllowed(actor, Capability.StudentsWrite));
    }

    [Theory]
    [InlineData("admin", true)]
    [InlineData("ADMIN", true)]
    [InlineData("developer", true)]
    [InlineData("principal", false)]
    [InlineData("director", false)]
    [InlineData("staff", false)]
    [InlineData("teacher", false)]
    [InlineData("viewer", false)]
    public void UserAdministrationRequiresAnAdminCapability(string role, bool expected)
    {
        Assert.Equal(expected, AccessPolicy.IsAllowed(Actor(role), Capability.UserAdmin));
    }

    [Theory]
    [InlineData("admin", true)]
    [InlineData("ADMIN", true)]
    [InlineData("principal", true)]
    [InlineData("director", true)]
    [InlineData("staff", true)]
    [InlineData("developer", true)]
    [InlineData("supervisor", false)]
    [InlineData("teacher", false)]
    [InlineData("viewer", false)]
    [InlineData("", false)]
    public void RuleEditingAllowsAdminPrincipalAndDeveloper(string role, bool expected)
    {
        Assert.Equal(expected, AccessPolicy.IsAllowed(Actor(role), Capability.RuleEdit));
    }

    [Theory]
    [InlineData("admin", true)]
    [InlineData("ADMIN", true)]
    [InlineData("principal", true)]
    [InlineData("developer", true)]
    [InlineData("supervisor", false)]
    [InlineData("teacher", false)]
    [InlineData("viewer", false)]
    [InlineData("", false)]
    public void YearReopenIsGrantedToPrincipal(string role, bool expected)
    {
        Assert.Equal(expected, AccessPolicy.IsAllowed(Actor(role), Capability.YearReopen));
    }

    [Fact]
    public void CapabilityChecksIgnoreRoleCasing()
    {
        Assert.True(AccessPolicy.IsAllowed(Actor("AdMiN"), Capability.UserAdmin));
        Assert.True(AccessPolicy.IsAllowed(Actor("TeAcHeR"), Capability.GradesWrite));
        Assert.False(AccessPolicy.IsAllowed(Actor("VieWeR"), Capability.GradesWrite));
    }

    [Fact]
    public void RequireReportsStableCodesWithoutBuildingProse()
    {
        AuthorizationException write = Assert.Throws<AuthorizationException>(
            () => AccessPolicy.Require(Actor("viewer"), Capability.GradesWrite));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, write.Code);
        Assert.Equal(string.Empty, write.Message);

        AuthorizationException admin = Assert.Throws<AuthorizationException>(
            () => AccessPolicy.Require(Actor("principal"), Capability.UserAdmin));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, admin.Code);
        Assert.Equal(string.Empty, admin.Message);

        AuthorizationException cycle = Assert.Throws<AuthorizationException>(
            () => AccessPolicy.RequireCycle(new ActorContext(7, " ", new HashSet<string>())));
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, cycle.Code);
        Assert.Equal(string.Empty, cycle.Message);
    }

    [Fact]
    public void RequireCycleReturnsTheTrimmedSessionCycle()
    {
        Assert.Equal("C", AccessPolicy.RequireCycle(new ActorContext(7, " C ", new HashSet<string>())));
    }

    [Fact]
    public void AuthorizationExceptionInheritsUserFacingException()
    {
        var ex = new AuthorizationException(AuthorizationErrorCodes.Forbidden, "forbidden");
        Assert.True(ex is Pencil2.Domain.Common.UserFacingException);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, ex.Code);
        Assert.Equal("forbidden", ex.Message);
    }
}
