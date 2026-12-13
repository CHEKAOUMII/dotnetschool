using System.Security.Cryptography;
using System.Text;
using Pencil2.Contracts;

namespace Pencil2.Server.Monitoring;

/// <summary>
/// Bounded in-memory aggregator for office presence and client-measured experience
/// (contracts.md stream 1). Register as a singleton. Thread-safe; every public method
/// takes the same gate, mirroring <see cref="MonitoringPerformance"/>.
/// </summary>
/// <remarks>
/// <para>
/// Presence: an office is one application installation (<see cref="OfficeReport.Installation"/>);
/// the same installation may report under several sessions, and one session hash may appear
/// from several installations. Entries keyed by (installation, digest of the session-token
/// hash) live for five minutes after their last report and are pruned lazily on
/// <see cref="Record"/>/<see cref="Read"/>. Only aggregate counts are ever exposed: raw
/// installation ids, session hashes, names, addresses, and screen targets never leave this
/// in-memory table, are never persisted, and never appear in an output DTO. The tracking table is hard-capped
/// (<see cref="MaxTrackedPairs"/>); beyond the cap the least-recently-seen entry is evicted,
/// so memory stays bounded regardless of report volume.
/// </para>
/// <para>
/// Measurements live in a rolling 60-minute ring of per-minute buckets (screen event counts,
/// reconnects, rejected-version requests, and the per-minute peak distinct-office count).
/// Durations are kept only in fixed histograms (same edges as <see cref="MonitoringPerformance"/>),
/// so p95 is bounded independent of sample volume and empty dimensions report null instead of
/// fabricated zeros. When no report is recent, <see cref="OfficeSummary.ActiveOffices"/> and
/// <see cref="OfficeSummary.ActiveSessions"/> are null ("unknown"), never zero.
/// </para>
/// <para>
/// Versions: accepted versions are normalized to major.minor.build (invariant digits, no
/// revision) and counted once per active office using its latest report, so the version
/// counts reconcile with <see cref="OfficeSummary.ActiveOffices"/>. Rejected-version requests
/// are a separate counter with no version string retained. All validation of report shape and
/// size happens at the entry point; this aggregator additionally caps samples per report and
/// ignores out-of-range durations and unknown enum values (fail-soft: counts still apply,
/// histograms only receive in-range durations), so a bad telemetry payload can never fail or
/// distort the observed request beyond losing its own measurement.
/// </para>
/// </remarks>
internal sealed class OfficeMetrics
{
    private const int WindowLengthMinutes = 60;
    private const int MaxTrackedPairs = 2048;
    private const int MaxVersionEntries = 64;

    private static readonly TimeSpan PresenceTtl = TimeSpan.FromMinutes(5);

    // Keep these indices in the same order as ScreenNames.
    private const int DailyAbsencesScreen = 0;
    private const int GradesScreen = 1;
    private const int StudentMovementsScreen = 2;

    private static readonly string[] ScreenNames =
    [
        nameof(OfficeScreen.DailyAbsences),
        nameof(OfficeScreen.Grades),
        nameof(OfficeScreen.StudentMovements)
    ];

    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private readonly MinuteBucket[] _minutes;
    private readonly Dictionary<(Guid Installation, string SessionKey), PresenceEntry> _presence = new();

    public OfficeMetrics(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _minutes = new MinuteBucket[WindowLengthMinutes];
        for (int i = 0; i < _minutes.Length; i++)
        {
            _minutes[i] = new MinuteBucket();
        }
    }

