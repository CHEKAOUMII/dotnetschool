namespace Pencil2.Application.Tests.ImportCenter;

internal sealed class ImportTestClock(int year = 2025) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => new(year, 11, 5, 12, 0, 0, TimeSpan.Zero);
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
