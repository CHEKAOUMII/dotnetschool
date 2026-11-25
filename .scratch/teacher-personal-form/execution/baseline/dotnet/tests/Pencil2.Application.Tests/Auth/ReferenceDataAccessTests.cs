// Task 7: page-access matrix for the reference-data page. No DB: code defaults only.
using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// settings-defaults (reference data) is granted to the school principal by product
/// decision (docs/reference-data-core-plan.md, Task 7); admin/developer keep bypassing.
/// </summary>
public sealed class ReferenceDataAccessTests
{
    [Theory]
    [InlineData("principal", true)]
    [InlineData("director", true)]
    [InlineData("staff", true)]
    [InlineData("admin", true)]
    [InlineData("developer", true)]
    [InlineData("teacher", false)]
    [InlineData("viewer", false)]
    [InlineData("supervisor", false)]
    public void SettingsDefaultsFollowsTheReferenceDataRoleMatrix(string role, bool expected)
    {
        Assert.Equal(expected, PageAccess.CanAccessPage(role, "settings-defaults"));
    }

    [Fact]
    public void SettingsDefaultsDefaultsToPrincipalOnly()
    {
        IReadOnlyList<string> roles = PageAccess.GetEffectivePageRoles("settings-defaults");
        Assert.Equal(new[] { Roles.Principal }, roles);
    }
}
