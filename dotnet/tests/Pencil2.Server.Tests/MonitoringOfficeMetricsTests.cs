using System.Text.Json;
using Pencil2.Contracts;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringOfficeMetricsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly Version V1 = new(1, 0, 0);

    private static OfficeReport Report(Guid installation, params OfficeSample[] samples) =>
        new(installation, samples);

    private static OfficeSample Sample(OfficeScreen screen, OfficeMetric metric, int durationMs = 0) =>
        new(screen, metric, durationMs);

    [Fact]
    public void EmptySummaryReportsUnknownPresenceWithExactJsonContract()
    {
        var clock = new FakeClock(Start);
        var metrics = new OfficeMetrics(clock);

        OfficeSummary summary = metrics.Read();
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(summary, JsonSerializerOptions.Web));
        JsonElement root = json.RootElement;

        Assert.Equal(
            [
                "measuredAtUtc", "activeOffices", "activeSessions", "peakOffices",
                "rejectedVersions", "versions", "reconnections", "screens"
            ],
            root.EnumerateObject().Select(property => property.Name).ToArray());
        Assert.Equal(Start, root.GetProperty("measuredAtUtc").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("activeOffices").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("activeSessions").ValueKind);
        Assert.Equal(0, root.GetProperty("peakOffices").GetInt64());
        Assert.Equal(0, root.GetProperty("rejectedVersions").GetInt64());
        Assert.Equal(0, root.GetProperty("reconnections").GetInt64());
        Assert.Empty(root.GetProperty("versions").EnumerateArray());
        Assert.Empty(root.GetProperty("screens").EnumerateArray());

        Assert.Null(summary.ActiveOffices);
        Assert.Null(summary.ActiveSessions);
        Assert.Equal(0, summary.PeakOffices);
        Assert.Empty(summary.Versions);
        Assert.Empty(summary.Screens);
    }

    [Fact]
    public void PresenceCountsDistinctOfficesAndSessionsIndependently()
    {
        var clock = new FakeClock(Start);
        var metrics = new OfficeMetrics(clock);
        Guid officeA = Guid.NewGuid();
        Guid officeB = Guid.NewGuid();

        metrics.Record(Report(officeA), "session-one-hash", new Version(1, 0, 0));
        metrics.Record(Report(officeA), "session-two-hash", new Version(1, 0, 0));
        metrics.Record(Report(officeB), "session-one-hash", new Version(2, 0, 0));

        OfficeSummary summary = metrics.Read();
        Assert.Equal(2, summary.ActiveOffices);
        Assert.Equal(2, summary.ActiveSessions);
        Assert.Equal(2, summary.PeakOffices);
        Assert.Equal(
            [("1.0.0", 1L), ("2.0.0", 1L)],
            summary.Versions.Select(version => (version.Version, version.Count)).ToArray());

        // A repeat report from the same pair refreshes presence without inflating counts.
        clock.Advance(TimeSpan.FromMinutes(1));
        metrics.Record(Report(officeA), "session-one-hash", new Version(1, 0, 0));

        summary = metrics.Read();
        Assert.Equal(2, summary.ActiveOffices);
        Assert.Equal(2, summary.ActiveSessions);
    }

    [Fact]
    public void PresenceExpiresAfterFiveMinutesButPeakRemainsForTheHour()
    {
        var clock = new FakeClock(Start);
        var metrics = new OfficeMetrics(clock);
        Guid office = Guid.NewGuid();

        metrics.Record(Report(office), "session-hash", V1);

        clock.Advance(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(59));
        OfficeSummary summary = metrics.Read();
        Assert.Equal(1, summary.ActiveOffices);
        Assert.Equal(1, summary.ActiveSessions);
        Assert.Single(summary.Versions);

        clock.Advance(TimeSpan.FromSeconds(2));
        summary = metrics.Read();
        Assert.Null(summary.ActiveOffices);
        Assert.Null(summary.ActiveSessions);
        Assert.Empty(summary.Versions);
        Assert.Equal(1, summary.PeakOffices);
    }

    [Fact]
    public void PeakIsSlidingOverTheLastHour()
    {
        var clock = new FakeClock(Start);
        var metrics = new OfficeMetrics(clock);
        Guid officeA = Guid.NewGuid();
        Guid officeB = Guid.NewGuid();

        metrics.Record(Report(officeA), "session-a", V1);
        metrics.Record(Report(officeB), "session-b", V1);
        Assert.Equal(2, metrics.Read().PeakOffices);

        clock.Advance(TimeSpan.FromMinutes(30));
        metrics.Record(Report(officeA), "session-a", V1);
        OfficeSummary summary = metrics.Read();
        Assert.Equal(1, summary.ActiveOffices);
        Assert.Equal(2, summary.PeakOffices);

        clock.Advance(TimeSpan.FromMinutes(31));
        metrics.Record(Report(officeA), "session-a", V1);
        summary = metrics.Read();
        Assert.Equal(1, summary.ActiveOffices);
        Assert.Equal(1, summary.PeakOffices);
    }

    [Fact]
    public void ScreenAggregatesWindowCountsAndBoundedP95()
    {
        var clock = new FakeClock(Start);
        var metrics = new OfficeMetrics(clock);
        Guid office = Guid.NewGuid();

        metrics.Record(
            Report(
                office,
                Sample(OfficeScreen.DailyAbsences, OfficeMetric.SaveConfirmed, 100),
                Sample(OfficeScreen.DailyAbsences, OfficeMetric.SaveConfirmed, 200),
                Sample(OfficeScreen.DailyAbsences, OfficeMetric.SaveConfirmed, 300),
                Sample(OfficeScreen.DailyAbsences, OfficeMetric.SaveUnconfirmed, 400),
                Sample(OfficeScreen.DailyAbsences, OfficeMetric.SaveConflict),
                Sample(OfficeScreen.DailyAbsences, OfficeMetric.ChangeApplied, 400),
                Sample(OfficeScreen.DailyAbsences, OfficeMetric.ChangeApplied, 600),
                Sample(OfficeScreen.DailyAbsences, OfficeMetric.EditingDelay, 50),
                Sample(OfficeScreen.DailyAbsences, OfficeMetric.Reconnected, 25),
                Sample(OfficeScreen.Grades, OfficeMetric.SaveFailed, 10)),
            "session-hash",
            V1);

        OfficeSummary summary = metrics.Read();
        Assert.Equal(1, summary.Reconnections);
        Assert.Equal(2, summary.Screens.Count);

        OfficeScreenSummary daily = summary.Screens[0];
        Assert.Equal("DailyAbsences", daily.Screen);
        Assert.Equal(3, daily.Confirmed);
        Assert.Equal(1, daily.Unconfirmed);
        Assert.Equal(1, daily.Conflicts);
        Assert.Equal(0, daily.Failed);
        Assert.Equal(2, daily.Changes);
        Assert.Equal(400d, daily.SaveP95Ms!.Value, tolerance: 0.001);
        Assert.Equal(625d, daily.SyncP95Ms!.Value, tolerance: 0.001);
        Assert.Equal(62.5d, daily.EditingP95Ms!.Value, tolerance: 0.001);

        OfficeScreenSummary grades = summary.Screens[1];
        Assert.Equal("Grades", grades.Screen);
        Assert.Equal(0, grades.Confirmed);
        Assert.Equal(1, grades.Failed);
        Assert.Null(grades.SaveP95Ms);
        Assert.Null(grades.SyncP95Ms);
        Assert.Null(grades.EditingP95Ms);

        // Serialized null percentiles follow the JSON contract (key present, value null).
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(summary, JsonSerializerOptions.Web));
        JsonElement gradesJson = json.RootElement.GetProperty("screens")[1];
        Assert.Equal(JsonValueKind.Null, gradesJson.GetProperty("saveP95Ms").ValueKind);
        Assert.Equal(JsonValueKind.Null, gradesJson.GetProperty("editingP95Ms").ValueKind);
    }

    [Fact]
    public void MeasurementsAndRejectedVersionsExpireWithTheWindow()
    {
        var clock = new FakeClock(Start);
        var metrics = new OfficeMetrics(clock);
        Guid office = Guid.NewGuid();

        metrics.Record(
            Report(office, Sample(OfficeScreen.StudentMovements, OfficeMetric.SaveConfirmed, 10)),
            "session-hash",
            V1);
        metrics.RejectVersion();
        metrics.RejectVersion();

        OfficeSummary summary = metrics.Read();
        Assert.Single(summary.Screens);
        Assert.Equal(2, summary.RejectedVersions);

        clock.Advance(TimeSpan.FromMinutes(61));
        summary = metrics.Read();
        Assert.Empty(summary.Screens);
        Assert.Equal(0, summary.RejectedVersions);
        Assert.Equal(0, summary.Reconnections);
        Assert.Null(summary.ActiveOffices);
    }

    [Fact]
    public void VersionsAreNormalizedCountedPerOfficeAndSeparateFromRejections()
    {
        var clock = new FakeClock(Start);
        var metrics = new OfficeMetrics(clock);

        metrics.Record(Report(Guid.NewGuid()), "session-1", new Version(1, 2, 3));
        metrics.Record(Report(Guid.NewGuid()), "session-2", new Version(1, 2, 3, 9));
        Guid office = Guid.NewGuid();
        metrics.Record(Report(office), "session-3", new Version(1, 0, 0));
        metrics.RejectVersion();

        OfficeSummary summary = metrics.Read();
        Assert.Equal(3, summary.ActiveOffices);
        Assert.Equal(1, summary.RejectedVersions);
        Assert.Equal(
            [("1.2.3", 2L), ("1.0.0", 1L)],
            summary.Versions.Select(version => (version.Version, version.Count)).ToArray());

        // The office's latest report wins its single version vote.
        clock.Advance(TimeSpan.FromMinutes(1));
        metrics.Record(Report(office), "session-3", new Version(2, 0, 0));

        summary = metrics.Read();
        Assert.Equal(3, summary.ActiveOffices);
        Assert.Equal(
            [("1.2.3", 2L), ("2.0.0", 1L)],
            summary.Versions.Select(version => (version.Version, version.Count)).ToArray());
    }

    [Fact]
    public void TrackingIsBoundedAndOversizedReportsAreCapped()
    {
        var clock = new FakeClock(Start);
        var metrics = new OfficeMetrics(clock);

        for (int i = 0; i < 3000; i++)
        {
            Guid installation = Guid.CreateVersion7();
            metrics.Record(Report(installation), "shared-session-hash", V1);
        }

        OfficeSummary summary = metrics.Read();
        Assert.NotNull(summary.ActiveOffices);
        Assert.True(summary.ActiveOffices <= 2048, $"Expected at most the tracked-pair cap, got {summary.ActiveOffices}.");

        OfficeSample[] oversized = Enumerable
            .Repeat(Sample(OfficeScreen.DailyAbsences, OfficeMetric.SaveConfirmed, 10), OfficeTelemetry.MaxSamples + 50)
            .ToArray();
        var capped = new OfficeMetrics(clock);
        capped.Record(Report(Guid.NewGuid(), oversized), "session-hash", V1);
        OfficeScreenSummary screen = Assert.Single(capped.Read().Screens);
        Assert.Equal(OfficeTelemetry.MaxSamples, screen.Confirmed);
    }

    [Fact]
    public void AggregatesNeverExposeInstallationOrSessionKeys()
    {
        var clock = new FakeClock(Start);
        var metrics = new OfficeMetrics(clock);
        Guid installation = Guid.NewGuid();
        const string sessionHash = "sensitive-session-hash-value";

        metrics.Record(
            Report(installation, Sample(OfficeScreen.DailyAbsences, OfficeMetric.SaveConfirmed, 100)),
            sessionHash,
            new Version(3, 1, 4));

        string json = JsonSerializer.Serialize(metrics.Read(), JsonSerializerOptions.Web);
        Assert.DoesNotContain(installation.ToString(), json, StringComparison.Ordinal);
        Assert.DoesNotContain(installation.ToString("N"), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(sessionHash, json, StringComparison.Ordinal);
        Assert.Contains("\"3.1.4\"", json);
    }

    [Fact]
    public void UnknownScreensMetricsAndInvalidDurationsDoNotFabricateMeasurements()
    {
        var clock = new FakeClock(Start);
        var metrics = new OfficeMetrics(clock);
        Guid office = Guid.NewGuid();

        metrics.Record(
            Report(
                office,
                Sample((OfficeScreen)99, OfficeMetric.SaveConfirmed, 10),
                Sample(OfficeScreen.DailyAbsences, (OfficeMetric)99, 10),
                Sample(OfficeScreen.DailyAbsences, OfficeMetric.SaveConfirmed, -5),
                Sample(OfficeScreen.DailyAbsences, OfficeMetric.ChangeApplied, OfficeTelemetry.MaxDurationMs + 1)),
            "session-hash",
            V1);

        OfficeSummary summary = metrics.Read();
        Assert.Equal(1, summary.ActiveOffices);
        OfficeScreenSummary daily = Assert.Single(summary.Screens);
        Assert.Equal("DailyAbsences", daily.Screen);
        Assert.Equal(1, daily.Confirmed);
        Assert.Null(daily.SaveP95Ms);
        Assert.Equal(1, daily.Changes);
        Assert.Null(daily.SyncP95Ms);
    }

    [Fact]
    public void EmptyInstallationContributesMeasurementsWithoutPresence()
    {
        var clock = new FakeClock(Start);
        var metrics = new OfficeMetrics(clock);

        metrics.Record(
            Report(Guid.Empty, Sample(OfficeScreen.Grades, OfficeMetric.SaveConfirmed, 10)),
            "session-hash",
            V1);

        OfficeSummary summary = metrics.Read();
        Assert.Null(summary.ActiveOffices);
        Assert.Null(summary.ActiveSessions);
        OfficeScreenSummary grades = Assert.Single(summary.Screens);
        Assert.Equal("Grades", grades.Screen);
        Assert.Equal(1, grades.Confirmed);
    }

    private sealed class FakeClock : TimeProvider
    {
        private long _utcTicks;

        public FakeClock(DateTimeOffset now) => _utcTicks = now.UtcTicks;

        public override DateTimeOffset GetUtcNow() =>
            new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

        public override long GetTimestamp() => Interlocked.Read(ref _utcTicks);

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan duration) => Interlocked.Add(ref _utcTicks, duration.Ticks);
    }
}
