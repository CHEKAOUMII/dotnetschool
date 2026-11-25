using Pencil2.Domain.Calendar;
using Xunit;

namespace Pencil2.Domain.Tests.Calendar;

public sealed class SchoolYearCalendarTests
{
    [Theory]
    [InlineData("2026/2027", 2026, 2027)]
    [InlineData("  2024/2025  ", 2024, 2025)]
    [InlineData("1999/2000", 1999, 2000)]
    [InlineData("2099/2100", 2099, 2100)]
    public void ParseYearsExtractsStartAndEndYears(string input, int expectedStart, int expectedEnd)
    {
        var (startYear, endYear) = SchoolYearCalendar.ParseYears(input);
        Assert.Equal(expectedStart, startYear);
        Assert.Equal(expectedEnd, endYear);
    }

    [Theory]
    [InlineData("2026/2028")] // Span is 2 years
    [InlineData("2026/2026")] // Span is 0 years
    [InlineData("2027/2026")] // Inverted span
    public void ParseYearsRejectsInvalidYearSpan(string invalidSpan)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => SchoolYearCalendar.ParseYears(invalidSpan));
        Assert.Contains("End year must be start year + 1", ex.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("2026-2027")]
    [InlineData("2026/abcd")]
    [InlineData("abcd/2027")]
    [InlineData("2026")]
    [InlineData("26/27")]
    [InlineData("2026/2027/2028")]
    public void ParseYearsRejectsMalformedFormats(string? malformed)
    {
        Assert.Throws<ArgumentException>(() => SchoolYearCalendar.ParseYears(malformed!));
    }

    [Fact]
    public void ValidateSchoolYearReturnsTrimmedYearForValidInput()
    {
        string validated = SchoolYearCalendar.ValidateSchoolYear("   2026/2027   ");
        Assert.Equal("2026/2027", validated);
    }

    [Fact]
    public void ValidateSchoolYearThrowsForInvalidInput()
    {
        Assert.Throws<ArgumentException>(() => SchoolYearCalendar.ValidateSchoolYear("2026/2028"));
    }

    [Theory]
    [InlineData("2026/2027", "2027/2028")]
    [InlineData("1999/2000", "2000/2001")]
    [InlineData("  2024/2025  ", "2025/2026")]
    public void GetFollowingYearAdvancesOneSchoolYear(string currentYear, string expectedFollowing)
    {
        string following = SchoolYearCalendar.GetFollowingYear(currentYear);
        Assert.Equal(expectedFollowing, following);
    }

    [Fact]
    public void GetFollowingYearThrowsForMalformedInput()
    {
        Assert.Throws<ArgumentException>(() => SchoolYearCalendar.GetFollowingYear("invalid"));
    }

    [Theory]
    [InlineData("2026/2027", "2025/2026")]
    [InlineData("2000/2001", "1999/2000")]
    [InlineData("  2025/2026  ", "2024/2025")]
    public void GetPreviousYearStepsBackOneSchoolYear(string currentYear, string expectedPrevious)
    {
        string previous = SchoolYearCalendar.GetPreviousYear(currentYear);
        Assert.Equal(expectedPrevious, previous);
    }

    [Fact]
    public void GetPreviousYearThrowsForMalformedInput()
    {
        Assert.Throws<ArgumentException>(() => SchoolYearCalendar.GetPreviousYear("invalid"));
    }

    [Theory]
    [InlineData(2026, 7, 31, "2025/2026")] // Final day before August 1 rollover
    [InlineData(2026, 8, 1, "2026/2027")]  // First day of current school year
    [InlineData(2026, 12, 31, "2026/2027")]
    [InlineData(2027, 1, 1, "2026/2027")]
    [InlineData(2024, 2, 29, "2023/2024")] // Leap day
    [InlineData(2025, 2, 28, "2024/2025")] // Non-leap day
    public void CurrentSchoolYearDeterminedAutomaticallyAcrossAugustBoundary(int year, int month, int day, string expectedYear)
    {
        DateOnly date = new(year, month, day);
        string currentSchoolYear = SchoolYearCalendar.FromDate(date);
        Assert.Equal(expectedYear, currentSchoolYear);
    }

    [Fact]
    public void SessionSchoolYearDefaultCalendarSetsExpectedAugustThroughJulyBounds()
    {
        SchoolYearCalendar defaultCal = SchoolYearCalendar.CreateDefault("2026/2027");

        Assert.Equal("2026/2027", defaultCal.SchoolYear);
        Assert.Equal(new DateOnly(2026, 8, 1), defaultCal.StartDate);
        Assert.Equal(new DateOnly(2027, 7, 31), defaultCal.EndDate);
        Assert.Null(defaultCal.ClosedAt);
        Assert.Null(defaultCal.ReopenedAt);
        Assert.Null(defaultCal.ReopenUntil);
    }

    [Fact]
    public void DataSchoolYearCalendarEvaluatesInstanceLifecycleState()
    {
        SchoolYearCalendar dataCalendar = SchoolYearCalendar.CreateDefault("2025/2026");

        // Preparing before start date
        Assert.Equal(
            SchoolYearState.Preparing,
            dataCalendar.EvaluateState(new DateOnly(2025, 7, 31)));

        // Active between start and end
        Assert.Equal(
            SchoolYearState.Active,
            dataCalendar.EvaluateState(new DateOnly(2025, 8, 1)));
        Assert.Equal(
            SchoolYearState.Active,
            dataCalendar.EvaluateState(new DateOnly(2026, 7, 31)));

        // Closed after end date
        Assert.Equal(
            SchoolYearState.Closed,
            dataCalendar.EvaluateState(new DateOnly(2026, 8, 1)));
    }

    [Theory]
    [InlineData("2026/2027", 8, "2026-08")]
    [InlineData("2026/2027", 9, "2026-09")]
    [InlineData("2026/2027", 12, "2026-12")]
    [InlineData("2026/2027", 1, "2027-01")]
    [InlineData("2026/2027", 7, "2027-07")]
    [InlineData("  2025/2026  ", 8, "2025-08")]
    [InlineData("1999/2000", 8, "1999-08")]
    public void SchoolYearMonthConversionFollowsAugustBoundary(
        string schoolYear, int month, string expectedYearMonth)
    {
        Assert.True(SchoolYearCalendar.TryToYearMonth(schoolYear, month, out string? tryYearMonth));
        Assert.Equal(expectedYearMonth, tryYearMonth);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(13)]
    public void SchoolYearMonthConversionRejectsOutOfRangeMonths(int invalidMonth)
    {
        Assert.False(SchoolYearCalendar.TryToYearMonth("2026/2027", invalidMonth, out string? ym));
        Assert.Null(ym);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-2027")]
    [InlineData("2026/2028")]
    [InlineData("invalid")]
    public void SchoolYearMonthConversionHandlesMalformedSchoolYear(string? malformedYear)
    {
        Assert.False(SchoolYearCalendar.TryToYearMonth(malformedYear, 8, out string? ym));
        Assert.Null(ym);
    }
}
