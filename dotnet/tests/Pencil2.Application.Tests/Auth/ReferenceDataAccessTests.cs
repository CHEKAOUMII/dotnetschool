// ADR 0004: page-access matrix for the reference-data page. No DB: fixed matrix only.
using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// settings-defaults (reference data) is a Directeur page under the fixed
/// four-role matrix; no other stored role and no retired slug may open it.
/// </summary>
public sealed class ReferenceDataAccessTests
{
    [Theory]
    [InlineData("directeur", true)]
    [InlineData("DIRECTEUR", true)]
    [InlineData("censeur", false)]
    [InlineData("surveillant", false)]
    [InlineData("specialiste", false)]
    [InlineData("principal", false)]
    [InlineData("admin", false)]
    [InlineData("developer", false)]
    [InlineData("teacher", false)]
    [InlineData("viewer", false)]
    [InlineData("supervisor", false)]
    public void SettingsDefaultsFollowTheFixedMatrix(string role, bool expected)
    {
        Assert.Equal(expected, PageAccess.CanAccessPage(role, "settings-defaults"));
    }

    [Fact]
    public void SettingsDefaultsIsDirecteurOnly()
    {
        IReadOnlyList<string> roles = PageAccess.GetEffectivePageRoles("settings-defaults");
        Assert.Equal(new[] { Roles.Directeur }, roles);
    }
}
