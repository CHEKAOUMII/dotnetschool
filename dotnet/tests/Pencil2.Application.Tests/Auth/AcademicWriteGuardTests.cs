using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.Application.Tests.Auth;

/// <summary>
/// Unit tests for <see cref="AcademicWriteGuard"/> (D-SA11, D-SA2).
/// Follows CA1707 naming rules (no underscores in test names) and strict analyzer standards.
/// </summary>
public sealed class AcademicWriteGuardTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string SecondaryCycle = "cycle_secondary";

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FakeCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        private readonly HashSet<string> _closedYears;

        public FakeCalendarSnapshot(params string[] closedYears)
        {
            _closedYears = new HashSet<string>(closedYears, StringComparer.Ordinal);
        }

        public bool IsClosed(string schoolYear) => _closedYears.Contains(schoolYear);
    }

    private static ActorContext CreateActor(string role, string cycle = SecondaryCycle, long userId = 101) =>
        new(userId, cycle, new HashSet<string>(StringComparer.Ordinal) { role });

    private static AcademicWriteGuard CreateGuard(
        ActorContext actor,
        ISchoolYearCalendarSnapshot snapshot) =>
        new(new StubActorProvider(actor), snapshot, new FixedClock());

    [Fact]
    public void RequireAllowsWriteWhenCapabilityGrantedAndYearIsOpen()
    {
        ActorContext actor = CreateActor(Roles.Directeur);
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        AcademicWriteGuard guard = CreateGuard(actor, snapshot);

        AcademicWriteIntent intent = AcademicWriteIntent.ForGrade(ActiveYear, section: "3APIC-1", subjectCode: "MATH");
        string cycle = guard.Require(intent);

        Assert.Equal(SecondaryCycle, cycle);

        AcademicWriteDecision decision = guard.Evaluate(intent);
        Assert.True(decision.IsAllowed);
        Assert.False(decision.IsRefused);
        Assert.Null(decision.Code);
        Assert.Null(decision.Reason);
    }

    [Fact]
    public void DestinationPreparationRefusesNewWritesUntilTheSwitchCompletes()
    {
        MutableSwitchGate switchGate = new() { IsPreparing = true };
        AcademicWriteGuard guard = new(
            new StubActorProvider(CreateActor(Roles.Directeur)),
            () => new FakeCalendarSnapshot(),
            new FixedClock(),
            switchGate);
        AcademicWriteIntent intent = AcademicWriteIntent.ForGrade(ActiveYear);

        Assert.Equal(AcademicWriteGuardErrorCodes.DestinationSwitching, guard.Evaluate(intent).Code);
        BusinessRuleException refused = Assert.Throws<BusinessRuleException>(() => guard.Require(intent));
        Assert.Equal(AcademicWriteGuardErrorCodes.DestinationSwitching, refused.Code);

        switchGate.IsPreparing = false;
        Assert.Equal(SecondaryCycle, guard.Require(intent));
    }

    private sealed class MutableSwitchGate : ISessionSwitchGate
    {
        public bool IsPreparing { get; set; }
    }

    [Fact]
    public void RequireRefusesWriteWhenActorLacksCapability()
    {
        ActorContext actor = CreateActor(Roles.Specialiste);
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        AcademicWriteGuard guard = CreateGuard(actor, snapshot);

        AcademicWriteIntent intent = AcademicWriteIntent.ForGrade(ActiveYear);

        AuthorizationException exception = Assert.Throws<AuthorizationException>(() => guard.Require(intent));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, exception.Code);

        AcademicWriteDecision decision = guard.Evaluate(intent);
        Assert.False(decision.IsAllowed);
        Assert.True(decision.IsRefused);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, decision.Code);
        Assert.Equal(AcademicWriteGuard.DefaultForbiddenReason, decision.Reason);
    }

    [Fact]
    public void RequireRefusesWriteWhenYearIsClosedWithYearClosedCode()
    {
        ActorContext actor = CreateActor(Roles.Directeur);
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        AcademicWriteGuard guard = CreateGuard(actor, snapshot);

        AcademicWriteIntent intent = AcademicWriteIntent.ForGrade(ClosedYear, section: "1APIC-1", subjectCode: "ARABIC");

        BusinessRuleException exception = Assert.Throws<BusinessRuleException>(() => guard.Require(intent));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, exception.Code);
        Assert.Equal(AcademicWriteGuard.DefaultYearClosedReason, exception.Message);

        AcademicWriteDecision decision = guard.Evaluate(intent);
        Assert.False(decision.IsAllowed);
        Assert.True(decision.IsRefused);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, decision.Code);
        Assert.Equal(AcademicWriteGuard.DefaultYearClosedReason, decision.Reason);
    }

    [Fact]
    public void RequireFailsClosedWhenCalendarSnapshotIsNull()
    {
        ActorContext actor = CreateActor(Roles.Directeur);
        AcademicWriteGuard guard = new(new StubActorProvider(actor), () => null, new FixedClock());

        AcademicWriteIntent intent = AcademicWriteIntent.ForGrade(ActiveYear);

        BusinessRuleException exception = Assert.Throws<BusinessRuleException>(() => guard.Require(intent));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, exception.Code);

        AcademicWriteDecision decision = guard.Evaluate(intent);
        Assert.False(decision.IsAllowed);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, decision.Code);
    }

    [Fact]
    public void RequireRefusesWriteWhenActorCycleIsMissing()
    {
        ActorContext actor = new(101, string.Empty, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        AcademicWriteGuard guard = CreateGuard(actor, snapshot);

        AcademicWriteIntent intent = AcademicWriteIntent.ForGrade(ActiveYear);

        AuthorizationException exception = Assert.Throws<AuthorizationException>(() => guard.Require(intent));
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, exception.Code);

        AcademicWriteDecision decision = guard.Evaluate(intent);
        Assert.False(decision.IsAllowed);
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, decision.Code);
    }

    [Fact]
    public void RequireRefusesWriteWhenSchoolYearIsNullOrEmpty()
    {
        ActorContext actor = CreateActor(Roles.Directeur);
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        AcademicWriteGuard guard = CreateGuard(actor, snapshot);

        AcademicWriteIntent intent = new(Capability.GradesWrite, string.Empty);

        BusinessRuleException exception = Assert.Throws<BusinessRuleException>(() => guard.Require(intent));
        Assert.Equal(AcademicWriteGuardErrorCodes.InvalidSchoolYear, exception.Code);
        Assert.Equal(AcademicWriteGuard.DefaultYearRequiredReason, exception.Message);

        AcademicWriteDecision decision = guard.Evaluate(intent);
        Assert.False(decision.IsAllowed);
        Assert.Equal(AcademicWriteGuardErrorCodes.InvalidSchoolYear, decision.Code);
    }

    [Fact]
    public void CapabilityCheckPrecedesClosedYearCheck()
    {
        ActorContext unauthorizedActor = CreateActor(Roles.Specialiste);
        FakeCalendarSnapshot snapshot = new(ClosedYear);
        AcademicWriteGuard guard = CreateGuard(unauthorizedActor, snapshot);

        AcademicWriteIntent intent = AcademicWriteIntent.ForGrade(ClosedYear);

        AuthorizationException exception = Assert.Throws<AuthorizationException>(() => guard.Require(intent));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, exception.Code);

        AcademicWriteDecision decision = guard.Evaluate(intent);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, decision.Code);
    }

    [Fact]
    public void DynamicSnapshotAccessorReflectsCalendarChanges()
    {
        ActorContext actor = CreateActor(Roles.Directeur);
        bool isClosed = false;
        AcademicWriteGuard guard = new(new StubActorProvider(actor), () => new FakeCalendarSnapshot(isClosed ? [ActiveYear] : []), new FixedClock());

        AcademicWriteIntent intent = AcademicWriteIntent.ForGrade(ActiveYear);

        Assert.Equal(SecondaryCycle, guard.Require(intent));

        isClosed = true;

        BusinessRuleException exception = Assert.Throws<BusinessRuleException>(() => guard.Require(intent));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, exception.Code);
    }

    [Fact]
    public void AcademicWriteIntentPreservesAllContextProperties()
    {
        DateOnly testDate = new(2026, 10, 15);
        AcademicWriteIntent intent = new(
            Capability.AbsencesWrite,
            ActiveYear,
            Section: "2APIC-3",
            SubjectCode: "PHYSICS",
            TermCode: "1",
            Date: testDate,
            Month: "10");

        Assert.Equal(Capability.AbsencesWrite, intent.Capability);
        Assert.Equal(ActiveYear, intent.SchoolYear);
        Assert.Equal("2APIC-3", intent.Section);
        Assert.Equal("PHYSICS", intent.SubjectCode);
        Assert.Equal("1", intent.TermCode);
        Assert.Equal(testDate, intent.Date);
        Assert.Equal("10", intent.Month);
    }

    [Fact]
    public void AcademicWriteIntentFactoryMethodsProduceValidIntents()
    {
        DateOnly date = new(2026, 11, 2);
        AcademicWriteIntent gradeIntent = AcademicWriteIntent.ForGrade(ActiveYear, "1APIC-1", "MATH", "2");
        Assert.Equal(Capability.GradesWrite, gradeIntent.Capability);
        Assert.Equal(ActiveYear, gradeIntent.SchoolYear);
        Assert.Equal("1APIC-1", gradeIntent.Section);
        Assert.Equal("MATH", gradeIntent.SubjectCode);
        Assert.Equal("2", gradeIntent.TermCode);

        AcademicWriteIntent absenceDateIntent = AcademicWriteIntent.ForAbsenceDate(ActiveYear, date, "1APIC-1");
        Assert.Equal(Capability.AbsencesWrite, absenceDateIntent.Capability);
        Assert.Equal(ActiveYear, absenceDateIntent.SchoolYear);
        Assert.Equal(date, absenceDateIntent.Date);
        Assert.Equal("1APIC-1", absenceDateIntent.Section);

        AcademicWriteIntent absenceMonthIntent = AcademicWriteIntent.ForAbsenceMonth(ActiveYear, "11", "1APIC-1");
        Assert.Equal(Capability.AbsencesWrite, absenceMonthIntent.Capability);
        Assert.Equal(ActiveYear, absenceMonthIntent.SchoolYear);
        Assert.Equal("11", absenceMonthIntent.Month);
        Assert.Equal("1APIC-1", absenceMonthIntent.Section);

        AcademicWriteIntent yearIntent = AcademicWriteIntent.ForYear(Capability.StudentsWrite, ActiveYear);
        Assert.Equal(Capability.StudentsWrite, yearIntent.Capability);
        Assert.Equal(ActiveYear, yearIntent.SchoolYear);
    }

    [Fact]
    public void RequireThrowsArgumentNullExceptionWhenIntentIsNull()
    {
        ActorContext actor = CreateActor(Roles.Directeur);
        FakeCalendarSnapshot snapshot = new();
        AcademicWriteGuard guard = CreateGuard(actor, snapshot);

        Assert.Throws<ArgumentNullException>(() => guard.Require(null!));
        Assert.Throws<ArgumentNullException>(() => guard.Evaluate(null!));
    }
}
