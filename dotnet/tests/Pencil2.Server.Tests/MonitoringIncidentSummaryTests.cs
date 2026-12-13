using System.Globalization;
using System.Text;
using System.Text.Json;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringIncidentSummaryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);

    private const string Incident =
        """{"incident":"service","stage":"healthz,readyz","reason":"unreachable","severity":"failure","openedAtUtc":"2026-12-13T14:00:00Z","lastSeenAtUtc":"2026-12-13T14:05:00Z","recoveredAtUtc":null,"ackedAtUtc":null,"delivery":"accepted","attempts":1,"lastAttemptAtUtc":"2026-12-13T14:00:00Z","notice":"failure"}""";

    private static string Summary(string incidents) =>
        $$"""{"schema":1,"measuredAtUtc":"2026-12-13T15:00:00Z","completed":280,"expected":288,"longestGapSeconds":900,"coverageAvailable":true,"truncated":false,"incidents":[{{incidents}}]}""";

    [Fact]
    public async Task ContractExampleReadsAllFieldsAndIsNotStale()
    {
        IncidentSummary? summary = await ReadAsync(Summary(Incident));

        Assert.NotNull(summary);
        Assert.Equal(1, summary.Schema);
        Assert.Equal(Now, summary.MeasuredAtUtc);
        Assert.Equal(280, summary.Completed);
        Assert.Equal(288, summary.Expected);
        Assert.Equal(900, summary.LongestGapSeconds);
        Assert.True(summary.CoverageAvailable);
        Assert.False(summary.Truncated);
        Assert.False(summary.Stale);

        IncidentSummaryItem item = Assert.Single(summary.Incidents);
        Assert.Equal("service", item.Incident);
        Assert.Equal("healthz,readyz", item.Stage);
        Assert.Equal("unreachable", item.Reason);
        Assert.Equal("failure", item.Severity);
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 14, 0, 0, TimeSpan.Zero), item.OpenedAtUtc);
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 14, 5, 0, TimeSpan.Zero), item.LastSeenAtUtc);
        Assert.Null(item.RecoveredAtUtc);
        Assert.Null(item.AckedAtUtc);
        Assert.Equal("accepted", item.Delivery);
        Assert.Equal(1, item.Attempts);
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 14, 0, 0, TimeSpan.Zero), item.LastAttemptAtUtc);
        Assert.Equal("failure", item.Notice);
    }

    [Fact]
    public async Task RecoveredIncidentWithNullCoverageCountsReads()
    {
        string closed = Incident
            .Replace("\"recoveredAtUtc\":null", "\"recoveredAtUtc\":\"2026-12-13T14:20:00Z\"", StringComparison.Ordinal)
            .Replace("\"ackedAtUtc\":null", "\"ackedAtUtc\":\"2026-12-13T14:10:00Z\"", StringComparison.Ordinal)
            .Replace("\"notice\":\"failure\"", "\"notice\":\"recovery\"", StringComparison.Ordinal);
        string content = Summary(closed)
            .Replace("\"expected\":288", "\"expected\":null", StringComparison.Ordinal)
            .Replace("\"longestGapSeconds\":900", "\"longestGapSeconds\":null", StringComparison.Ordinal)
            .Replace("\"coverageAvailable\":true", "\"coverageAvailable\":false", StringComparison.Ordinal)
            .Replace("\"truncated\":false", "\"truncated\":true", StringComparison.Ordinal);

        IncidentSummary? summary = await ReadAsync(content);

        Assert.NotNull(summary);
        Assert.Null(summary.Expected);
        Assert.Null(summary.LongestGapSeconds);
        Assert.False(summary.CoverageAvailable);
        Assert.True(summary.Truncated);
        IncidentSummaryItem item = Assert.Single(summary.Incidents);
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 14, 20, 0, TimeSpan.Zero), item.RecoveredAtUtc);
        Assert.Equal(new DateTimeOffset(2026, 12, 13, 14, 10, 0, TimeSpan.Zero), item.AckedAtUtc);
        Assert.Equal("recovery", item.Notice);
    }

    [Fact]
    public async Task StaleOnlyAfterFifteenMinutes()
    {
        string atBoundary = Summary("").Replace(
            "2026-12-13T15:00:00Z", "2026-12-13T14:45:00Z", StringComparison.Ordinal);
        string pastBoundary = Summary("").Replace(
            "2026-12-13T15:00:00Z", "2026-12-13T14:44:59Z", StringComparison.Ordinal);

        Assert.False((await ReadAsync(atBoundary))!.Stale);
        Assert.True((await ReadAsync(pastBoundary))!.Stale);
        Assert.Empty((await ReadAsync(Summary("")))!.Incidents);
    }

    [Theory]
    [InlineData("\"schema\":1", "\"schema\":2")]
    [InlineData("\"schema\":1", "\"schema\":\"1\"")]
    [InlineData("\"schema\":1", "\"schema\":1.0")]
    [InlineData("\"measuredAtUtc\":\"2026-12-13T15:00:00Z\"", "\"measuredAtUtc\":\"2026-12-13T15:00:01Z\"")]
    [InlineData("\"measuredAtUtc\":\"2026-12-13T15:00:00Z\"", "\"measuredAtUtc\":\"2026-12-13T15:00:00+00:00\"")]
    [InlineData("\"measuredAtUtc\":\"2026-12-13T15:00:00Z\"", "\"measuredAtUtc\":\"2026-12-13T16:00:00+01:00\"")]
    [InlineData("\"measuredAtUtc\":\"2026-12-13T15:00:00Z\"", "\"measuredAtUtc\":\"2026-12-13 15:00:00Z\"")]
    [InlineData("\"completed\":280", "\"completed\":null")]
    [InlineData("\"completed\":280", "\"completed\":-1")]
    [InlineData("\"completed\":280", "\"completed\":1.5")]
    [InlineData("\"expected\":288", "\"expected\":-1")]
    [InlineData("\"longestGapSeconds\":900", "\"longestGapSeconds\":\"900\"")]
    [InlineData("\"coverageAvailable\":true", "\"coverageAvailable\":\"true\"")]
    [InlineData("\"truncated\":false,", "")]
    [InlineData("\"schema\":1", "\"schema\":1,\"schema\":1")]
    [InlineData("\"schema\":1", "\"schema\":1,\"stale\":false")]
    [InlineData("\"incidents\":[", "\"incidents\":null,\"unused\":[")]
    public async Task InvalidTopLevelRejectsWholeFile(string from, string to)
    {
        Assert.Null(await ReadAsync(Summary(Incident).Replace(from, to, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("\"incident\":\"service\"", "\"incident\":\"database\"")]
    [InlineData("\"stage\":\"healthz,readyz\"", "\"stage\":\"readyz,healthz\"")]
    [InlineData("\"stage\":\"healthz,readyz\"", "\"stage\":\"local-copy\"")]
    [InlineData("\"reason\":\"unreachable\"", "\"reason\":\"boom\"")]
    [InlineData("\"incident\":\"service\"", "\"incident\":\"backup-overrun\"")]
    [InlineData("\"severity\":\"failure\"", "\"severity\":\"info\"")]
    [InlineData("\"delivery\":\"accepted\"", "\"delivery\":\"sent\"")]
    [InlineData("\"notice\":\"failure\"", "\"notice\":\"opened\"")]
    [InlineData("\"attempts\":1", "\"attempts\":null")]
    [InlineData("\"attempts\":1", "\"attempts\":-1")]
    [InlineData("\"attempts\":1", "\"attempts\":1.5")]
    [InlineData("\"lastSeenAtUtc\":\"2026-12-13T14:05:00Z\"", "\"lastSeenAtUtc\":\"2026-12-13T13:59:59Z\"")]
    [InlineData("\"lastSeenAtUtc\":\"2026-12-13T14:05:00Z\"", "\"lastSeenAtUtc\":\"2026-12-13T15:00:01Z\"")]
    [InlineData("\"openedAtUtc\":\"2026-12-13T14:00:00Z\"", "\"openedAtUtc\":\"2026-12-13T15:00:00+01:00\"")]
    [InlineData("\"recoveredAtUtc\":null", "\"recoveredAtUtc\":\"2026-12-13T13:59:59Z\"")]
    [InlineData("\"ackedAtUtc\":null", "\"ackedAtUtc\":\"2026-12-13T13:59:59Z\"")]
    [InlineData("\"lastAttemptAtUtc\":\"2026-12-13T14:00:00Z\"", "\"lastAttemptAtUtc\":null,\"lastAttemptAtUtc\":\"2026-12-13T14:00:00Z\"")]
    [InlineData(",\"notice\":\"failure\"}", "}")]
    [InlineData("\"notice\":\"failure\"}", "\"notice\":\"failure\",\"note\":\"x\"}")]
    public async Task InvalidIncidentRejectsWholeFile(string from, string to)
    {
        string mutated = Incident.Replace(from, to, StringComparison.Ordinal);
        Assert.Null(await ReadAsync(Summary(mutated)));
    }

    [Fact]
    public async Task DuplicateOccurrenceRejectsWholeFile()
    {
        Assert.Null(await ReadAsync(Summary(Incident + "," + Incident)));
    }

    [Fact]
    public async Task IncidentCountIsCappedAt200()
    {
        static string Occurrences(int count)
        {
            var builder = new StringBuilder();
            for (int index = 0; index < count; index++)
            {
                if (index > 0)
                {
                    builder.Append(',');
                }

                string opened = Now.AddMinutes(-30 - index).ToString(
                    "yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                builder.Append(Incident
                    .Replace("2026-12-13T14:00:00Z", opened, StringComparison.Ordinal)
                    .Replace("2026-12-13T14:05:00Z", opened, StringComparison.Ordinal));
            }

            return builder.ToString();
        }

        Assert.Equal(200, (await ReadAsync(Summary(Occurrences(200))))!.Incidents.Count);
        Assert.Null(await ReadAsync(Summary(Occurrences(201))));
    }

    [Fact]
    public async Task FileSizeIsCappedAt256KiB()
    {
        string valid = Summary(Incident);
        Assert.NotNull(await ReadAsync(valid.PadRight(256 * 1024)));
        Assert.Null(await ReadAsync(valid.PadRight(256 * 1024 + 1)));
    }

    [Fact]
    public async Task MissingMalformedAndMisdirectedSourcesReadAsNull()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            Assert.Null(await IncidentSummaryReader.ReadAsync(
                directory.FullName, Now, CancellationToken.None));

            string path = Path.Combine(directory.FullName, "external-incidents.json");
            await File.WriteAllTextAsync(path, "not json");
            Assert.Null(await IncidentSummaryReader.ReadAsync(
                directory.FullName, Now, CancellationToken.None));

            await File.WriteAllTextAsync(path, "");
            Assert.Null(await IncidentSummaryReader.ReadAsync(
                directory.FullName, Now, CancellationToken.None));

            Assert.Null(await IncidentSummaryReader.ReadAsync(null, Now, CancellationToken.None));
            Assert.Null(await IncidentSummaryReader.ReadAsync("evidence", Now, CancellationToken.None));
            Assert.Null(await IncidentSummaryReader.ReadAsync("  ", Now, CancellationToken.None));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CallerCancellationPropagates()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory.FullName, "external-incidents.json"), Summary(Incident));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                IncidentSummaryReader.ReadAsync(
                    directory.FullName, Now, new CancellationToken(canceled: true)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SerializedShapeIsExactAndKeepsNulls()
    {
        string content = Summary(Incident).Replace(
            "\"expected\":288", "\"expected\":null", StringComparison.Ordinal);
        IncidentSummary summary = (await ReadAsync(content))!;

        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(summary));
        JsonElement root = json.RootElement;
        Assert.Equal(
            [
                "completed", "coverageAvailable", "expected", "incidents", "longestGapSeconds",
                "measuredAtUtc", "schema", "stale", "truncated"
            ],
            root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(JsonValueKind.Null, root.GetProperty("expected").ValueKind);

        JsonElement item = Assert.Single(root.GetProperty("incidents").EnumerateArray());
        Assert.Equal(
            [
                "ackedAtUtc", "attempts", "delivery", "incident", "lastAttemptAtUtc",
                "lastSeenAtUtc", "notice", "openedAtUtc", "reason", "recoveredAtUtc",
                "severity", "stage"
            ],
            item.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
    }

    private static async Task<IncidentSummary?> ReadAsync(string contents)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory.FullName, "external-incidents.json"), contents);
            return await IncidentSummaryReader.ReadAsync(directory.FullName, Now, CancellationToken.None);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