    /// <summary>
    /// Records one validated office report: refreshes presence for the
    /// (installation, session hash) pair and applies its samples to the current minute bucket.
    /// <paramref name="sessionTokenHash"/> is expected to already be the server-side SHA-256
    /// hash of the opaque token; only a further digest of it is retained, briefly, in memory.
    /// </summary>
    public void Record(OfficeReport report, string sessionTokenHash, Version version)
    {
        ArgumentNullException.ThrowIfNull(report);

        DateTimeOffset now = _clock.GetUtcNow();
        string? normalizedVersion = NormalizeVersion(version);

        lock (_gate)
        {
            PrunePresence(now);

            if (report.Installation != Guid.Empty)
            {
                string key = SessionKey(sessionTokenHash);
                TrackPresence(report.Installation, key, now, normalizedVersion);
                // A heartbeat without queue data must not extend the life of an old reading.
                _presence[(report.Installation, key)].ImportQueue = report.ImportQueue;
            }

            MinuteBucket bucket = BucketFor(now);
            OfficeSample[] samples = report.Samples ?? [];
            int count = Math.Min(samples.Length, OfficeTelemetry.MaxSamples);
            for (int i = 0; i < count; i++)
            {
                OfficeSample sample = samples[i];
                if (sample is null)
                {
                    continue;
                }

                int screenIndex = ScreenIndex(sample.Screen);
                if (screenIndex < 0)
                {
                    continue;
                }

                ScreenBucket screen = bucket.Screens[screenIndex];
                switch (sample.Metric)
                {
                    case OfficeMetric.SaveConfirmed:
                        screen.Confirmed++;
                        AddDuration(ref screen.SaveHistogram, sample.DurationMs);
                        break;
                    case OfficeMetric.SaveUnconfirmed:
                        screen.Unconfirmed++;
                        break;
                    case OfficeMetric.SaveConflict:
                        screen.Conflicts++;
                        break;
                    case OfficeMetric.SaveFailed:
                        screen.Failed++;
                        break;
                    case OfficeMetric.Reconnected:
                        bucket.Reconnections++;
                        break;
                    case OfficeMetric.ChangeApplied:
                        screen.Changes++;
                        AddDuration(ref screen.SyncHistogram, sample.DurationMs);
                        break;
                    case OfficeMetric.EditingDelay:
                        AddDuration(ref screen.EditingHistogram, sample.DurationMs);
                        break;
                    default:
                        // Unknown future metric values are ignored, never retained.
                        break;
                }
            }

            bucket.ObservePeak(CountActiveOffices());
        }
    }

    /// <summary>
    /// Counts one version-rejected request in the current minute bucket. No version string,
    /// header value, or other request data is retained.
    /// </summary>
    public void RejectVersion()
    {
        DateTimeOffset now = _clock.GetUtcNow();
        lock (_gate)
        {
            BucketFor(now).RejectedVersions++;
        }
    }

    /// <summary>
    /// Returns the current aggregate snapshot. Presence older than five minutes is pruned
    /// first; when nothing recent remains the active counts are null (unknown), while the
    /// sliding one-hour peak and windowed counters still report what was measured.
    /// </summary>
    public OfficeSummary Read()
    {
        DateTimeOffset now = _clock.GetUtcNow();

        lock (_gate)
        {
            PrunePresence(now);

            long? activeOffices = null;
            long? activeSessions = null;
            IReadOnlyList<OfficeVersionCount> versions = [];
            if (_presence.Count > 0)
            {
                activeOffices = CountActiveOffices();
                activeSessions = ActiveSessions();
                versions = VersionCounts();
            }

            long currentMinute = now.UtcTicks / TimeSpan.TicksPerMinute;
            long windowStartMinute = currentMinute - (WindowLengthMinutes - 1);

            long peakOffices = 0;
            long rejectedVersions = 0;
            long reconnections = 0;
            long[][] saveHistograms = NewHistograms();
            long[][] syncHistograms = NewHistograms();
            long[][] editingHistograms = NewHistograms();
            long[] confirmed = new long[ScreenNames.Length];
            long[] unconfirmed = new long[ScreenNames.Length];
            long[] conflicts = new long[ScreenNames.Length];
            long[] failed = new long[ScreenNames.Length];
            long[] changes = new long[ScreenNames.Length];

            foreach (MinuteBucket bucket in _minutes)
            {
                if (bucket.MinuteKey < windowStartMinute || bucket.MinuteKey > currentMinute)
                {
                    continue;
                }

                peakOffices = Math.Max(peakOffices, bucket.PeakOffices);
                rejectedVersions += bucket.RejectedVersions;
                reconnections += bucket.Reconnections;

                for (int s = 0; s < ScreenNames.Length; s++)
                {
                    ScreenBucket screen = bucket.Screens[s];
                    confirmed[s] += screen.Confirmed;
                    unconfirmed[s] += screen.Unconfirmed;
                    conflicts[s] += screen.Conflicts;
                    failed[s] += screen.Failed;
                    changes[s] += screen.Changes;
                    Merge(saveHistograms[s], screen.SaveHistogram);
                    Merge(syncHistograms[s], screen.SyncHistogram);
                    Merge(editingHistograms[s], screen.EditingHistogram);
                }
            }

            var screens = new List<OfficeScreenSummary>(ScreenNames.Length);
            for (int s = 0; s < ScreenNames.Length; s++)
            {
                long saveTotal = HistogramTotal(saveHistograms[s]);
                long syncTotal = HistogramTotal(syncHistograms[s]);
                long editingTotal = HistogramTotal(editingHistograms[s]);
                bool hasData = confirmed[s] > 0 || unconfirmed[s] > 0 || conflicts[s] > 0
                    || failed[s] > 0 || changes[s] > 0
                    || saveTotal > 0 || syncTotal > 0 || editingTotal > 0;
                if (!hasData)
                {
                    continue;
                }

                screens.Add(new OfficeScreenSummary(
                    ScreenNames[s],
                    confirmed[s],
                    unconfirmed[s],
                    conflicts[s],
                    failed[s],
                    MonitoringPerformance.Percentile(saveHistograms[s], saveTotal, 0.95),
                    changes[s],
                    MonitoringPerformance.Percentile(syncHistograms[s], syncTotal, 0.95),
                    MonitoringPerformance.Percentile(editingHistograms[s], editingTotal, 0.95)));
            }

            return new OfficeSummary(
                now,
                activeOffices,
                activeSessions,
                peakOffices,
                rejectedVersions,
                versions,
                reconnections,
                screens);
        }
    }

