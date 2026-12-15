using System.Text.Json;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringReleasesTests
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Started = new(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ValidEvidenceIsReadWithServerFields()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "release-history.json"),
                """{"schema":1,"events":[{"atUtc":"2026-12-12T03:00:00Z","action":"activate","outcome":"healthy","fromImage":"0123456789ab","toImage":"fedcba987654"},{"atUtc":"2026-12-11T03:00:00Z","action":"rollback","outcome":"restored","fromImage":"fedcba987654","toImage":"0123456789ab"}]}""");

            MonitoringReleasesSummary summary = await ReadAsync(directory.FullName, "0.2.0");

            Assert.False(string.IsNullOrWhiteSpace(summary.ServerVersion));
            Assert.Equal("0.2.0", summary.MinClientVersion);
            Assert.Equal(Started, summary.StartedAtUtc);
            IReadOnlyList<ReleaseEventSummary> events =
                Assert.IsAssignableFrom<IReadOnlyList<ReleaseEventSummary>>(summary.Events);
            Assert.Equal(2, events.Count);
            Assert.Equal("activate", events[0].Action);
            Assert.Equal("healthy", events[0].Outcome);
            Assert.Equal("0123456789ab", events[0].FromImage);
            Assert.Equal("rollback", events[1].Action);

            using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(summary, WebJson));
            Assert.Equal(
                ["events", "minClientVersion", "serverVersion", "startedAtUtc"],
                json.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AbsentEvidenceKeepsServerFieldsWithNullEvents()
    {
        MonitoringReleasesSummary summary = await ReadAsync(null, "  ");
        Assert.False(string.IsNullOrWhiteSpace(summary.ServerVersion));
        Assert.Null(summary.MinClientVersion);
        Assert.Equal(Started, summary.StartedAtUtc);
        Assert.Null(summary.Events);
    }

    [Theory]
    [InlineData("""{"schema":2,"events":[]}""")]
    [InlineData("""{"schema":1,"events":[],"extra":1}""")]
    [InlineData("""{"schema":1,"events":[{"atUtc":"2026-12-13T03:00:00Z","action":"activate","outcome":"healthy","fromImage":"0123456789ab","toImage":"fedcba987654"}]}""")]
    [InlineData("""{"schema":1,"events":[{"atUtc":"2026-12-12T03:00:00Z","action":"deploy","outcome":"healthy","fromImage":"0123456789ab","toImage":"fedcba987654"}]}""")]
    [InlineData("""{"schema":1,"events":[{"atUtc":"2026-12-12T03:00:00Z","action":"activate","outcome":"ok","fromImage":"0123456789ab","toImage":"fedcba987654"}]}""")]
    [InlineData("""{"schema":1,"events":[{"atUtc":"2026-12-12T03:00:00Z","action":"activate","outcome":"healthy","fromImage":"0123456789AB","toImage":"fedcba987654"}]}""")]
    [InlineData("""{"schema":1,"events":[{"atUtc":"2026-12-12T03:00:00Z","action":"activate","outcome":"healthy","fromImage":"0123456789ab","toImage":"fedcba98765"}]}""")]
    [InlineData("""{"schema":1,"events":[{"atUtc":"2026-12-12T03:00:00+00:00","action":"activate","outcome":"healthy","fromImage":"0123456789ab","toImage":"fedcba987654"}]}""")]
    [InlineData("""{"schema":1,"events":[{"atUtc":"2026-12-12T03:00:00Z","action":"activate","outcome":"healthy","fromImage":"0123456789ab","toImage":"fedcba987654","host":"x"}]}""")]
    public async Task InvalidEvidenceBecomesNullEvents(string contents)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "release-history.json"), contents);
            MonitoringReleasesSummary summary = await ReadAsync(directory.FullName, "0.2.0");
            Assert.Null(summary.Events);
            Assert.False(string.IsNullOrWhiteSpace(summary.ServerVersion));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DuplicateAndUnsortedEventsAreRejected()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            const string one = """{"atUtc":"2026-12-12T03:00:00Z","action":"activate","outcome":"healthy","fromImage":"0123456789ab","toImage":"fedcba987654"}""";
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "release-history.json"),
                $$"""{"schema":1,"events":[{{one}},{{one}}]}""");
            Assert.Null((await ReadAsync(directory.FullName, "0.2.0")).Events);

            const string older = """{"atUtc":"2026-12-11T03:00:00Z","action":"rollback","outcome":"restored","fromImage":"fedcba987654","toImage":"0123456789ab"}""";
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "release-history.json"),
                $$"""{"schema":1,"events":[{{older}},{{one}}]}""");
            Assert.Null((await ReadAsync(directory.FullName, "0.2.0")).Events);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static Task<MonitoringReleasesSummary> ReadAsync(string? directory, string? minClientVersion) =>
        MonitoringReleasesReader.ReadAsync(directory, minClientVersion, Started, Now, CancellationToken.None);
}
