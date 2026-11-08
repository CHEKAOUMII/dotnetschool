namespace Pencil2.App.Tests.TestDoubles;

internal sealed class AcademicYear2025Clock : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => new(2025, 11, 5, 12, 0, 0, TimeSpan.Zero);
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
}
