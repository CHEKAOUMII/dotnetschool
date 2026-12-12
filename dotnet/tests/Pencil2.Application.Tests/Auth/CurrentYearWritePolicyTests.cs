using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

public sealed class CurrentYearWritePolicyTests
{
    [Theory]
    [InlineData("2025/2026", AcademicWriteGuardErrorCodes.NonCurrentYear)]
    [InlineData("2027/2028", AcademicWriteGuardErrorCodes.NonCurrentYear)]
    [InlineData("2026/2028", AcademicWriteGuardErrorCodes.InvalidSchoolYear)]
    public void OpenCalendarCannotAuthorizeNonCurrentOrMalformedYears(string year, string expectedCode)
    {
        var actor = new StubActorProvider(new ActorContext(1, "C", new HashSet<string> { Roles.Directeur }));
        var guard = new AcademicWriteGuard(actor, new OpenSnapshot(), new FixedClock());
        AcademicWriteDecision decision = guard.Evaluate(AcademicWriteIntent.ForYear(Capability.StudentsWrite, year));
        Assert.False(decision.IsAllowed);
        Assert.Equal(expectedCode, decision.Code);
    }

    [Fact]
    public void CurrentYearWriteRespectsCalendarClosure()
    {
        var actor = new StubActorProvider(new ActorContext(1, "C", new HashSet<string> { Roles.Directeur }));
        var guard = new AcademicWriteGuard(actor, new OpenSnapshot(), new FixedClock());
        Assert.True(guard.Evaluate(AcademicWriteIntent.ForYear(Capability.StudentsWrite, "2026/2027")).IsAllowed);
        var closedGuard = new AcademicWriteGuard(actor, new ClosedSnapshot(), new FixedClock());
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed,
            closedGuard.Evaluate(AcademicWriteIntent.ForYear(Capability.StudentsWrite, "2026/2027")).Code);
    }

    [Theory]
    [InlineData(2026, 7, 31, "2025/2026")]
    [InlineData(2026, 8, 1, "2026/2027")]
    public void BoundaryUsesClockRatherThanSelectedYear(int year, int month, int day, string currentYear)
    {
        var actor = new StubActorProvider(new ActorContext(1, "C", new HashSet<string> { Roles.Directeur }));
        var guard = new AcademicWriteGuard(actor, new OpenSnapshot(), new DateClock(year, month, day));
        Assert.True(guard.Evaluate(AcademicWriteIntent.ForYear(Capability.StudentsWrite, currentYear)).IsAllowed);
    }

    private sealed class OpenSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => false;
    }

    private sealed class ClosedSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => true;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class DateClock(int year, int month, int day) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(year, month, day, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
