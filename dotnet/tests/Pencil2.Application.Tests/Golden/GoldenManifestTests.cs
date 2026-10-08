using System.IO;
using System.Text.Json;
using Xunit;

namespace Pencil2.Application.Tests.Golden;

public sealed class GoldenManifestTests
{
    [Fact]
    public void ManifestListsTenEnginesAnd1126Cases()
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
        Assert.Equal(1126, totalCases);
    }
}