    private void TrackPresence(Guid installation, string sessionKey, DateTimeOffset now, string? version)
    {
        var key = (installation, sessionKey);
        if (_presence.TryGetValue(key, out PresenceEntry? existing))
        {
            existing.LastSeenUtc = now;
            existing.Version = version;
            return;
        }

        if (_presence.Count >= MaxTrackedPairs)
        {
            EvictOldest();
        }

        _presence[key] = new PresenceEntry { LastSeenUtc = now, Version = version };
    }

    private void EvictOldest()
    {
        (Guid Installation, string SessionKey)? oldestKey = null;
        DateTimeOffset oldestSeen = DateTimeOffset.MaxValue;
        foreach (KeyValuePair<(Guid, string), PresenceEntry> entry in _presence)
        {
            if (entry.Value.LastSeenUtc < oldestSeen)
            {
                oldestSeen = entry.Value.LastSeenUtc;
                oldestKey = entry.Key;
            }
        }

        if (oldestKey is { } key)
        {
            _presence.Remove(key);
        }
    }

    private void PrunePresence(DateTimeOffset now)
    {
        if (_presence.Count == 0)
        {
            return;
        }

        DateTimeOffset cutoff = now - PresenceTtl;
        List<(Guid, string)>? expired = null;
        foreach (KeyValuePair<(Guid, string), PresenceEntry> entry in _presence)
        {
            if (entry.Value.LastSeenUtc <= cutoff)
            {
                (expired ??= []).Add(entry.Key);
            }
        }

        if (expired is null)
        {
            return;
        }

        foreach ((Guid, string) key in expired)
        {
            _presence.Remove(key);
        }
    }

    private long CountActiveOffices()
    {
        if (_presence.Count == 0)
        {
            return 0;
        }

        var offices = new HashSet<Guid>(_presence.Count);
        foreach (KeyValuePair<(Guid Installation, string SessionKey), PresenceEntry> entry in _presence)
        {
            offices.Add(entry.Key.Installation);
        }

        return offices.Count;
    }

    private long ActiveSessions()
    {
        var sessions = new HashSet<string>(_presence.Count);
        foreach (KeyValuePair<(Guid Installation, string SessionKey), PresenceEntry> entry in _presence)
        {
            sessions.Add(entry.Key.SessionKey);
        }

        return sessions.Count;
    }

