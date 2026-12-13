using Pencil2.Application.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// ADR 0004: there is no per-account cycle assignment. Every stored role may
/// select every supported education cycle; a request may still only act inside
/// the cycle the session selected, and a missing session cycle fails closed.
/// </summary>
public sealed class CycleAccessTests
{
    private static readonly string[] SupportedCycles =
    [
        CycleCodes.Primary,
        CycleCodes.Collegial,
        CycleCodes.Qualifiant,
    ];

    private static ActorContext Actor(string role, string cycle) =>
        new(7, cycle, new HashSet<string>(StringComparer.Ordinal) { role });

    [Theory]
    [InlineData("directeur")]
    [InlineData("censeur")]
    [InlineData("surveillant")]
    [InlineData("specialiste")]
    public void EveryStoredRoleCanSelectEverySupportedCycleWithoutAssignments(string role)
    {
        foreach (string cycle in SupportedCycles)
        {
            CycleAccess.RequireActorCycle(Actor(role, cycle), cycle);
        }
    }

    [Theory]
    [InlineData("directeur")]
    [InlineData("censeur")]
    [InlineData("surveillant")]
    [InlineData("specialiste")]
    public void ActingOutsideTheSelectedCycleIsForbiddenForEveryRole(string role)
    {
        AuthorizationException ex = Assert.Throws<AuthorizationException>(
            () => CycleAccess.RequireActorCycle(Actor(role, CycleCodes.Collegial), CycleCodes.Qualifiant));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, ex.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ABlankRequestedCycleIsForbidden(string cycle)
    {
        AuthorizationException ex = Assert.Throws<AuthorizationException>(
            () => CycleAccess.RequireActorCycle(Actor(Roles.Directeur, CycleCodes.Collegial), cycle));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, ex.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AMissingSessionCycleReportsCycleRequired(string cycle)
    {
        AuthorizationException ex = Assert.Throws<AuthorizationException>(
            () => CycleAccess.RequireActorCycle(Actor(Roles.Directeur, cycle), CycleCodes.Collegial));
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, ex.Code);
        Assert.Equal(string.Empty, ex.Message);
    }

    [Fact]
    public void AuthorizationExceptionInheritsUserFacingException()
    {
        var ex = new AuthorizationException(AuthorizationErrorCodes.Forbidden, "forbidden");
        Assert.True(ex is UserFacingException);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, ex.Code);
        Assert.Equal("forbidden", ex.Message);
    }
}
