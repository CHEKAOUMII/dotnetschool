using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Students;

/// <summary>
/// The registered unit of work is <see cref="GatedUnitOfWork"/>. Bulk status runs
/// its year lookup and its write inside that gate, on the shared database side.
/// </summary>
public sealed class StudentStatusBulkGateTests
{
    private const string OpenYear = "2026/2027";
    private const string ClosedYear = "2025/2026";

    [Fact]
    public async Task BulkStatusEntersTheSharedGateBeforeTheYearLookup()
    {
        using DatabaseLifecycle lifecycle = new();
        Probe probe = new();
        RecordingUnit inner = new(probe);
        GatedUnitOfWork gated = new(inner, lifecycle);
        YearRepository repo = Repository(probe, (1, OpenYear));
        StudentCommandService service = Service(repo, gated);

        InvalidOperationException locked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateStatusBulkAsync([(1, StudentStatusCodes.Dropout)]));

        Assert.Contains("no work can start", locked.Message, StringComparison.Ordinal);
        Assert.Equal(0, inner.Executions);
        Assert.Empty(repo.YearLookups);

        lifecycle.MarkOpen();
        int updated = await service.UpdateStatusBulkAsync([(1, StudentStatusCodes.Dropout)]);

        Assert.Equal(1, updated);
        Assert.Equal(1, inner.Executions);
        Assert.False(gated.LastDataTransactionRolledBack);
        Assert.True(repo.YearLookupInsideUnit);
        Assert.True(repo.UpdateInsideUnit);
    }

    [Fact]
    public async Task ClosedYearInsideTheGateRollsTheInnerUnitBack()
    {
        using DatabaseLifecycle lifecycle = new();
        lifecycle.MarkOpen();
        Probe probe = new();
        RecordingUnit inner = new(probe);
        GatedUnitOfWork gated = new(inner, lifecycle);
        YearRepository repo = Repository(probe, (2, ClosedYear));
        StudentCommandService service = Service(repo, gated);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UpdateStatusBulkAsync([(2, StudentStatusCodes.Expelled)]));

        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.True(gated.LastDataTransactionRolledBack);
        Assert.True(inner.LastDataTransactionRolledBack);
        Assert.True(repo.YearLookupInsideUnit);
        Assert.Empty(repo.Updates);
    }

    private static YearRepository Repository(Probe probe, params (long Id, string Year)[] years)
    {
        YearRepository repo = new(probe);
        foreach ((long id, string year) in years)
        {
            repo.Years[id] = year;
        }

        return repo;
    }

    private static StudentCommandService Service(YearRepository repo, IUnitOfWork unit)
    {
        ActorStub actor = new(new ActorContext(
            1, "C", new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur }));
        return new StudentCommandService(
            repo, actor, unit, new AcademicWriteGuard(actor, new ClosedSnapshot(), Clock()), Clock());
    }

    private static FixedClock Clock() => new();

    private sealed class Probe
    {
        public int Depth { get; set; }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class ClosedSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.Ordinal);
    }

    private sealed class ActorStub(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class RecordingUnit(Probe probe) : IUnitOfWork, IDataTransactionObservation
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
            probe.Depth++;
            try
            {
                return await work(ct).ConfigureAwait(false);
            }
            catch
            {
                LastDataTransactionRolledBack = true;
                throw;
            }
            finally
            {
                probe.Depth--;
            }
        }
    }

    private sealed class YearRepository(Probe probe) : IStudentRepository
    {

        public Dictionary<long, string> Years { get; } = [];

        public List<long[]> YearLookups { get; } = [];

        public List<IReadOnlyList<(long StudentId, string Status)>> Updates { get; } = [];

        public bool YearLookupInsideUnit { get; private set; }

        public bool UpdateInsideUnit { get; private set; }

        public Task<IReadOnlyList<StudentRecordYear>> ListRecordYearsByIdsAsync(
            IReadOnlyCollection<long> studentIds, string cycleCode, CancellationToken ct = default)
        {
            YearLookups.Add(studentIds.ToArray());
            YearLookupInsideUnit = probe.Depth > 0;
            return Task.FromResult<IReadOnlyList<StudentRecordYear>>(studentIds
                .Where(Years.ContainsKey)
                .Select(id => new StudentRecordYear(id, Years[id]))
                .ToList());
        }

        public Task<int> UpdateStatusBulkAsync(
            IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default)
        {
            Updates.Add(items);
            UpdateInsideUnit = probe.Depth > 0;
            return Task.FromResult(items.Count);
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

        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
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

        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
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
