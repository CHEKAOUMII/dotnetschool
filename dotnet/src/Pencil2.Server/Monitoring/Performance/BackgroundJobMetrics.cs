using System.Text.Json.Serialization;
using Pencil2.Server.ImportCenter;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Bounded in-memory recording of the staged-upload purge worker cycle:
/// waiting/running/retrying, the last outcome (succeeded, partial, failed, or
/// cancelled), attempts, timing, and the last run's counts. Counts and timing
/// are recorded separately from the worker lifecycle so a partial run (some
/// rows purged, some failures) is never reported as clean success, and a
/// missing measurement stays unknown rather than looking idle. Nothing here
/// carries file paths, names, identifiers, or error details.
/// </summary>
public sealed class BackgroundJobMetrics(TimeProvider? clock = null)
{
    private readonly object _gate = new();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private string _status = "unknown";
    private string? _lastOutcome;
    private int _attempts;
    private DateTimeOffset? _cycleStartedAtUtc;
    private DateTimeOffset? _lastFinishedAtUtc;
    private double? _lastDurationSeconds;
    private DateTimeOffset? _nextExpectedAtUtc;
    private StagedUploadPurgeResult? _lastResult;

    internal void BeginPurgeAttempt(int attempt)
    {
        lock (_gate)
        {
            DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
            if (attempt <= 1)
            {
                _cycleStartedAtUtc = now;
                _lastFinishedAtUtc = null;
                _lastDurationSeconds = null;
                _attempts = 1;
                _lastResult = null;
                _lastOutcome = null;
                _status = "running";
            }
            else
            {
                _attempts = attempt;
                _status = "retrying";
            }

            _nextExpectedAtUtc = null;
        }
    }

    internal void RecordPurgeResult(StagedUploadPurgeResult result)
    {
        lock (_gate)
        {
            _lastResult = result;
        }
    }

    internal void CompletePurgeCycle()
    {
        lock (_gate)
        {
            FinishLocked(_clock.GetUtcNow().ToUniversalTime(),
                _lastResult is null ? "succeeded" : Classify(_lastResult));
        }
    }

    internal void FailPurgeAttempt(int attempt, bool willRetry)
    {
        lock (_gate)
        {
            _attempts = Math.Max(_attempts, attempt);
            if (willRetry)
            {
                _status = "retrying";
                return;
            }

            FinishLocked(_clock.GetUtcNow().ToUniversalTime(), "failed");
        }
    }

    internal void CancelPurgeCycle()
    {
        lock (_gate)
        {
            FinishLocked(_clock.GetUtcNow().ToUniversalTime(), "cancelled");
        }
    }

    internal void RecordWaiting(TimeSpan interval)
    {
        lock (_gate)
        {
            if (_status is "running" or "retrying")
            {
                return;
            }

            if (_lastOutcome is not null)
            {
                _status = "waiting";
            }

            _nextExpectedAtUtc = _status == "waiting" && _lastFinishedAtUtc is { } finished
                ? finished + interval
                : null;
        }
    }

    internal PurgeJobSummary ReadPurge()
    {
        lock (_gate)
        {
            StagedUploadPurgeResult? result = _lastResult;
            return new PurgeJobSummary(
                _status,
                _lastOutcome,
                _attempts,
                _cycleStartedAtUtc,
                _lastFinishedAtUtc,
                _lastDurationSeconds,
                _nextExpectedAtUtc,
                result?.ScannedCount,
                result?.PurgedCount,
                result?.AlreadyPurgedCount,
                result?.MissingFileCount,
                result?.DeletedFileCount,
                result?.BytesReclaimed,
                result?.FileDeleteFailureCount,
                result?.RowDeleteFailureCount,
                result?.InvalidExpiryCount,
                result?.NotYetDueCount,
                result?.InvalidPathCount,
                result?.BatchCount);
        }
    }

