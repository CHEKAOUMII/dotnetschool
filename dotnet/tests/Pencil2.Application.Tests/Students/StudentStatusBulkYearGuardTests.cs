using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

/// <summary>
/// The bulk student-status year guard is one cycle-scoped lookup inside the same
/// unit of work as the batch write.
/// </summary>
public sealed class StudentStatusBulkYearGuardTests
{
    private const string OpenYear = "2026/2027";
    private const string ClosedYear = "2025/2026";

    [Fact]
    public async Task ValidIdsAreLookedUpOnceInsideTheUnit()
    {
        RecordingUnit unit = new();
        YearRepository repo = Repository(
            (1, OpenYear),
            (2, OpenYear));
        StudentCommandService service = Service(repo, unit);

        int updated = await service.UpdateStatusBulkAsync(
        [
            (1, StudentStatusCodes.Dropout),
            (1, StudentStatusCodes.Expelled),
            (2, "bogus"),
            (0, StudentStatusCodes.Dropout),
            (-4, StudentStatusCodes.Dropout),
            (long.MaxValue, StudentStatusCodes.Dropout),
            (99, StudentStatusCodes.Dropout),
        ]);

        Assert.Equal(1, unit.Executions);
        Assert.False(unit.LastDataTransactionRolledBack);
        long[] lookedUp = Assert.Single(repo.YearLookups);
        Assert.Equal([1L, 2L, 99L], lookedUp);
        IReadOnlyList<(long StudentId, string Status)> written = Assert.Single(repo.Updates);
        Assert.Equal(7, written.Count);
        Assert.Equal(7, updated);
        Assert.Equal(0, repo.GetByIdCalls);
    }

