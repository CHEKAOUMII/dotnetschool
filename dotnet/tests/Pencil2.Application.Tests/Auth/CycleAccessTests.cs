using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>M2: a cycle-access set that was not loaded must not grant access.</summary>
public sealed class CycleAccessTests
{
    [Fact]
    public void RestrictedRoleWithUnloadedSetIsForbidden()
    {
        CycleAccess.CycleAccessException ex = Assert.Throws<CycleAccess.CycleAccessException>(() =>
            CycleAccess.AssertCycleAuthorized(Roles.Teacher, authorizedCodes: null, "college"));

        Assert.Equal(CycleAccess.ErrorCodes.Forbidden, ex.Code);
    }

    [Fact]
    public void RestrictedRoleWithEmptySetIsForbidden()
    {
        CycleAccess.CycleAccessException ex = Assert.Throws<CycleAccess.CycleAccessException>(() =>
            CycleAccess.AssertCycleAuthorized(Roles.Teacher, new HashSet<string>(), "college"));

        Assert.Equal(CycleAccess.ErrorCodes.Forbidden, ex.Code);
    }

    [Fact]
    public void RestrictedRoleWithMatchingSetIsAllowed() =>
        Assert.Equal("college",
            CycleAccess.AssertCycleAuthorized(Roles.Teacher, new HashSet<string> { "college" }, " college "));

    [Theory]
    [InlineData(Roles.Admin)]
    [InlineData(Roles.Principal)]
    [InlineData(Roles.Developer)]
    public void FullAccessRolesAreUnaffectedByANullSet(string role) =>
        Assert.Equal("college", CycleAccess.AssertCycleAuthorized(role, authorizedCodes: null, "college"));

    [Fact]
    public void RestrictedRoleWithAnotherCycleIsForbidden() =>
        Assert.Throws<CycleAccess.CycleAccessException>(() =>
            CycleAccess.AssertCycleAuthorized(Roles.Teacher, new HashSet<string> { "qualifiant" }, "college"));

    [Fact]
    public void CycleAccessExceptionInheritsUserFacingException()
    {
        var ex = new CycleAccess.CycleAccessException(CycleAccess.ErrorCodes.Forbidden, "forbidden");
        Assert.True(ex is Pencil2.Domain.Common.UserFacingException);
        Assert.Equal(CycleAccess.ErrorCodes.Forbidden, ex.Code);
        Assert.Equal("forbidden", ex.Message);
    }
}
