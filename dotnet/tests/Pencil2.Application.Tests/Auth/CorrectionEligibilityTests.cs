using Pencil2.Application.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

public sealed class CorrectionEligibilityTests
{
    private const string PreviousYear = "2025/2026";
    private const string CurrentYear = "2026/2027";
    private const string FutureYear = "2027/2028";
    private const string MalformedYear = "2025-2026";

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    // October 15, 2026 belongs to academic year 2026/2027.
    private static readonly TimeProvider Clock =
        new FixedTimeProvider(new DateTimeOffset(2026, 10, 15, 10, 0, 0, TimeSpan.Zero));

    private static ActorContext CreateActor(params string[] roles) =>
        new(1, "CYCLE1", new HashSet<string>(roles, StringComparer.Ordinal));

    [Fact]
    public void IsHistoricalSchoolYearReturnsTrueForPreviousYear()
    {
        bool result = CorrectionEligibility.IsHistoricalSchoolYear(PreviousYear, Clock);

        Assert.True(result);
    }

    [Fact]
    public void IsHistoricalSchoolYearReturnsFalseForCurrentYear()
    {
        bool result = CorrectionEligibility.IsHistoricalSchoolYear(CurrentYear, Clock);

        Assert.False(result);
    }

    [Fact]
    public void IsHistoricalSchoolYearReturnsFalseForFutureYear()
    {
        bool result = CorrectionEligibility.IsHistoricalSchoolYear(FutureYear, Clock);

        Assert.False(result);
    }

    [Theory]
    [InlineData(MalformedYear)]
    [InlineData("2025/2027")]
    [InlineData("invalid")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void IsHistoricalSchoolYearReturnsFalseForMalformedOrEmptyYear(string? year)
    {
        bool result = CorrectionEligibility.IsHistoricalSchoolYear(year, Clock);

        Assert.False(result);
    }

    [Fact]
    public void IsHistoricalSchoolYearThrowsForNullClock()
    {
        Assert.Throws<ArgumentNullException>(() => CorrectionEligibility.IsHistoricalSchoolYear(PreviousYear, null!));
    }

    [Fact]
    public void CanCorrectHistoricalYearReturnsTrueWhenActorHasBothCapabilitiesForPreviousYear()
    {
        ActorContext actor = CreateActor(Roles.Directeur);
        AcademicWriteIntent intent = AcademicWriteIntent.ForYear(Capability.StudentsWrite, PreviousYear);

        bool result = CorrectionEligibility.CanCorrectHistoricalYear(actor, intent, Clock);

        Assert.True(result);
    }

    [Fact]
    public void CanCorrectHistoricalYearReturnsFalseWhenMissingYearReopen()
    {
        // Censeur has GradesWrite but not YearReopen.
        ActorContext actor = CreateActor(Roles.Censeur);
        AcademicWriteIntent intent = AcademicWriteIntent.ForYear(Capability.GradesWrite, PreviousYear);

        bool result = CorrectionEligibility.CanCorrectHistoricalYear(actor, intent, Clock);

        Assert.False(result);
    }

    [Fact]
    public void CanCorrectHistoricalYearReturnsFalseWhenMissingOperationCapability()
    {
        // Censeur has StaffWrite, but not UserAdmin (or YearReopen).
        ActorContext actor = CreateActor(Roles.Censeur);
        AcademicWriteIntent intent = AcademicWriteIntent.ForYear(Capability.UserAdmin, PreviousYear);

        bool result = CorrectionEligibility.CanCorrectHistoricalYear(actor, intent, Clock);

        Assert.False(result);
    }

    [Fact]
    public void CanCorrectHistoricalYearReturnsFalseForSpecialisteActor()
    {
        // Spécialiste has StudentsWrite, but not YearReopen.
        ActorContext actor = CreateActor(Roles.Specialiste);
        AcademicWriteIntent intent = AcademicWriteIntent.ForYear(Capability.StudentsWrite, PreviousYear);

        bool result = CorrectionEligibility.CanCorrectHistoricalYear(actor, intent, Clock);

        Assert.False(result);
    }

    [Fact]
    public void CanCorrectHistoricalYearReturnsFalseForCurrentOrFutureYear()
    {
        ActorContext actor = CreateActor(Roles.Directeur);
        AcademicWriteIntent currentIntent = AcademicWriteIntent.ForYear(Capability.StudentsWrite, CurrentYear);
        AcademicWriteIntent futureIntent = AcademicWriteIntent.ForYear(Capability.StudentsWrite, FutureYear);

        Assert.False(CorrectionEligibility.CanCorrectHistoricalYear(actor, currentIntent, Clock));
        Assert.False(CorrectionEligibility.CanCorrectHistoricalYear(actor, futureIntent, Clock));
    }

    [Fact]
    public void CanCorrectHistoricalYearReturnsFalseForMalformedYear()
    {
        ActorContext actor = CreateActor(Roles.Directeur);
        AcademicWriteIntent intent = AcademicWriteIntent.ForYear(Capability.StudentsWrite, MalformedYear);

        bool result = CorrectionEligibility.CanCorrectHistoricalYear(actor, intent, Clock);

        Assert.False(result);
    }

    [Fact]
    public void CanCorrectHistoricalYearReturnsFalseForNullActorOrIntent()
    {
        ActorContext actor = CreateActor(Roles.Directeur);
        AcademicWriteIntent intent = AcademicWriteIntent.ForYear(Capability.StudentsWrite, PreviousYear);

        Assert.False(CorrectionEligibility.CanCorrectHistoricalYear(null, intent, Clock));
        Assert.False(CorrectionEligibility.CanCorrectHistoricalYear(actor, null!, Clock));
    }
}