    [Fact]
    public async Task ClosedDataSchoolYearRollsTheUnitBackBeforeTheWrite()
    {
        RecordingUnit unit = new();
        YearRepository repo = Repository((1, OpenYear), (2, ClosedYear));
        StudentCommandService service = Service(repo, unit);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UpdateStatusBulkAsync(
            [
                (1, StudentStatusCodes.Dropout),
                (2, StudentStatusCodes.Expelled),
            ]));

        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Equal(1, unit.Executions);
        Assert.True(unit.LastDataTransactionRolledBack);
        Assert.Empty(repo.Updates);
        Assert.Single(repo.YearLookups);
    }

    [Fact]
    public async Task InvalidStatusStillRefusesAClosedDataSchoolYear()
    {
        RecordingUnit unit = new();
        YearRepository repo = Repository((4, ClosedYear));
        StudentCommandService service = Service(repo, unit);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UpdateStatusBulkAsync([(4, "not-a-status")]));

        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.True(unit.LastDataTransactionRolledBack);
        Assert.Empty(repo.Updates);
    }

    [Fact]
    public async Task InvalidIdsSkipTheYearLookupAndStillEnterTheUnit()
    {
        RecordingUnit unit = new();
        YearRepository repo = Repository();
        StudentCommandService service = Service(repo, unit);

        await service.UpdateStatusBulkAsync(
        [
            (0, StudentStatusCodes.Dropout),
            (-1, StudentStatusCodes.Dropout),
            (long.MaxValue, StudentStatusCodes.Expelled),
        ]);

        Assert.Equal(1, unit.Executions);
        Assert.Empty(repo.YearLookups);
        Assert.Single(repo.Updates);
    }

    [Fact]
    public async Task OversizedBatchAndMissingCapabilityStayOutsideTheUnit()
    {
        RecordingUnit unit = new();
        YearRepository repo = Repository((1, OpenYear));
        StudentCommandService service = Service(repo, unit);
        List<(long StudentId, string Status)> oversized = Enumerable.Range(1, Student.MaxStatusBulkBatch + 1)
            .Select(id => ((long)id, StudentStatusCodes.Active))
            .ToList();

        await Assert.ThrowsAsync<StudentValidationException>(() => service.UpdateStatusBulkAsync(oversized));

        StudentCommandService viewer = new(
            repo,
            new ActorStub(new ActorContext(9, "C", new HashSet<string>(StringComparer.Ordinal) { Roles.Viewer })),
            unit,
            new AcademicWriteGuard(
                new ActorStub(new ActorContext(9, "C", new HashSet<string>(StringComparer.Ordinal) { Roles.Viewer })),
                new ClosedHistoricalSnapshot(),
                Clock()),
            Clock());
        AuthorizationException denied = await Assert.ThrowsAsync<AuthorizationException>(() =>
            viewer.UpdateStatusBulkAsync([(1, StudentStatusCodes.Active)]));

        Assert.Equal(AuthorizationErrorCodes.Forbidden, denied.Code);
        Assert.Equal(0, unit.Executions);
        Assert.Empty(repo.YearLookups);
        Assert.Empty(repo.Updates);
    }

    [Fact]
    public async Task UnreadableDataSchoolYearRollsTheUnitBackBeforeTheWrite()
    {
        RecordingUnit unit = new();
        YearRepository repo = Repository((8, "not-a-year"));
        StudentCommandService service = Service(repo, unit);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UpdateStatusBulkAsync([(8, StudentStatusCodes.Dropout)]));

        Assert.Equal(AcademicWriteGuardErrorCodes.InvalidSchoolYear, ex.Code);
        Assert.True(unit.LastDataTransactionRolledBack);
        Assert.Empty(repo.Updates);
    }

    [Fact]
    public async Task ArchiveFailureInsideTheWriteRollsTheUnitBack()
    {
        RecordingUnit unit = new();
        YearRepository repo = Repository((1, OpenYear));
        repo.UpdateError = RosterArchiveException.ForStudent(1, "ST-1", new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        StudentCommandService service = Service(repo, unit);

        await Assert.ThrowsAsync<RosterArchiveException>(() =>
            service.UpdateStatusBulkAsync([(1, StudentStatusCodes.Dropout)]));

        Assert.Equal(1, unit.Executions);
        Assert.True(unit.LastDataTransactionRolledBack);
        Assert.Single(repo.Updates);
    }

    private static YearRepository Repository(params (long Id, string Year)[] years)
    {
        YearRepository repo = new();
        foreach ((long id, string year) in years)
        {
            repo.Years[id] = year;
        }

        return repo;
    }

    private static StudentCommandService Service(YearRepository repo, RecordingUnit unit)
    {
        ActorStub actor = new(new ActorContext(
            1, "C", new HashSet<string>(StringComparer.Ordinal) { Roles.Principal }));
        AcademicWriteGuard guard = new(actor, new ClosedHistoricalSnapshot(), Clock());
        return new StudentCommandService(repo, actor, unit, guard, Clock());
    }

    private static FixedClock Clock() => new();

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class ClosedHistoricalSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.Ordinal);
    }

    private sealed class ActorStub(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class RecordingUnit : IUnitOfWork, IDataTransactionObservation
    {
        public int Executions { get; private set; }

        public bool LastDataTransactionRolledBack { get; private set; }

        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            ExecuteAsync<object?>(async token =>
            {
                await work(token).ConfigureAwait(false);
                return null;
            }, ct);

        public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        {
            Executions++;
            LastDataTransactionRolledBack = false;
            try
            {
                return await work(ct).ConfigureAwait(false);
            }
            catch
            {
                LastDataTransactionRolledBack = true;
                throw;
            }
        }
    }

    private sealed class YearRepository : IStudentRepository
    {
        public Dictionary<long, string> Years { get; } = [];

        public List<long[]> YearLookups { get; } = [];

        public List<IReadOnlyList<(long StudentId, string Status)>> Updates { get; } = [];

        public int GetByIdCalls { get; private set; }

        public Exception? UpdateError { get; set; }

        public Task<IReadOnlyList<StudentRecordYear>> ListRecordYearsByIdsAsync(
            IReadOnlyCollection<long> studentIds, string cycleCode, CancellationToken ct = default)
        {
            YearLookups.Add(studentIds.ToArray());
            List<StudentRecordYear> rows = studentIds
                .Where(Years.ContainsKey)
                .Select(id => new StudentRecordYear(id, Years[id]))
                .ToList();
            return Task.FromResult<IReadOnlyList<StudentRecordYear>>(rows);
        }

        public Task<int> UpdateStatusBulkAsync(
            IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default)
        {
            Updates.Add(items);
            if (UpdateError is not null)
            {
                throw UpdateError;
            }

            return Task.FromResult(items.Count);
        }

        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default)
        {
            GetByIdCalls++;
            throw new NotSupportedException();
        }

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
            string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Student?> GetByCodeAsync(
            string code, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Student>> SearchAsync(
            string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<long> InsertAsync(Student student, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<BulkUpsertResult> UpsertBulkAsync(
            IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> UpdateFieldsAsync(
            long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<StudentsByStatusResult> GetByStatusAsync(
            string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
            string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<MovementStats> GetMovementStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SetDocumentStatusAsync(
            string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<FilesBulkResult> UpsertFilesBulkAsync(
            IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
