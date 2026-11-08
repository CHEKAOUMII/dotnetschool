using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

public sealed class GoldenManifestTests
{
    [Fact]
    public void ManifestListsTenEnginesAnd1128Cases()
    {
        string path = Path.Combine("fixtures", "golden", "manifest.json");
        Assert.True(File.Exists(path), "Run dotnet/tools/GoldenGen (npm run gen) to emit fixtures.");
        using FileStream stream = File.OpenRead(path);
        using JsonDocument manifest = JsonDocument.Parse(stream);
        JsonElement engines = manifest.RootElement.GetProperty("engines");
        int engineCount = 0;
        int totalCases = 0;
        foreach (JsonProperty engine in engines.EnumerateObject())
        {
            engineCount++;
            Assert.False(engine.Value.GetProperty("skipped").GetBoolean());
            totalCases += engine.Value.GetProperty("cases").GetInt32();
        }

        Assert.Equal(10, engineCount);
        Assert.Equal(1128, totalCases);
    }

    /// <summary>
    /// C2: every fixture is pinned by SHA-256. Editing a fixture without
    /// regenerating the manifest now fails CI instead of silently changing the
    /// reference answer.
    /// </summary>
    [Fact]
    public void ManifestPinsEveryFixtureBySha256()
    {
        string root = Path.Combine("fixtures", "golden");
        using FileStream stream = File.OpenRead(Path.Combine(root, "manifest.json"));
        using JsonDocument manifest = JsonDocument.Parse(stream);
        JsonElement engines = manifest.RootElement.GetProperty("engines");
        int pinned = 0;
        foreach (JsonProperty engine in engines.EnumerateObject())
        {
            JsonElement value = engine.Value;
            if (value.GetProperty("skipped").GetBoolean())
            {
                continue;
            }

            string file = value.GetProperty("file").GetString() ?? string.Empty;
            string expected = value.GetProperty("sha256").GetString() ?? string.Empty;
            string path = Path.Combine(root, file);
            Assert.True(File.Exists(path), $"missing fixture {file}");

            byte[] bytes = File.ReadAllBytes(path);
            string actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Assert.True(
                string.Equals(expected, actual, StringComparison.Ordinal),
                $"{file} hash {actual} does not match the manifest; regenerate the fixtures.");
            pinned++;
        }

        Assert.Equal(10, pinned);
    }

    [Fact]
    public void DivergencesAreNotRecordedAsAGeneratedEngine()
    {
        string path = Path.Combine("fixtures", "golden", "permissions.divergences.json");
        Assert.True(File.Exists(path));
        using JsonDocument divergences = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal("permissions", divergences.RootElement.GetProperty("engine").GetString());
        Assert.Equal(3, divergences.RootElement.GetProperty("canAccessPage").GetArrayLength());
        // 3 original divergences plus the new absence-daily page for each of the 13 roles
        // (absence-import-plan.md C3; the page has no Electron counterpart).
        Assert.Equal(16, divergences.RootElement.GetProperty("getAllowedPages").GetArrayLength());
    }
}
