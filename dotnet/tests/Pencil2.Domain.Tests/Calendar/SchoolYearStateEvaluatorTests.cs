using Pencil2.Domain.Calendar;
using Xunit;

namespace Pencil2.Domain.Tests.Calendar;

public sealed class SchoolYearStateEvaluatorTests
{
    private static readonly SchoolYearCalendar Calendar2026 =
        SchoolYearCalendar.CreateDefault("2026/2027");

    [Fact]
    public void SchoolYearIsPreparingOnDayBeforeStartDate()
    {
        var targetDate = new DateOnly(2026, 7, 31);
        SchoolYearState state = SchoolYearStateEvaluator.EvaluateState(Calendar2026, targetDate);
        Assert.Equal(SchoolYearState.Preparing, state);
    }

    [Fact]
    public void SchoolYearIsActiveOnStartDate()
    {
        var targetDate = new DateOnly(2026, 8, 1);
        SchoolYearState state = SchoolYearStateEvaluator.EvaluateState(Calendar2026, targetDate);
        Assert.Equal(SchoolYearState.Active, state);
    }

    [Fact]
    public void SchoolYearIsActiveOnEndDate()
    {
        var targetDate = new DateOnly(2027, 7, 31);
        SchoolYearState state = SchoolYearStateEvaluator.EvaluateState(Calendar2026, targetDate);
        Assert.Equal(SchoolYearState.Active, state);
    }

    [Fact]
    public void SchoolYearIsClosedOnDayAfterEndDate()
    {
        var targetDate = new DateOnly(2027, 8, 1);
        SchoolYearState state = SchoolYearStateEvaluator.EvaluateState(Calendar2026, targetDate);
        Assert.Equal(SchoolYearState.Closed, state);
    }

    [Fact]
    public void ClosedAtSetMeansClosedEvenIfSystemClockMovesBack()
    {
        var closedCalendar = Calendar2026 with
        {
            ClosedAt = new DateTime(2027, 8, 1, 0, 0, 0, DateTimeKind.Utc),
        };

        // Date is inside what would otherwise be the active range
        var clockMovedBackDate = new DateOnly(2026, 10, 15);
        SchoolYearState state = SchoolYearStateEvaluator.EvaluateState(closedCalendar, clockMovedBackDate);
        Assert.Equal(SchoolYearState.Closed, state);
    }

    [Fact]
    public void ReopenedYearRemainsReopenedUntilReopenUntilPasses()
    {
        var reopenExpiry = new DateTime(2027, 8, 8, 12, 0, 0, DateTimeKind.Utc);
        var reopenedCalendar = Calendar2026 with
        {
            ClosedAt = new DateTime(2027, 8, 1, 0, 0, 0, DateTimeKind.Utc),
            ReopenedByUserId = 10,
            ReopenedAt = new DateTime(2027, 8, 1, 10, 0, 0, DateTimeKind.Utc),
            ReopenUntil = reopenExpiry,
            ReopenReason = "Grade correction",
        };

        // While reopen_until is in the future
        var activeReopenTime = new DateTime(2027, 8, 5, 10, 0, 0, DateTimeKind.Utc);
        SchoolYearState stateDuringReopen = SchoolYearStateEvaluator.EvaluateState(
            reopenedCalendar,
            new DateOnly(2027, 8, 5),
            activeReopenTime);
        Assert.Equal(SchoolYearState.Reopened, stateDuringReopen);

        // When reopen_until has passed
        var expiredReopenTime = new DateTime(2027, 8, 8, 12, 0, 1, DateTimeKind.Utc);
        SchoolYearState stateAfterExpiry = SchoolYearStateEvaluator.EvaluateState(
            reopenedCalendar,
            new DateOnly(2027, 8, 8),
            expiredReopenTime);
        Assert.Equal(SchoolYearState.Closed, stateAfterExpiry);
    }

    [Fact]
    public void CustomDatesAreRespectedForStateTransitions()
    {
        var custom = new SchoolYearCalendar(
            SchoolYear: "2026/2027",
            StartDate: new DateOnly(2026, 10, 1),
            EndDate: new DateOnly(2027, 6, 30));

        Assert.Equal(SchoolYearState.Preparing, SchoolYearStateEvaluator.EvaluateState(custom, new DateOnly(2026, 9, 30)));
        Assert.Equal(SchoolYearState.Active, SchoolYearStateEvaluator.EvaluateState(custom, new DateOnly(2026, 10, 1)));
        Assert.Equal(SchoolYearState.Active, SchoolYearStateEvaluator.EvaluateState(custom, new DateOnly(2027, 6, 30)));
        Assert.Equal(SchoolYearState.Closed, SchoolYearStateEvaluator.EvaluateState(custom, new DateOnly(2027, 7, 1)));
    }

    [Fact]
    public void YearWithNoRowUsesDefaultsDerivedFromName()
    {
        SchoolYearCalendar generated = SchoolYearCalendar.CreateDefault("2028/2029");
        Assert.Equal(new DateOnly(2028, 8, 1), generated.StartDate);
        Assert.Equal(new DateOnly(2029, 7, 31), generated.EndDate);
        Assert.Null(generated.ClosedAt);
        Assert.Null(generated.ReopenUntil);
    }

