using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>Task 9: one policy table for every role rule (Electron handleRead/handleWrite parity).</summary>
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
    [InlineData("owner", true)]
    public void WriteMatchesTheLegacyNonViewerRule(string role, bool expected)
    {
        Assert.Equal(expected, AccessPolicy.IsAllowed(Actor(role), Permission.Write));
        Assert.Equal(expected, AccessPolicy.IsAllowed(Actor(role), Permission.ImportWrite));
    }

    [Fact]
    public void AnEmptyRoleSetCannotWrite()
    {
        ActorContext actor = Actor();
        Assert.False(AccessPolicy.IsAllowed(actor, Permission.Write));
        Assert.False(AccessPolicy.IsAllowed(actor, Permission.ImportWrite));
        Assert.False(AccessPolicy.HasWriteRole(null));
        Assert.False(AccessPolicy.HasWriteRole(new HashSet<string>()));
    }

    [Fact]
    public void AViewerMixedWithAnotherRoleCanWrite()
    {
        ActorContext actor = Actor("viewer", "teacher");
        Assert.True(AccessPolicy.IsAllowed(actor, Permission.Write));
        Assert.True(AccessPolicy.HasWriteRole(actor.Roles));
    }

    [Theory]
    [InlineData("admin", true)]
    [InlineData("ADMIN", true)]
    [InlineData("principal", false)]
    [InlineData("director", false)]
    [InlineData("staff", false)]
    [InlineData("teacher", false)]
    [InlineData("viewer", false)]
    [InlineData("developer", false)]
    public void AdminOperationsRequireTheAdminRole(string role, bool expected)
    {
        ActorContext actor = Actor(role);
        Assert.Equal(expected, AccessPolicy.IsAllowed(actor, Permission.Admin));
        Assert.Equal(expected, AccessPolicy.IsAllowed(actor, Permission.UserAdmin));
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
        ActorContext actor = Actor(role);
        Assert.Equal(expected, AccessPolicy.IsAllowed(actor, Permission.RuleEdit));
    }

    [Fact]
    public void ReadIsOpenToEveryAuthenticatedRoleSet()
    {
        Assert.True(AccessPolicy.IsAllowed(Actor(), Permission.Read));
        Assert.True(AccessPolicy.IsAllowed(Actor("viewer"), Permission.Read));
        Assert.True(AccessPolicy.IsAllowed(Actor("teacher", "viewer"), Permission.Read));
    }

    [Fact]
    public void AdminAndWriteChecksIgnoreRoleCasing()
    {
        Assert.True(AccessPolicy.IsAllowed(Actor("AdMiN"), Permission.Admin));
        Assert.False(AccessPolicy.IsAllowed(Actor("VieWeR"), Permission.Write));
    }

    [Fact]
    public void RequireReportsStableCodesAndMessages()
    {
        AuthorizationException write = Assert.Throws<AuthorizationException>(
            () => AccessPolicy.Require(Actor("viewer"), Permission.Write));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, write.Code);
        Assert.Equal("This operation requires a non-viewer role.", write.Message);

        AuthorizationException admin = Assert.Throws<AuthorizationException>(
            () => AccessPolicy.Require(Actor("principal"), Permission.UserAdmin));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, admin.Code);
        Assert.Equal("This operation requires the admin role.", admin.Message);

        AuthorizationException cycle = Assert.Throws<AuthorizationException>(
            () => AccessPolicy.RequireCycle(new ActorContext(7, " ", new HashSet<string>())));
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, cycle.Code);
        Assert.Equal("السلك التعليمي غير محدد لهذه العملية", cycle.Message);
    }

    [Fact]
    public void RequireCycleReturnsTheTrimmedSessionCycle()
    {
        Assert.Equal("C", AccessPolicy.RequireCycle(new ActorContext(7, " C ", new HashSet<string>())));
    }
}
