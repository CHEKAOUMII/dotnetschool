using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class SchoolCalendarExpiryTests
{
    private static readonly DateTime Now = new(2026, 10, 28, 12, 0, 0, DateTimeKind.Utc);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private sealed class FakeCalendarRepository : ISchoolYearCalendarRepository
    {
        public Dictionary<string, SchoolYearCalendar> Years { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<SchoolYearCalendar> Saves { get; } = [];

        public void Seed(SchoolYearCalendar calendar) => Years[calendar.SchoolYear] = calendar;

        public Task<IReadOnlyList<SchoolYearCalendar>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SchoolYearCalendar>>(Years.Values.ToList());

        public Task<SchoolYearCalendar?> GetByYearAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(Years.TryGetValue(schoolYear.Trim(), out SchoolYearCalendar? year) ? year : null);

        public Task<SchoolYearCalendar> SaveAsync(SchoolYearCalendar calendar, CancellationToken ct = default)
        {
            Saves.Add(calendar);
            Years[calendar.SchoolYear] = calendar;
            return Task.FromResult(calendar);
        }

        public Task CloseAsync(string schoolYear, DateTime closedAt, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task ReopenAsync(
            string schoolYear,
            long userId,
            DateTime reopenedAt,
            DateTime reopenUntil,
            string reason,
            CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    [Fact]
    public async Task RefreshClearsExpiredReopen()
    {
        var repo = new FakeCalendarRepository();
        repo.Seed(new(
            SchoolYear: "2025/2026",
            StartDate: new DateOnly(2025, 9, 1),
            EndDate: new DateOnly(2026, 7, 31),
            ClosedAt: new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
            ReopenUntil: new DateTime(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc),
            ReopenReason: "first-reopen",
            ReopenedByUserId: 7,
            ReopenedAt: new DateTime(2026, 10, 17, 0, 0, 0, DateTimeKind.Utc),
            PersistedState: SchoolYearState.Reopened));
        var calendar = new SchoolCalendar(repo, new FixedClock());

        await calendar.RefreshAsync();

        SchoolYearCalendar saved = Assert.Single(repo.Saves);
        Assert.Equal("2025/2026", saved.SchoolYear);
        Assert.Null(saved.ReopenUntil);
        Assert.Null(saved.ReopenReason);
        Assert.Null(saved.ReopenedByUserId);
        Assert.Null(saved.ReopenedAt);
        Assert.Equal(new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc), saved.ClosedAt);
        Assert.True(calendar.Snapshot.IsClosed("2025/2026"));
    }

    [Fact]
    public async Task RefreshPersistsNaturalClose()
    {
        var repo = new FakeCalendarRepository();
        repo.Seed(new(
            SchoolYear: "2025/2026",
            StartDate: new DateOnly(2025, 9, 1),
            EndDate: new DateOnly(2026, 7, 31)));
        var calendar = new SchoolCalendar(repo, new FixedClock());

        await calendar.RefreshAsync();

        SchoolYearCalendar saved = Assert.Single(repo.Saves);
        Assert.Equal(Now, saved.ClosedAt);
        Assert.Equal(SchoolYearState.Closed, saved.PersistedState);
        Assert.True(calendar.Snapshot.IsClosed("2025/2026"));
    }

    [Fact]
    public async Task RefreshKeepsActiveReopen()
    {
        var repo = new FakeCalendarRepository();
        repo.Seed(new(
            SchoolYear: "2025/2026",
            StartDate: new DateOnly(2025, 9, 1),
            EndDate: new DateOnly(2026, 7, 31),
            ClosedAt: new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
            ReopenUntil: new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc),
            ReopenReason: "active-reopen",
            ReopenedByUserId: 7,
            ReopenedAt: new DateTime(2026, 10, 27, 0, 0, 0, DateTimeKind.Utc),
            PersistedState: SchoolYearState.Reopened));
        var calendar = new SchoolCalendar(repo, new FixedClock());

        await calendar.RefreshAsync();

        Assert.Empty(repo.Saves);
        Assert.False(calendar.Snapshot.IsClosed("2025/2026"));
    }

    [Fact]
    public async Task RefreshLeavesExplicitlyClosedAlone()
    {
        var repo = new FakeCalendarRepository();
        repo.Seed(new(
            SchoolYear: "2025/2026",
            StartDate: new DateOnly(2025, 9, 1),
            EndDate: new DateOnly(2026, 7, 31),
            ClosedAt: new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
            PersistedState: SchoolYearState.Closed));
        var calendar = new SchoolCalendar(repo, new FixedClock());

        await calendar.RefreshAsync();

        Assert.Empty(repo.Saves);
        Assert.True(calendar.Snapshot.IsClosed("2025/2026"));
    }
}
