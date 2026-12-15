using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Calendar;

public sealed class SchoolCalendarServiceTests
{
    private const string OpenYear = "2026/2027";
    private const string ClosedYear = "2025/2026";

    private static readonly DateTime Now = new(2026, 10, 28, 12, 0, 0, DateTimeKind.Utc);

    private static ActorContext PrincipalActor() =>
        new(7, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    private static ActorContext ViewerActor() =>
        new(9, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Specialiste });

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private sealed class FakeCalendar : ISchoolCalendar
    {
        public ISchoolYearCalendarSnapshot Snapshot => PermissiveSchoolYearCalendarSnapshot.Instance;

        public int RefreshCalls { get; private set; }

        public Task RefreshAsync(CancellationToken ct = default)
        {
            RefreshCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCalendarRepository : ISchoolYearCalendarRepository
    {
        public Dictionary<string, SchoolYearCalendar> Years { get; } = new(StringComparer.OrdinalIgnoreCase);

        public int SaveCalls { get; private set; }

        public int CloseCalls { get; private set; }

        public int ReopenCalls { get; private set; }

        public (long UserId, DateTime ReopenedAt, DateTime ReopenUntil, string Reason)? LastReopen { get; private set; }

        public void Seed(SchoolYearCalendar calendar) => Years[calendar.SchoolYear] = calendar;

        public Task<IReadOnlyList<SchoolYearCalendar>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SchoolYearCalendar>>(Years.Values.ToList());

        public Task<SchoolYearCalendar?> GetByYearAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(Years.TryGetValue(schoolYear.Trim(), out SchoolYearCalendar? year) ? year : null);

        public Task<SchoolYearCalendar> SaveAsync(SchoolYearCalendar calendar, CancellationToken ct = default)
        {
            SaveCalls++;
            Years[calendar.SchoolYear] = calendar;
            return Task.FromResult(calendar);
        }

        public Task CloseAsync(string schoolYear, DateTime closedAt, CancellationToken ct = default)
        {
            CloseCalls++;
            if (Years.TryGetValue(schoolYear.Trim(), out SchoolYearCalendar? existing))
            {
                Years[schoolYear.Trim()] = existing with
                {
                    ClosedAt = closedAt,
                    ReopenUntil = null,
                    ReopenReason = null,
                    ReopenedByUserId = null,
                    ReopenedAt = null,
                    PersistedState = SchoolYearState.Closed,
                };
            }
            else
            {
                SchoolYearCalendar defaults = SchoolYearCalendar.CreateDefault(schoolYear.Trim());
                Years[schoolYear.Trim()] = defaults with
                {
                    ClosedAt = closedAt,
                    PersistedState = SchoolYearState.Closed,
                };
            }

            return Task.CompletedTask;
        }

        public Task ReopenAsync(
            string schoolYear,
            long userId,
            DateTime reopenedAt,
            DateTime reopenUntil,
            string reason,
            CancellationToken ct = default)
        {
            ReopenCalls++;
            LastReopen = (userId, reopenedAt, reopenUntil, reason);
            if (Years.TryGetValue(schoolYear.Trim(), out SchoolYearCalendar? existing))
            {
                Years[schoolYear.Trim()] = existing with
                {
                    ReopenedByUserId = userId,
                    ReopenedAt = reopenedAt,
                    ReopenUntil = reopenUntil,
                    ReopenReason = reason,
                    PersistedState = SchoolYearState.Reopened,
                };
            }
            else
            {
                SchoolYearCalendar defaults = SchoolYearCalendar.CreateDefault(schoolYear.Trim());
                Years[schoolYear.Trim()] = defaults with
                {
                    ClosedAt = reopenedAt,
                    ReopenedByUserId = userId,
                    ReopenedAt = reopenedAt,
                    ReopenUntil = reopenUntil,
                    ReopenReason = reason,
                    PersistedState = SchoolYearState.Reopened,
                };
            }

            return Task.CompletedTask;
        }
    }

    private static SchoolYearCalendar OpenCalendar() =>
        new(
            SchoolYear: OpenYear,
            StartDate: new DateOnly(2026, 9, 1),
            EndDate: new DateOnly(2027, 7, 31));

    private static SchoolYearCalendar ClosedCalendar() =>
        new(
            SchoolYear: ClosedYear,
            StartDate: new DateOnly(2025, 9, 1),
            EndDate: new DateOnly(2026, 7, 31),
            ClosedAt: new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc),
            PersistedState: SchoolYearState.Closed);

    private static (SchoolCalendarService Service, FakeCalendarRepository Repo, FakeCalendar Calendar)
        CreateService(ActorContext? actor = null)
    {
        var repo = new FakeCalendarRepository();
        var calendar = new FakeCalendar();
        var service = new SchoolCalendarService(
            repo, calendar, new StubActorProvider(actor ?? PrincipalActor()), new FixedClock());
        return (service, repo, calendar);
    }

    [Fact]
    public async Task DeferredRefreshPreservesAuthorizationAndDoesNotChangeTheOriginalService()
    {
        var (viewer, deniedRepo, deniedCalendar) = CreateService(ViewerActor());
        await Assert.ThrowsAsync<AuthorizationException>(() =>
            viewer.WithDeferredRefresh().ReopenYearAsync(ClosedYear, "Review"));
        Assert.Equal(0, deniedRepo.ReopenCalls);
        Assert.Equal(0, deniedCalendar.RefreshCalls);

        var (service, repo, calendar) = CreateService();
        repo.Seed(ClosedCalendar());
        var deferred = service.WithDeferredRefresh();
        Assert.Equal(0, repo.ReopenCalls);
        await deferred.ReopenYearAsync(ClosedYear, "Review");
        Assert.Equal(1, repo.ReopenCalls);
        Assert.Equal(0, calendar.RefreshCalls);
        await service.CloseYearAsync(ClosedYear);
        Assert.Equal(1, calendar.RefreshCalls);
    }

    [Fact]
    public async Task ReopenRequiresReason()
    {
        var (service, repo, calendar) = CreateService();
        repo.Seed(ClosedCalendar());

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.ReopenYearAsync(ClosedYear, "  ", Now.AddDays(3)));
        Assert.Equal(SchoolCalendarErrorCodes.ReopenReasonRequired, ex.Code);
        Assert.Equal(0, repo.ReopenCalls);
        Assert.Equal(0, calendar.RefreshCalls);
    }

