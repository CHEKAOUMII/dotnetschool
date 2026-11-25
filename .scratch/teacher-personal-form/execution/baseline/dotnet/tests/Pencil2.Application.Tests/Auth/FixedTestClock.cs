namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// Deterministic clock for tests whose fixtures use a fixed school year. The local
/// zone is pinned to UTC so the current school year derived from the clock does not
/// depend on the test host's time zone. <see cref="Now"/> is mutable so stage
/// lifetime tests can advance time after preview.
/// </summary>
public sealed class FixedTestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