    private List<OfficeVersionCount> VersionCounts()
    {
        // One vote per office: the version of its most recently seen presence entry.
        var latestByOffice = new Dictionary<Guid, PresenceEntry>();
        foreach (KeyValuePair<(Guid Installation, string SessionKey), PresenceEntry> pair in _presence)
        {
            PresenceEntry entry = pair.Value;
            if (!latestByOffice.TryGetValue(pair.Key.Installation, out PresenceEntry? current)
                || entry.LastSeenUtc > current.LastSeenUtc
                || (entry.LastSeenUtc == current.LastSeenUtc
                    && string.CompareOrdinal(entry.Version, current.Version) > 0))
            {
                latestByOffice[pair.Key.Installation] = entry;
            }
        }

        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (PresenceEntry entry in latestByOffice.Values)
        {
            if (entry.Version is { } version)
            {
                counts[version] = counts.GetValueOrDefault(version) + 1;
            }
        }

        var result = new List<OfficeVersionCount>(Math.Min(counts.Count, MaxVersionEntries));
        foreach (KeyValuePair<string, long> pair in counts
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Take(MaxVersionEntries))
        {
            result.Add(new OfficeVersionCount(pair.Key, pair.Value));
        }

        return result;
    }

    private MinuteBucket BucketFor(DateTimeOffset now)
    {
        long minuteKey = now.UtcTicks / TimeSpan.TicksPerMinute;
        int slotIndex = (int)(((minuteKey % WindowLengthMinutes) + WindowLengthMinutes) % WindowLengthMinutes);
        MinuteBucket bucket = _minutes[slotIndex];
        if (bucket.MinuteKey != minuteKey)
        {
            bucket.Reset(minuteKey);
        }

        return bucket;
    }

    private static int ScreenIndex(OfficeScreen screen) => screen switch
    {
        OfficeScreen.DailyAbsences => DailyAbsencesScreen,
        OfficeScreen.Grades => GradesScreen,
        OfficeScreen.StudentMovements => StudentMovementsScreen,
        _ => -1
    };

    private static string SessionKey(string? sessionTokenHash)
    {
        if (string.IsNullOrWhiteSpace(sessionTokenHash))
        {
            return string.Empty;
        }

        // Only a fixed-length digest of the already-hashed token is retained, briefly and
        // in memory; the submitted string itself is never stored or exposed.
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(sessionTokenHash.Trim()));
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    private static string? NormalizeVersion(Version? version)
    {
        if (version is null)
        {
            return null;
        }

        int major = Math.Max(0, version.Major);
        int minor = Math.Max(0, version.Minor);
        int build = Math.Max(0, version.Build);
        return FormattableString.Invariant($"{major}.{minor}.{build}");
    }

    private static void AddDuration(ref long[]? histogram, int durationMs)
    {
        if (durationMs < 0 || durationMs > OfficeTelemetry.MaxDurationMs)
        {
            return;
        }

        histogram ??= new long[MonitoringPerformance.BucketCount];
        histogram[MonitoringPerformance.BucketIndex(durationMs)]++;
    }

    private static long[][] NewHistograms()
    {
        long[][] histograms = new long[ScreenNames.Length][];
        for (int i = 0; i < histograms.Length; i++)
        {
            histograms[i] = new long[MonitoringPerformance.BucketCount];
        }

        return histograms;
    }

    private static void Merge(long[] target, long[]? source)
    {
        if (source is null)
        {
            return;
        }

        for (int i = 0; i < target.Length; i++)
        {
            target[i] += source[i];
        }
    }

    private static long HistogramTotal(long[] histogram)
    {
        long total = 0;
        foreach (long count in histogram)
        {
            total += count;
        }

        return total;
    }

