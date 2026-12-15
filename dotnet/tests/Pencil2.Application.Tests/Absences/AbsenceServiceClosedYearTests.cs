using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.Application.Tests.Absences;

public sealed class AbsenceServiceClosedYearTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string ActorCycle = "C";

    private static readonly ActorContext Principal =
        new(10, ActorCycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public int ExecuteCalls { get; private set; }
        public int ActiveUnitId { get; private set; }

        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            ExecuteAsync(async token =>
            {
                await work(token);
                return 0;
            }, ct);

        public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        {
            int previous = ActiveUnitId;
            ActiveUnitId = ++ExecuteCalls;
            try
            {
                return await work(ct);
            }
            finally
            {
                ActiveUnitId = previous;
            }
        }
    }

    private sealed class StubResolver : IAbsenceStudentResolver
    {
        public Task<AbsenceStudentOwner?> ResolveAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(new AbsenceStudentOwner(1, studentCode, cycleCode, ForeignCycle: false));

        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(
            IReadOnlyList<(string StudentCode, string SchoolYear)> keys, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceStudentOwner?>>(
                keys.Select(k => new AbsenceStudentOwner(1, k.StudentCode, cycleCode, ForeignCycle: false)).ToList());

        public Task<AbsenceStudentOwner?> FindByIdAsync(
            long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(new AbsenceStudentOwner(id, "ST-1", cycleCode, ForeignCycle: false));
    }

    private sealed class FakeAbsenceRepository : IAbsenceRepository
    {
        public List<Absence> Upserts { get; } = [];
        public int DeleteCalls { get; private set; }
        public int FindUnitId { get; private set; }
        public int DeleteUnitId { get; private set; }
        public AbsenceDto? ExistingRow { get; set; }
        public StubUnitOfWork? Unit { get; set; }

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(
            long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);

        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(
            string section, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);

        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default)
        {
            Upserts.Add(row);
            return Task.FromResult(1);
        }

        public Task<AbsenceDto?> FindByIdAsync(long id, CancellationToken ct = default)
        {
            FindUnitId = Unit?.ActiveUnitId ?? 0;
            return Task.FromResult(ExistingRow);
        }

        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default)
        {
            DeleteUnitId = Unit?.ActiveUnitId ?? 0;
            DeleteCalls++;
            return Task.FromResult(1);
        }

        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            DeleteCalls++;
            return Task.FromResult(1);
        }

        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>([]);

        public Task<MonthlyAbsenceImportResult> ApplyMonthlyBatchAsync(
            string schoolYear, string cycleCode, IReadOnlyList<MonthlyAbsenceWrite> writes, CancellationToken ct = default) =>
            Task.FromResult(new MonthlyAbsenceImportResult(writes.Count, 0, 0));

        public Task<int> SaveDailyAbsencesAsync(
            string schoolYear, string cycleCode, string section, DateOnly absenceDate,
            IReadOnlyList<AbsenceDay> dayRows, IReadOnlyList<string> deleteStudentCodes, CancellationToken ct = default) =>
            Task.FromResult(dayRows.Count);

        public Task SaveSessionStatusesAsync(
            string schoolYear, string cycleCode, string section, DateOnly sessionDate,
            IReadOnlyList<ClassSessionStatus> statuses, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private static (AbsenceService Service, FakeAbsenceRepository Repo) CreateService()
    {
        var uow = new StubUnitOfWork();
        var repo = new FakeAbsenceRepository { Unit = uow };
        var resolver = new StubResolver();
        var actor = new StubActorProvider(Principal);
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var service = new AbsenceService(repo, resolver, uow, actor, null, null, guard);
        return (service, repo);
    }

    [Fact]
    public async Task ImportMonthlyAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, repo) = CreateService();

        var writes = new[] { new MonthlyAbsenceWrite("ST-1", "2025-10", AbsenceType.Unjustified, 0, 2) };

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.ImportMonthlyAsync(ClosedYear, writes));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);

        var result = await service.ImportMonthlyAsync(ActiveYear, writes);
        Assert.Equal(1, result.Applied);
    }

    [Fact]
    public async Task DeleteByIdAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, repo) = CreateService();

        repo.ExistingRow = new AbsenceDto(
            1, 10, "ST-1", "Test", "1A", new DateOnly(2025, 10, 1), "2025-10", AbsenceType.Unjustified, 2, 0, null, ClosedYear, ActorCycle);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.DeleteByIdAsync(1));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Equal(0, repo.DeleteCalls);

        repo.ExistingRow = new AbsenceDto(
            2, 10, "ST-1", "Test", "1A", new DateOnly(2026, 10, 1), "2026-10", AbsenceType.Unjustified, 2, 0, null, ActiveYear, ActorCycle);

        int deleted = await service.DeleteByIdAsync(2);
        Assert.Equal(1, deleted);
        Assert.Equal(1, repo.DeleteCalls);
        Assert.True(repo.FindUnitId > 0);
        Assert.Equal(repo.FindUnitId, repo.DeleteUnitId);
    }

    private sealed class DefaultFindByIdRepository : IAbsenceRepository
    {
        public int DeleteCalls { get; private set; }

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => Task.FromResult(1);
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default)
        {
            DeleteCalls++;
            return Task.FromResult(1);
        }
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(0);
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>([]);
    }

    [Fact]
    public async Task DeleteByIdAsyncFailsWithoutDeletingWhenFindByIdIsUnimplemented()
    {
        var repo = new DefaultFindByIdRepository();
        var actor = new StubActorProvider(Principal);
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var service = new AbsenceService(repo, new StubResolver(), new StubUnitOfWork(), actor, null, null, guard);

        await Assert.ThrowsAsync<NotSupportedException>(() => service.DeleteByIdAsync(1));
        Assert.Equal(0, repo.DeleteCalls);
    }

    [Fact]
    public async Task DeleteByIdAsyncReturnsZeroWithoutDeletingWhenRowIsMissingOrForeignCycle()
    {
        var (service, repo) = CreateService();

        repo.ExistingRow = null;
        Assert.Equal(0, await service.DeleteByIdAsync(99));
        Assert.Equal(0, repo.DeleteCalls);

        repo.ExistingRow = new AbsenceDto(
            3, 10, "ST-1", "Test", "1A", new DateOnly(2025, 10, 1), "2025-10",
            AbsenceType.Unjustified, 2, 0, null, ClosedYear, "Q");
        Assert.Equal(0, await service.DeleteByIdAsync(3));
        Assert.Equal(0, repo.DeleteCalls);
    }

    [Fact]
    public async Task DeleteByIdAsyncRefusesBlankAndNonCurrentYearWithoutDeleting()
    {
        var (service, repo) = CreateService();

        repo.ExistingRow = new AbsenceDto(
            4, 10, "ST-1", "Test", "1A", new DateOnly(2026, 10, 1), "2026-10",
            AbsenceType.Unjustified, 2, 0, null, "   ", ActorCycle);
        BusinessRuleException blankEx = await Assert.ThrowsAsync<BusinessRuleException>(() => service.DeleteByIdAsync(4));
        Assert.Equal(AcademicWriteGuardErrorCodes.InvalidSchoolYear, blankEx.Code);
        Assert.Equal(0, repo.DeleteCalls);

        repo.ExistingRow = new AbsenceDto(
            5, 10, "ST-1", "Test", "1A", new DateOnly(2024, 10, 1), "2024-10",
            AbsenceType.Unjustified, 2, 0, null, "2024/2025", ActorCycle);
        BusinessRuleException nonCurrentEx = await Assert.ThrowsAsync<BusinessRuleException>(() => service.DeleteByIdAsync(5));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, nonCurrentEx.Code);
        Assert.Equal(0, repo.DeleteCalls);
    }

    [Fact]
    public async Task DeleteByYearAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, repo) = CreateService();

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.DeleteByYearAsync(ClosedYear));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Equal(0, repo.DeleteCalls);

        await service.DeleteByYearAsync(ActiveYear);
        Assert.Equal(1, repo.DeleteCalls);
    }

    [Fact]
    public async Task SaveOneAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, repo) = CreateService();

        var closedRow = new Absence
        {
            StudentCode = "ST-1",
            SchoolYear = ClosedYear,
            Month = "2025-10",
            AbsenceType = AbsenceType.Unjustified,
            Hours = 2,
        };

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SaveOneAsync(closedRow));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);

        var activeRow = new Absence
        {
            StudentCode = "ST-1",
            SchoolYear = ActiveYear,
            AbsenceDate = new DateOnly(2026, 10, 15),
            Month = "2026-10",
            AbsenceType = AbsenceType.Unjustified,
            Hours = 2,
        };

        var result = await service.SaveOneAsync(activeRow);
        Assert.True(result.Success);
        Assert.Single(repo.Upserts);
    }

    [Fact]
    public async Task SaveBulkAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, repo) = CreateService();

        var closedRows = new[]
        {
            new Absence
            {
                StudentCode = "ST-1",
                SchoolYear = ClosedYear,
                Month = "2025-10",
                AbsenceType = AbsenceType.Unjustified,
                Hours = 2,
            },
        };

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SaveBulkAsync(closedRows));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);

        var activeRows = new[]
        {
            new Absence
            {
                StudentCode = "ST-1",
                SchoolYear = ActiveYear,
                Month = "2026-10",
                AbsenceType = AbsenceType.Unjustified,
                Hours = 2,
            },
        };

        var result = await service.SaveBulkAsync(activeRows);
        Assert.True(result.Success);
        Assert.Single(repo.Upserts);
    }

    [Fact]
    public async Task ReplaceByYearAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, repo) = CreateService();

        var closedRows = new[]
        {
            new Absence
            {
                StudentCode = "ST-1",
                SchoolYear = ClosedYear,
                Month = "2025-10",
                AbsenceType = AbsenceType.Unjustified,
                Hours = 2,
            },
        };

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.ReplaceByYearAsync(ClosedYear, closedRows, confirm: true));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);

        var activeRows = new[]
        {
            new Absence
            {
                StudentCode = "ST-1",
                SchoolYear = ActiveYear,
                Month = "2026-10",
                AbsenceType = AbsenceType.Unjustified,
                Hours = 2,
            },
        };

        var result = await service.ReplaceByYearAsync(ActiveYear, activeRows, confirm: true);
        Assert.True(result.Success);
    }
}