    [Theory]
    [InlineData(2026, 7, 31, "2025/2026")]
    [InlineData(2026, 8, 1, "2026/2027")]
    [InlineData(2026, 8, 31, "2026/2027")]
    [InlineData(2026, 9, 1, "2026/2027")]
    [InlineData(2026, 12, 31, "2026/2027")]
    [InlineData(2027, 1, 1, "2026/2027")]
    [InlineData(2027, 7, 31, "2026/2027")]
    [InlineData(2027, 8, 1, "2027/2028")]
    public void FromDateComputesAugustThroughJulyYear(int year, int month, int day, string expectedYear)
    {
        DateOnly date = new(year, month, day);
        Assert.Equal(expectedYear, SchoolYearCalendar.FromDate(date));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("2026")]
    [InlineData("2026-2027")]
    [InlineData("2026/2028")]
    [InlineData("abcd/efgh")]
    [InlineData("2026/2025")]
    public void InvalidSchoolYearNameIsRejected(string invalidYear)
    {
        Assert.Throws<ArgumentException>(() => SchoolYearCalendar.CreateDefault(invalidYear));
    }

    [Fact]
    public void StoredClosedYearWithFollowingPreparingYearResolvesToFollowingYear()
    {
        // August rollover rule: In August, sessions move to the preparing year once the previous year closes
        var year2026 = Calendar2026 with
        {
            ClosedAt = new DateTime(2027, 8, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        var year2027 = SchoolYearCalendar.CreateDefault("2027/2028");

        var calendarList = new[] { year2026, year2027 };
        var augustFirst = new DateOnly(2027, 8, 1);

        string resolved = SchoolYearStateEvaluator.ResolveDefaultYear(
            storedYear: "2026/2027",
            calendarYears: calendarList,
            today: augustFirst,
            fallbackYear: "2026/2027");

        Assert.Equal("2027/2028", resolved);
    }

    [Fact]
    public void StoredActiveYearRemainsDefaultBeforeItCloses()
    {
        var year2026 = Calendar2026;
        var year2027 = SchoolYearCalendar.CreateDefault("2027/2028");
        var calendarList = new[] { year2026, year2027 };

        var july31 = new DateOnly(2027, 7, 31);
        string resolved = SchoolYearStateEvaluator.ResolveDefaultYear(
            storedYear: "2026/2027",
            calendarYears: calendarList,
            today: july31,
            fallbackYear: "2026/2027");

        Assert.Equal("2026/2027", resolved);
    }

    [Fact]
    public void EmptyCalendarFallsBackToComputedCurrentAcademicYear()
    {
        string fallback = "2026/2027";
        string resolved = SchoolYearStateEvaluator.ResolveDefaultYear(
            storedYear: null,
            calendarYears: Array.Empty<SchoolYearCalendar>(),
            today: new DateOnly(2026, 10, 1),
            fallbackYear: fallback);

        Assert.Equal(fallback, resolved);
    }

    [Fact]
    public void StoredClosedYearWithoutFollowingPreparingYearKeepsStoredClosedYear()
    {
        var year2026 = Calendar2026 with
        {
            ClosedAt = new DateTime(2027, 8, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        var calendarList = new[] { year2026 };

        string resolved = SchoolYearStateEvaluator.ResolveDefaultYear(
            storedYear: "2026/2027",
            calendarYears: calendarList,
            today: new DateOnly(2027, 8, 1),
            fallbackYear: "2027/2028");

        Assert.Equal("2026/2027", resolved);
    }

    [Fact]
    public void NullStoredYearPicksActiveYearWhenPresent()
    {
        var pastClosed = SchoolYearCalendar.CreateDefault("2025/2026") with
        {
            ClosedAt = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        var currentActive = Calendar2026;
        var nextPreparing = SchoolYearCalendar.CreateDefault("2027/2028");

        string resolved = SchoolYearStateEvaluator.ResolveDefaultYear(
            storedYear: null,
            calendarYears: new[] { pastClosed, currentActive, nextPreparing },
            today: new DateOnly(2026, 10, 1),
            fallbackYear: "2026/2027");

        Assert.Equal("2026/2027", resolved);
    }

    [Fact]
    public void WritableStateCheckAcceptsPreparingActiveAndReopened()
    {
        Assert.True(SchoolYearStateEvaluator.IsWritable(SchoolYearState.Preparing));
        Assert.True(SchoolYearStateEvaluator.IsWritable(SchoolYearState.Active));
        Assert.True(SchoolYearStateEvaluator.IsWritable(SchoolYearState.Reopened));
        Assert.False(SchoolYearStateEvaluator.IsWritable(SchoolYearState.Closed));
    }

    [Theory]
    [InlineData("2026-08-01T00:30:00+14:00", "2026/2027")]
    [InlineData("2026-07-31T23:30:00-12:00", "2025/2026")]
    public void SchoolYearUsesTheSuppliedOffsetDateAtAugustBoundary(string timestamp, string expectedYear)
    {
        var localInstant = DateTimeOffset.Parse(timestamp, System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(expectedYear, SchoolYearCalendar.FromDateTime(localInstant));
        Assert.Equal(expectedYear == Calendar2026.SchoolYear ? SchoolYearState.Active : SchoolYearState.Preparing,
            SchoolYearStateEvaluator.EvaluateState(Calendar2026, localInstant));
        Assert.Equal(expectedYear, SchoolYearStateEvaluator.ResolveDefaultYear(
            null, [SchoolYearCalendar.CreateDefault("2025/2026"), Calendar2026], localInstant, "fallback"));
    }

    [Fact]
    public void CurrentSchoolYearUsesProviderTimeZoneAtAugustBoundary()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("School +14", TimeSpan.FromHours(14), "School +14", "School +14");
        var clock = new ZonedClock(new DateTimeOffset(2026, 7, 31, 12, 30, 0, TimeSpan.Zero), zone);

        Assert.Equal("2026/2027", SchoolYearCalendar.FromTimeProvider(clock));
    }

    private sealed class ZonedClock(DateTimeOffset utcNow, TimeZoneInfo localTimeZone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
        public override TimeZoneInfo LocalTimeZone => localTimeZone;
    }
}