    /// <summary>
    /// Latest import-queue snapshot per reporting office (latest presence entry per
    /// installation), summed over offices that supplied each state. Returns null
    /// when no recent office reported queue state, so unknown stays distinct from
    /// an empty queue. Snapshots expire with presence after five minutes.
    /// </summary>
    internal OfficeQueueSummary? ReadQueueCounts()
    {
        DateTimeOffset now = _clock.GetUtcNow();
        lock (_gate)
        {
            PrunePresence(now);
            if (_presence.Count == 0)
            {
                return null;
            }

            var latestByOffice = new Dictionary<Guid, PresenceEntry>();
            foreach (KeyValuePair<(Guid Installation, string SessionKey), PresenceEntry> pair in _presence)
            {
                PresenceEntry entry = pair.Value;
                if (!latestByOffice.TryGetValue(pair.Key.Installation, out PresenceEntry? current)
                    || entry.LastSeenUtc >= current.LastSeenUtc)
                {
                    latestByOffice[pair.Key.Installation] = entry;
                }
            }

            var reporting = latestByOffice.Values
                .Where(entry => entry.ImportQueue is not null)
                .Select(entry => entry.ImportQueue!)
                .ToList();
            if (reporting.Count == 0)
            {
                return null;
            }

            long? Sum(Func<OfficeImportQueueCounts, long?> select)
            {
                long? total = null;
                foreach (OfficeImportQueueCounts queue in reporting)
                {
                    if (select(queue) is { } value)
                    {
                        total = (total ?? 0) + value;
                    }
                }

                return total;
            }

            return new OfficeQueueSummary(
                reporting.Count,
                Sum(queue => queue.Pending),
                Sum(queue => queue.Previewing),
                Sum(queue => queue.AwaitingReview),
                Sum(queue => queue.Blocked),
                Sum(queue => queue.Uncertain),
                Sum(queue => queue.Failed),
                Sum(queue => queue.Committed),
                Sum(queue => queue.Cancelled),
                Sum(queue => queue.Skipped));
        }
    }

    private sealed class PresenceEntry
    {
        public required DateTimeOffset LastSeenUtc { get; set; }
        public required string? Version { get; set; }
        public OfficeImportQueueCounts? ImportQueue { get; set; }
    }

    private sealed class MinuteBucket
    {
        public long MinuteKey { get; private set; } = long.MinValue;
        public long PeakOffices { get; private set; }
        public long RejectedVersions { get; set; }
        public long Reconnections { get; set; }
        public ScreenBucket[] Screens { get; } = CreateScreenBuckets();

        public void ObservePeak(long activeOffices) => PeakOffices = Math.Max(PeakOffices, activeOffices);

        public void Reset(long minuteKey)
        {
            MinuteKey = minuteKey;
            PeakOffices = 0;
            RejectedVersions = 0;
            Reconnections = 0;
            foreach (ScreenBucket screen in Screens)
            {
                screen.Reset();
            }
        }

        private static ScreenBucket[] CreateScreenBuckets() =>
        [
            new ScreenBucket(),
            new ScreenBucket(),
            new ScreenBucket()
        ];
    }

    private sealed class ScreenBucket
    {
        public long Confirmed { get; set; }
        public long Unconfirmed { get; set; }
        public long Conflicts { get; set; }
        public long Failed { get; set; }
        public long Changes { get; set; }
        public long[]? SaveHistogram;
        public long[]? SyncHistogram;
        public long[]? EditingHistogram;

        public void Reset()
        {
            Confirmed = 0;
            Unconfirmed = 0;
            Conflicts = 0;
            Failed = 0;
            Changes = 0;
            SaveHistogram = null;
            SyncHistogram = null;
            EditingHistogram = null;
        }
    }
}

/// <summary>
/// Point-in-time aggregate snapshot returned by <see cref="OfficeMetrics.Read"/>.
/// <see cref="ActiveOffices"/>/<see cref="ActiveSessions"/> are null when no recent report
/// exists (unknown, not zero); the remaining counters describe the rolling 60-minute window,
/// and time fields are null when their dimension has no samples in the window.
/// </summary>
internal sealed record OfficeSummary(
    DateTimeOffset MeasuredAtUtc,
    long? ActiveOffices,
    long? ActiveSessions,
    long PeakOffices,
    long RejectedVersions,
    IReadOnlyList<OfficeVersionCount> Versions,
    long Reconnections,
    IReadOnlyList<OfficeScreenSummary> Screens);

/// <summary>Offices (latest report per installation) grouped by accepted app version.</summary>
internal sealed record OfficeVersionCount(
    string Version,
    long Count);

/// <summary>Per-screen client-experience aggregates over the rolling 60-minute window.</summary>
internal sealed record OfficeScreenSummary(
    string Screen,
    long Confirmed,
    long Unconfirmed,
    long Conflicts,
    long Failed,
    double? SaveP95Ms,
    long Changes,
    double? SyncP95Ms,
    double? EditingP95Ms);
