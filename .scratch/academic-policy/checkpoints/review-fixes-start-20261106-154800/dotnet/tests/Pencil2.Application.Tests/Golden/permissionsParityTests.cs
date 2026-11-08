using System.Globalization;
using System.Text.Json;
using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

// Parity with main/auth/permissions.js via fixtures/golden/permissions.json
// (F13 GoldenGen: canAccessPage(role, page) plus getAllowedPages(role),
// code defaults only — no page_role_access overrides in the gen context).
// The fixture is byte-identical to the generator output. Product decisions
// (settings-defaults for principal/director/staff, decision D2) live in
// fixtures/golden/permissions.divergences.json and are applied here.
public sealed class PermissionsParityTests
{
    [Fact]
    public void CanAccessPageMatchesGoldenFixture()
    {
        using JsonDocument fixture = LoadFixture("permissions.json");
        using JsonDocument divergences = LoadFixture("permissions.divergences.json");
        Assert.Equal("permissions", fixture.RootElement.GetProperty("engine").GetString());
        int index = 0;
        int checkedCases = 0;
        foreach (JsonElement kase in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            JsonElement input = kase.GetProperty("input");
            if (FnName(input) is not null)
            {
                index++;
                continue;
            }

            string? role = GetOptionalString(input, "role");
            string? page = GetOptionalString(input, "page");
            bool expected = ApplyCanAccessOverride(
                divergences, role, page, kase.GetProperty("output").GetBoolean());
            bool actual = PageAccess.CanAccessPage(role, page);
            Assert.True(expected == actual, CaseMessage(index, role, page, expected, actual));
            checkedCases++;
            index++;
        }

        Assert.Equal(658, checkedCases);
    }

    [Fact]
    public void GetAllowedPagesMatchesGoldenFixture()
    {
        using JsonDocument fixture = LoadFixture("permissions.json");
        using JsonDocument divergences = LoadFixture("permissions.divergences.json");
        Assert.Equal("permissions", fixture.RootElement.GetProperty("engine").GetString());
        int index = 0;
        int checkedCases = 0;
        foreach (JsonElement kase in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            JsonElement input = kase.GetProperty("input");
            string? fn = FnName(input);
            if (fn is null)
            {
                index++;
                continue;
            }

            Assert.True(string.Equals(fn, "getAllowedPages", StringComparison.Ordinal), UnknownFnMessage(index, fn));
            string? role = GetOptionalString(input, "role");
            List<string> expected = new();
            foreach (JsonElement page in kase.GetProperty("output").EnumerateArray())
            {
                expected.Add(page.GetString() ?? string.Empty);
            }

            ApplyAllowedPagesOverrides(divergences, role, expected);
            IReadOnlyList<string> actual = PageAccess.GetAllowedPages(role);
            Assert.True(expected.SequenceEqual(actual, StringComparer.Ordinal), AllowedPagesMessage(index, role, expected, actual));
            checkedCases++;
            index++;
        }

        Assert.Equal(14, checkedCases);
    }

    /// <summary>
    /// C2/D2: the checked-in fixture is the Electron baseline, not a port of
    /// it. Product grants belong in the divergences file, never in the fixture.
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

    private static bool ApplyCanAccessOverride(
        JsonDocument divergences, string? role, string? page, bool expected)
    {
        foreach (JsonElement item in divergences.RootElement.GetProperty("canAccessPage").EnumerateArray())
        {
            if (string.Equals(item.GetProperty("role").GetString(), role, StringComparison.Ordinal)
                && string.Equals(item.GetProperty("page").GetString(), page, StringComparison.Ordinal))
            {
                return item.GetProperty("output").GetBoolean();
            }
        }

        return expected;
    }

    private static void ApplyAllowedPagesOverrides(
        JsonDocument divergences, string? role, List<string> pages)
    {
        foreach (JsonElement item in divergences.RootElement.GetProperty("getAllowedPages").EnumerateArray())
        {
            if (!string.Equals(item.GetProperty("role").GetString(), role, StringComparison.Ordinal))
            {
                continue;
            }

            string page = item.GetProperty("add").GetString() ?? string.Empty;
            string before = item.GetProperty("before").GetString() ?? string.Empty;
            int index = pages.IndexOf(before);
            Assert.True(index >= 0, $"divergence anchor '{before}' missing for role {role}");
            pages.Insert(index, page);
        }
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

    private static string CaseMessage(int index, string? role, string? page, bool expected, bool actual)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "permissions case {0}: CanAccessPage(role={1}, page={2}) expected {3} but was {4}.",
            index,
            role ?? "<null>",
            page ?? "<null>",
            expected,
            actual);
    }

    private static string AllowedPagesMessage(int index, string? role, List<string> expected, IReadOnlyList<string> actual)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "permissions case {0}: GetAllowedPages(role={1}) expected [{2}] but was [{3}].",
            index,
            role ?? "<null>",
            string.Join(",", expected),
            string.Join(",", actual));
    }

    private static string UnknownFnMessage(int index, string? fn)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "permissions case {0}: unknown fn probe '{1}'.",
            index,
            fn ?? "<null>");
    }
}
