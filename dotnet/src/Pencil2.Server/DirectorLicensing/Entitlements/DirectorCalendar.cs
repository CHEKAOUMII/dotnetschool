namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Calendar arithmetic for the director personal licence (stage 08,
/// contracts section 6). Stored instants are always UTC; the 12-month paid
/// period is computed in the <c>Africa/Casablanca</c> wall clock so the local
/// time of day is preserved, a nonexistent day (29 February in a non-leap
/// year) clamps to the last day of the month, a wall time inside a
/// spring-forward gap resolves to the first valid local time after the gap,
/// and an ambiguous wall time (fall-back) resolves to its first occurrence.
/// The returned instant is UTC. An existing contract is never recomputed
/// when zone data changes: callers persist the returned UTC end once.
/// </summary>
internal static class DirectorCalendar
{
    /// <summary>IANA zone id that governs the 12-month calculation.</summary>
    internal const string ZoneId = "Africa/Casablanca";

    private const string WindowsZoneId = "Morocco Standard Time";

    /// <summary>
    /// Exact trial length: 30 x 24 hours (contracts section 6). Trials are
    /// hour-based, never calendar-based, so zone transitions and restarts
    /// cannot extend or shorten them.
    /// </summary>
    internal static readonly TimeSpan TrialLength = TimeSpan.FromDays(30);

    private static readonly TimeZoneInfo Casablanca = ResolveZone();

    internal static DateTimeOffset LocalTime(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, Casablanca);

    /// <summary>
    /// Adds 12 calendar months (one year) to <paramref name="start"/> in the
    /// Africa/Casablanca wall clock and returns the result in UTC.
    /// </summary>
    internal static DateTimeOffset AddYear(DateTimeOffset start)
    {
        DateTimeOffset local = TimeZoneInfo.ConvertTime(start, Casablanca);
        DateTime wall = DateTime.SpecifyKind(local.DateTime, DateTimeKind.Unspecified);
        // DateTime.AddYears clamps 29 February to 28 February in a non-leap
        // target year, i.e. the last valid day of the month (contracts s.4).
        DateTime targetWall = wall.AddYears(1);
        return WallClockToUtc(targetWall);
    }

    /// <summary>
    /// End (exclusive) of a trial that starts at <paramref name="start"/>:
    /// exactly <see cref="TrialLength"/> later, in UTC.
    /// </summary>
    internal static DateTimeOffset AddTrialEnd(DateTimeOffset start) =>
        start.ToUniversalTime().Add(TrialLength);

    /// <summary>
    /// The last valid local date covered by a period ending (exclusively) at
    /// <paramref name="endExclusiveUtc"/>: the Casablanca local date of the
    /// last included instant. Subtracting a full day is only correct at
    /// local midnight; a noon end stays on its own date (contracts s.6).
    /// </summary>
    internal static DateOnly LastValidLocalDate(DateTimeOffset endExclusiveUtc)
    {
        DateTimeOffset lastIncluded = endExclusiveUtc.ToUniversalTime().AddTicks(-1);
        DateTimeOffset local = TimeZoneInfo.ConvertTime(lastIncluded, Casablanca);
        return DateOnly.FromDateTime(local.DateTime);
    }

    private static TimeZoneInfo ResolveZone()
    {
        // IANA id first (ICU / Linux hosts carry the full tzdb, including the
        // Ramadan transitions); the Windows id is the same zone on hosts
        // without ICU. Missing zone data is an environment error (V29):
        // surface it instead of silently falling back to UTC.
        if (TimeZoneInfo.TryFindSystemTimeZoneById(ZoneId, out TimeZoneInfo? zone) && zone is not null)
        {
            return zone;
        }

        return TimeZoneInfo.FindSystemTimeZoneById(WindowsZoneId);
    }

    private static DateTimeOffset WallClockToUtc(DateTime wall)
    {
        if (Casablanca.IsAmbiguousTime(wall))
        {
            // First occurrence in time order is the one with the larger UTC
            // offset (wall minus offset is the earlier instant).
            TimeSpan firstOffset = TimeSpan.MinValue;
            foreach (TimeSpan offset in Casablanca.GetAmbiguousTimeOffsets(wall))
            {
                if (offset > firstOffset)
                {
                    firstOffset = offset;
                }
            }

            return new DateTimeOffset(wall, firstOffset).ToUniversalTime();
        }

        if (Casablanca.IsInvalidTime(wall))
        {
            // First valid local time after the gap: advance minute by minute
            // (Casablanca gaps are one hour; the bound is only a guard).
            DateTime candidate = wall;
            for (int step = 0; step < 60 * 48 && Casablanca.IsInvalidTime(candidate); step++)
            {
                candidate = candidate.AddMinutes(1);
            }

            return WallClockToUtc(candidate);
        }

        return new DateTimeOffset(wall, Casablanca.GetUtcOffset(wall)).ToUniversalTime();
    }
}