    private void FinishLocked(DateTimeOffset finishedAtUtc, string outcome)
    {
        _lastOutcome = outcome;
        _status = outcome;
        _lastFinishedAtUtc = finishedAtUtc;
        _lastDurationSeconds = _cycleStartedAtUtc is { } started && finishedAtUtc >= started
            ? (finishedAtUtc - started).TotalSeconds
            : null;
    }

    private static string Classify(StagedUploadPurgeResult result) =>
        result.FileDeleteFailureCount + result.RowDeleteFailureCount
            + result.InvalidExpiryCount + result.InvalidPathCount > 0
            ? "partial"
            : "succeeded";
}

/// <summary>Point-in-time purge-worker reading. Null counts mean no measured run yet.</summary>
internal sealed record PurgeJobSummary(
    [property: JsonPropertyName("status"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Status,
    [property: JsonPropertyName("lastOutcome"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? LastOutcome,
    [property: JsonPropertyName("attempts"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int Attempts,
    [property: JsonPropertyName("lastStartedAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? LastStartedAtUtc,
    [property: JsonPropertyName("lastFinishedAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? LastFinishedAtUtc,
    [property: JsonPropertyName("lastDurationSeconds"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] double? LastDurationSeconds,
    [property: JsonPropertyName("nextExpectedAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? NextExpectedAtUtc,
    [property: JsonPropertyName("scannedCount"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? ScannedCount,
    [property: JsonPropertyName("purgedCount"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? PurgedCount,
    [property: JsonPropertyName("alreadyPurgedCount"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? AlreadyPurgedCount,
    [property: JsonPropertyName("missingFileCount"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? MissingFileCount,
    [property: JsonPropertyName("deletedFileCount"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? DeletedFileCount,
    [property: JsonPropertyName("bytesReclaimed"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? BytesReclaimed,
    [property: JsonPropertyName("fileDeleteFailureCount"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? FileDeleteFailureCount,
    [property: JsonPropertyName("rowDeleteFailureCount"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? RowDeleteFailureCount,
    [property: JsonPropertyName("invalidExpiryCount"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? InvalidExpiryCount,
    [property: JsonPropertyName("notYetDueCount"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? NotYetDueCount,
    [property: JsonPropertyName("invalidPathCount"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? InvalidPathCount,
    [property: JsonPropertyName("batchCount"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? BatchCount);

/// <summary>
/// Aggregated desktop import-queue counts across reporting offices. A count is
/// null when no reporting office supplied that state (unknown, not zero).
/// </summary>
internal sealed record OfficeQueueSummary(
    [property: JsonPropertyName("reportingOffices"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] int ReportingOffices,
    [property: JsonPropertyName("pending"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? Pending,
    [property: JsonPropertyName("previewing"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? Previewing,
    [property: JsonPropertyName("awaitingReview"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? AwaitingReview,
    [property: JsonPropertyName("blocked"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? Blocked,
    [property: JsonPropertyName("uncertain"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? Uncertain,
    [property: JsonPropertyName("failed"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? Failed,
    [property: JsonPropertyName("committed"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? Committed,
    [property: JsonPropertyName("cancelled"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? Cancelled,
    [property: JsonPropertyName("skipped"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] long? Skipped);

/// <summary>Combined background-jobs reading for <c>GET /monitor/jobs</c>.</summary>
internal sealed record JobsSummary(
    [property: JsonPropertyName("measuredAtUtc"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset MeasuredAtUtc,
    [property: JsonPropertyName("purge"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] PurgeJobSummary Purge,
    [property: JsonPropertyName("officeQueue"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] OfficeQueueSummary? OfficeQueue);

/// <summary>Singleton reader combining purge-worker metrics and office queue aggregates.</summary>
internal sealed class MonitoringJobsReader(
    BackgroundJobMetrics purgeMetrics,
    OfficeMetrics officeMetrics,
    TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    internal JobsSummary Read() => new(
        _clock.GetUtcNow().ToUniversalTime(),
        purgeMetrics.ReadPurge(),
        officeMetrics.ReadQueueCounts());
}