    [Fact]
    public async Task ReopenDefaultsUntilToSevenDays()
    {
        var (service, repo, _) = CreateService();
        repo.Seed(ClosedCalendar());

        await service.ReopenYearAsync(ClosedYear, "قرار المجلس", null);

        Assert.NotNull(repo.LastReopen);
        Assert.Equal(Now.AddDays(7), repo.LastReopen.Value.ReopenUntil);
    }

    [Fact]
    public async Task ReopenCapsUntilAtThirtyDays()
    {
        var (service, repo, _) = CreateService();
        repo.Seed(ClosedCalendar());

        await service.ReopenYearAsync(ClosedYear, "قرار المجلس", Now.AddDays(45));

        Assert.NotNull(repo.LastReopen);
        Assert.Equal(Now.AddDays(30), repo.LastReopen.Value.ReopenUntil);
    }

    [Fact]
    public async Task ReopenRefusesPastUntil()
    {
        var (service, repo, calendar) = CreateService();
        repo.Seed(ClosedCalendar());

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.ReopenYearAsync(ClosedYear, "قرار المجلس", Now.AddDays(-1)));
        Assert.Equal(SchoolCalendarErrorCodes.ReopenUntilInvalid, ex.Code);
        Assert.Equal(0, repo.ReopenCalls);
        Assert.Equal(0, calendar.RefreshCalls);
    }

    [Fact]
    public async Task ReopenWritesFieldsRefreshesAndRecordsActor()
    {
        var (service, repo, calendar) = CreateService();
        repo.Seed(ClosedCalendar());
        DateTime until = Now.AddDays(3);

        SchoolYearCalendar result = await service.ReopenYearAsync(ClosedYear, "قرار المجلس", until);

        Assert.Equal(1, repo.ReopenCalls);
        Assert.Equal(1, calendar.RefreshCalls);
        Assert.NotNull(repo.LastReopen);
        Assert.Equal(7, repo.LastReopen.Value.UserId);
        Assert.Equal(Now, repo.LastReopen.Value.ReopenedAt);
        Assert.Equal(until, repo.LastReopen.Value.ReopenUntil);
        Assert.Equal("قرار المجلس", repo.LastReopen.Value.Reason);
        Assert.Equal(until, result.ReopenUntil);
        Assert.Equal("قرار المجلس", result.ReopenReason);
    }

    [Fact]
    public async Task CloseWritesClosedAtClearsReopenAndRefreshes()
    {
        var (service, repo, calendar) = CreateService();
        repo.Seed(OpenCalendar());

        SchoolYearCalendar result = await service.CloseYearAsync(OpenYear);

        Assert.Equal(1, repo.CloseCalls);
        Assert.Equal(1, calendar.RefreshCalls);
        Assert.Equal(Now, result.ClosedAt);
        Assert.Null(result.ReopenUntil);
        Assert.Null(result.ReopenReason);
    }

    [Fact]
    public async Task CloseIsIdempotentWhenAlreadyClosed()
    {
        var (service, repo, calendar) = CreateService();
        SchoolYearCalendar closed = ClosedCalendar();
        repo.Seed(closed);

        SchoolYearCalendar result = await service.CloseYearAsync(ClosedYear);

        Assert.Equal(0, repo.CloseCalls);
        Assert.Equal(0, calendar.RefreshCalls);
        Assert.Equal(closed.ClosedAt, result.ClosedAt);
    }

    [Fact]
    public async Task UpdateDatesRefusesClosedYear()
    {
        var (service, repo, calendar) = CreateService();
        repo.Seed(ClosedCalendar());

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UpdateYearDatesAsync(ClosedYear, new DateOnly(2025, 9, 2), new DateOnly(2026, 7, 31)));
        Assert.Equal(SchoolCalendarErrorCodes.YearDatesLocked, ex.Code);
        Assert.Equal(0, repo.SaveCalls);
        Assert.Equal(0, calendar.RefreshCalls);
    }

    [Fact]
    public async Task UpdateDatesSavesOpenYearAndRefreshes()
    {
        var (service, repo, calendar) = CreateService();
        repo.Seed(OpenCalendar());

        SchoolYearCalendar result = await service.UpdateYearDatesAsync(
            OpenYear, new DateOnly(2026, 9, 2), new DateOnly(2027, 7, 30));

        Assert.Equal(1, repo.SaveCalls);
        Assert.Equal(1, calendar.RefreshCalls);
        Assert.Equal(new DateOnly(2026, 9, 2), result.StartDate);
        Assert.Equal(new DateOnly(2027, 7, 30), result.EndDate);
    }

    [Fact]
    public async Task UpdateDatesCreatesMissingYear()
    {
        var (service, _, _) = CreateService();

        SchoolYearCalendar result = await service.UpdateYearDatesAsync(
            "2027/2028", new DateOnly(2027, 9, 1), new DateOnly(2028, 7, 31));

        Assert.Equal("2027/2028", result.SchoolYear);
        Assert.Equal(new DateOnly(2027, 9, 1), result.StartDate);
        Assert.Equal(new DateOnly(2028, 7, 31), result.EndDate);
    }

    [Theory]
    [InlineData(2026, 9, 2, 2026, 9, 1)]
    [InlineData(2026, 9, 1, 2026, 9, 1)]
    public async Task UpdateDatesRefusesBadRange(
        int startYear, int startMonth, int startDay, int endYear, int endMonth, int endDay)
    {
        var (service, repo, _) = CreateService();
        repo.Seed(OpenCalendar());

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UpdateYearDatesAsync(
                OpenYear,
                new DateOnly(startYear, startMonth, startDay),
                new DateOnly(endYear, endMonth, endDay)));
        Assert.Equal(SchoolCalendarErrorCodes.InvalidYearDates, ex.Code);
        Assert.Equal(0, repo.SaveCalls);
    }

    [Fact]
    public async Task WritesAreRefusedForViewer()
    {
        var (service, _, _) = CreateService(ViewerActor());

        await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.ReopenYearAsync(ClosedYear, "قرار المجلس", Now.AddDays(3)));
        await Assert.ThrowsAsync<AuthorizationException>(() => service.CloseYearAsync(OpenYear));
        await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.UpdateYearDatesAsync(OpenYear, new DateOnly(2026, 9, 1), new DateOnly(2027, 7, 31)));
    }
}
