using System.Text.Json;
using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

/// <summary>
/// Historical Electron golden fixture (<c>fixtures/golden/permissions.json</c>)
/// kept as evidence of the pre-ADR-0004 matrix. The runtime no longer serves
/// those roles: <see cref="PageAccess"/> answers only the fixed four-role
/// matrix, so the fixture cases are checked as history (the fixture still
/// denies settings-defaults to the former principal roles) while runtime
/// behavior is asserted against the approved four-role sets in
/// <see cref="Auth.FourSchoolRolesExpectedPermissions"/>.
/// </summary>
public sealed class PermissionsParityTests
{
    private static readonly string[] LegacyRoles =
    [
        "admin", "principal", "director", "staff", "supervisor",
        "external-guardian", "internal-guardian", "educational-specialist",
        "social-specialist", "teacher", "viewer", "admin-assistant", "developer",
    ];

    [Theory]
    [InlineData("directeur")]
    [InlineData("censeur")]
    [InlineData("surveillant")]
    [InlineData("specialiste")]
    public void RuntimeAllowedPagesMatchTheApprovedFourRoleSets(string role)
    {
        Assert.Equal(
            Auth.FourSchoolRolesExpectedPermissions.PagesFor(role).OrderBy(static p => p, StringComparer.Ordinal),
            PageAccess.GetAllowedPages(role).OrderBy(static p => p, StringComparer.Ordinal));
    }

    [Fact]
    public void LegacyFixtureRolesAreRetiredAtRuntime()
    {
        foreach (string role in LegacyRoles)
        {
            Assert.Empty(PageAccess.GetAllowedPages(role));
            Assert.False(PageAccess.CanAccessPage(role, "index"));
            Assert.False(PageAccess.CanAccessPage(role, "settings-users"));
            Assert.False(PageAccess.CanAccessPage(role, "settings-defaults"));
        }
    }

    /// <summary>
    /// C2/D2 history check: the checked-in fixture is the Electron baseline and
    /// still denies settings-defaults to principal/director/staff. Asserting the
    /// fixture bytes (not runtime behavior) keeps the baseline honest.
    /// </summary>
    [Fact]
    public void GoldenFixtureStillDeniesSettingsDefaultsToTheThreeRoles()
    {
        using JsonDocument fixture = LoadFixture("permissions.json");
        string[] roles = ["principal", "director", "staff"];
        int checkedCases = 0;
        foreach (JsonElement kase in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            JsonElement input = kase.GetProperty("input");
            string? page = GetOptionalString(input, "page");
            string? role = GetOptionalString(input, "role");
            if (role is null || !roles.Contains(role, StringComparer.Ordinal))
            {
                continue;
            }

            if (FnName(input) is null && page == "settings-defaults")
            {
                Assert.False(
                    kase.GetProperty("output").GetBoolean(),
                    $"fixture grants settings-defaults to {role}");
                checkedCases++;
            }
            else if (FnName(input) == "getAllowedPages")
            {
                foreach (JsonElement granted in kase.GetProperty("output").EnumerateArray())
                {
                    Assert.NotEqual("settings-defaults", granted.GetString());
                }

                checkedCases++;
            }
        }

        Assert.Equal(6, checkedCases);
    }

    private static JsonDocument LoadFixture(string fileName)
    {
        string path = Path.Combine("fixtures", "golden", fileName);
        Assert.True(File.Exists(path), "Run dotnet/tools/GoldenGen (npm run gen) to emit fixtures.");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    private static string? FnName(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return input.TryGetProperty("fn", out JsonElement fn) ? fn.GetString() : null;
    }

    private static string? GetOptionalString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!element.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        return value.GetRawText();
    }
}
