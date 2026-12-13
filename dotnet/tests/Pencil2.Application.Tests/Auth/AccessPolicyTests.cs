using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// ADR 0004: capability checks are least-privilege over the four stored roles.
/// Unknown, blank, retired and internal roles fail closed; mixed sets receive
/// the union of their stored roles only.
/// </summary>
public sealed class AccessPolicyTests
{
    private static ActorContext Actor(params string[] roles) =>
        new(7, "C", new HashSet<string>(roles, StringComparer.Ordinal));

    [Theory]
    [InlineData("directeur", true)]
    [InlineData("censeur", true)]
    [InlineData("surveillant", true)]
    [InlineData("specialiste", true)]
    [InlineData("DIRECTEUR", true)]
    [InlineData("admin", false)]
    [InlineData("principal", false)]
    [InlineData("supervisor", false)]
    [InlineData("teacher", false)]
    [InlineData("viewer", false)]
    [InlineData("developer", false)]
    [InlineData("owner", false)]
    [InlineData("", false)]
    public void StudentFilesWriteIsHeldByEveryStoredRole(string role, bool expected) =>
        Assert.Equal(expected, AccessPolicy.IsAllowed(Actor(role), Capability.StudentFilesWrite));

    [Theory]
    [InlineData("directeur", true)]
    [InlineData("censeur", true)]
    [InlineData("surveillant", true)]
    [InlineData("specialiste", true)]
    [InlineData("teacher", false)]
    [InlineData("viewer", false)]
    [InlineData("owner", false)]
    public void StudentsWriteIsHeldByEveryStoredRole(string role, bool expected) =>
        Assert.Equal(expected, AccessPolicy.IsAllowed(Actor(role), Capability.StudentsWrite));

    [Fact]
    public void AnEmptyRoleSetCannotWrite()
    {
        ActorContext actor = Actor();
        Assert.False(AccessPolicy.IsAllowed(actor, Capability.StudentFilesWrite));
        Assert.False(AccessPolicy.IsAllowed(actor, Capability.StudentsWrite));
        Assert.False(AccessPolicy.IsAllowed(actor, Capability.ImportWrite));
    }

    [Fact]
    public void AStoredRoleMixedWithARetiredSlugUsesOnlyTheStoredRole()
    {
        ActorContext actor = Actor("viewer", "specialiste");
        Assert.True(AccessPolicy.IsAllowed(actor, Capability.StudentFilesWrite));
        Assert.True(AccessPolicy.IsAllowed(actor, Capability.AbsenceLettersWrite));
        Assert.False(AccessPolicy.IsAllowed(actor, Capability.GradesWrite));

        ActorContext guardian = Actor("internal-guardian", "surveillant");
        Assert.True(AccessPolicy.IsAllowed(guardian, Capability.StudentsWrite));
        Assert.False(AccessPolicy.IsAllowed(guardian, Capability.ClassCouncilApprove));
    }

    [Theory]
    [InlineData("directeur", true)]
    [InlineData("DIRECTEUR", true)]
    [InlineData("censeur", false)]
    [InlineData("surveillant", false)]
    [InlineData("specialiste", false)]
    [InlineData("admin", false)]
    [InlineData("principal", false)]
    [InlineData("developer", false)]
    [InlineData("teacher", false)]
    [InlineData("viewer", false)]
    public void UserAdministrationRequiresTheDirecteur(string role, bool expected) =>
        Assert.Equal(expected, AccessPolicy.IsAllowed(Actor(role), Capability.UserAdmin));

    [Theory]
    [InlineData("directeur", true)]
    [InlineData("DIRECTEUR", true)]
    [InlineData("censeur", false)]
    [InlineData("surveillant", false)]
    [InlineData("specialiste", false)]
    [InlineData("admin", false)]
    [InlineData("principal", false)]
    [InlineData("developer", false)]
    [InlineData("", false)]
    public void RuleEditingIsDirecteurOnly(string role, bool expected) =>
        Assert.Equal(expected, AccessPolicy.IsAllowed(Actor(role), Capability.RuleEdit));

    [Theory]
    [InlineData("directeur", true)]
    [InlineData("censeur", false)]
    [InlineData("surveillant", false)]
    [InlineData("specialiste", false)]
    [InlineData("principal", false)]
    [InlineData("developer", false)]
    [InlineData("", false)]
    public void YearReopenIsDirecteurOnly(string role, bool expected) =>
        Assert.Equal(expected, AccessPolicy.IsAllowed(Actor(role), Capability.YearReopen));

    [Fact]
    public void CapabilityChecksIgnoreRoleCasingForStoredRoles()
    {
        Assert.True(AccessPolicy.IsAllowed(Actor("DiReCtEuR"), Capability.UserAdmin));
        Assert.True(AccessPolicy.IsAllowed(Actor("SuRvEiLlAnT"), Capability.GradesWrite));
        Assert.False(AccessPolicy.IsAllowed(Actor("TeAcHeR"), Capability.GradesWrite));
        Assert.False(AccessPolicy.IsAllowed(Actor("ADMIN"), Capability.UserAdmin));
    }

    [Fact]
    public void RequireReportsStableCodesWithoutBuildingProse()
    {
        AuthorizationException write = Assert.Throws<AuthorizationException>(
            () => AccessPolicy.Require(Actor("specialiste"), Capability.GradesWrite));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, write.Code);
        Assert.Equal(string.Empty, write.Message);

        AuthorizationException admin = Assert.Throws<AuthorizationException>(
            () => AccessPolicy.Require(Actor("censeur"), Capability.UserAdmin));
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
