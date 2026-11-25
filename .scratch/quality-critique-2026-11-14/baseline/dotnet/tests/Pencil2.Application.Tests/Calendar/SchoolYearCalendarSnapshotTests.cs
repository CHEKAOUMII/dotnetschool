using Pencil2.Application.Calendar;
using Xunit;

namespace Pencil2.Application.Tests.Calendar;

public sealed class SchoolYearCalendarSnapshotTests
{
    [Theory]
    [InlineData("2026-07-31T23:30:00+00:00", "2025/2026")]
    [InlineData("2026-08-01T00:30:00+00:00", "2026/2027")]
    public void EmptyCalendarFallsBackToDateDerivedSchoolYear(string instant, string expected)
    {
        var snapshot = new SchoolYearCalendarSnapshot([]);

        string resolved = snapshot.ResolveDefaultYear(null,
            DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(expected, resolved);
    }
}
