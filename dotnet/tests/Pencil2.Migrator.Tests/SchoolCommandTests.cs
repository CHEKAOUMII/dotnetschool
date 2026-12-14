using System.Globalization;
using System.Text.Json;
using Pencil2.Migrator.Schools;
using Xunit;

namespace Pencil2.Migrator.Tests;

public sealed class SchoolCommandTests
{
    internal static SchoolManifest Example() => new(Guid.NewGuid(), Guid.NewGuid(), " demo-١٢ ",
        "Synthetic A", "CODE-A", "2026/2027", "directeur", "operator-a", "Pilot", "Training");

    [Fact]
    public async Task PlanNeedsNoConnectionsAndOmitsPersonalFields()
    {
        var manifest = Example();
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(manifest));
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(0, await SchoolCommand.RunAsync(["plan", "--manifest", path], output, TextWriter.Null));
            using var report = JsonDocument.Parse(output.ToString());
            Assert.Equal("DEMO-12", report.RootElement.GetProperty("Code").GetString());
            Assert.Equal(manifest.DatabaseName, report.RootElement.GetProperty("DatabaseName").GetString());
            Assert.True(report.RootElement.GetProperty("dryRun").GetBoolean());
            Assert.Equal(8, report.RootElement.GetProperty("steps").GetArrayLength());
            Assert.False(report.RootElement.TryGetProperty("Director", out _));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task SecretOptionsAreRejectedWithoutEchoingTheValue()
    {
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(2, await SchoolCommand.RunAsync(["provision", "--password", "marker-123"], TextWriter.Null, error));
        Assert.DoesNotContain("marker-123", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ManifestRejectsProductionUnknownKeysDuplicateKeysAndInvalidYears()
    {
        var example = Example();
        string json = JsonSerializer.Serialize(example);
        Assert.Throws<InvalidDataException>(() => SchoolManifest.Parse(JsonSerializer.Serialize(example with { Kind = "Production" })));
        Assert.Throws<InvalidDataException>(() => SchoolManifest.Parse(JsonSerializer.Serialize(example with { Year = "2026/2030" })));
        Assert.Throws<JsonException>(() => SchoolManifest.Parse(json.Insert(1, "\"Password\":\"marker\",")));
        Assert.Throws<JsonException>(() => SchoolManifest.Parse(json.Insert(1, "\"Kind\":\"Demo\",")));
    }
}
