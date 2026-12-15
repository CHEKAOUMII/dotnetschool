// Review #9 (2026-12-15): tenant calendar reads must be side-effect free
// for read-only subscriptions. TenantSchoolCalendar.RefreshAsync persists an
// expired-reopen settlement only when ITenantCalendarSettlementPolicy allows
// it; otherwise it applies the same settlement shape virtually to the
// snapshot. These tests pin the pure predicate/transform the refresh path
// is built from (the persisted path itself is covered by the PostgreSQL
// multi-school fixtures the coordinator runs centrally).
using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class TenantCalendarSettlementReview9Tests
{
    private static readonly DateTime Now = new(2026, 10, 28, 12, 0, 0, DateTimeKind.Utc);

    private static SchoolYearCalendar ExpiredReopen() => new(
        SchoolYear: "2025/2026",
        StartDate: new DateOnly(2025, 9, 1),
        EndDate: new DateOnly(2026, 7, 31),
        ClosedAt: new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
        ReopenUntil: new DateTime(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc),
        ReopenReason: "first-reopen",
        ReopenedByUserId: 7,
        ReopenedAt: new DateTime(2026, 10, 17, 0, 0, 0, DateTimeKind.Utc),
        PersistedState: SchoolYearState.Reopened);

    [Fact]
    public void ExpiredReopenIsACandidateAndVirtualSettlementKeepsOriginalClose()
    {
        SchoolYearCalendar year = ExpiredReopen();

        Assert.True(TenantSchoolCalendar.RequiresExpiredSettlement(year, Now));

        SchoolYearCalendar settled = TenantSchoolCalendar.SettleExpiredYearForSnapshot(year, Now);
        Assert.Equal(new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc), settled.ClosedAt);
        Assert.Null(settled.ReopenUntil);
        Assert.Null(settled.ReopenReason);
        Assert.Null(settled.ReopenedByUserId);
        Assert.Null(settled.ReopenedAt);
        Assert.Equal(SchoolYearState.Closed, settled.PersistedState);

        // The persisted shape is untouched: virtual settlement writes nothing.
        Assert.Equal(new DateTime(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc), year.ReopenUntil);
        Assert.Equal(SchoolYearState.Reopened, year.PersistedState);
    }

    [Fact]
    public void NaturalCloseIsACandidateAndVirtualSettlementStampsNow()
    {
        SchoolYearCalendar year = new(
            SchoolYear: "2025/2026",
            StartDate: new DateOnly(2025, 9, 1),
            EndDate: new DateOnly(2026, 7, 31));

        Assert.True(TenantSchoolCalendar.RequiresExpiredSettlement(year, Now));

        SchoolYearCalendar settled = TenantSchoolCalendar.SettleExpiredYearForSnapshot(year, Now);
        Assert.Equal(Now, settled.ClosedAt);
        Assert.Equal(SchoolYearState.Closed, settled.PersistedState);
    }

    [Fact]
    public void ActiveReopenIsNotACandidateAndPassesThroughUnchanged()
    {
        SchoolYearCalendar year = ExpiredReopen() with
        {
            ReopenUntil = new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc),
        };

        Assert.False(TenantSchoolCalendar.RequiresExpiredSettlement(year, Now));

        IReadOnlyList<SchoolYearCalendar> applied =
            TenantSchoolCalendar.ApplyExpiredSettlementForSnapshot([year], Now);
        Assert.Same(year, Assert.Single(applied));
    }

    [Fact]
    public void ExplicitlyClosedYearIsNotACandidate()
    {
        SchoolYearCalendar year = new(
            SchoolYear: "2025/2026",
            StartDate: new DateOnly(2025, 9, 1),
            EndDate: new DateOnly(2026, 7, 31),
            ClosedAt: new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
            PersistedState: SchoolYearState.Closed);

        Assert.False(TenantSchoolCalendar.RequiresExpiredSettlement(year, Now));
    }

    [Fact]
    public void VirtualSnapshotReportsExpiredReopenAsClosed()
    {
        IReadOnlyList<SchoolYearCalendar> applied =
            TenantSchoolCalendar.ApplyExpiredSettlementForSnapshot([ExpiredReopen()], Now);
        var snapshot = new SchoolYearCalendarSnapshot(applied, TimeProvider.System);

        Assert.True(snapshot.IsClosed("2025/2026"));
    }
}
