using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class GradeImportUndoServiceClosedYearTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string ActorCycle = CycleCodes.Collegial;

    private static readonly ActorContext Principal =
        new(10, ActorCycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Principal });

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeGradeImportStore : IGradeImportStore
    {
        public Dictionary<int, GradeImportBatch> Batches { get; } = new();
        public List<GradeImportChange> Changes { get; } = [];
        public Dictionary<int, GradeRecord> Grades { get; } = new();
        public int? LatestBatchId { get; set; }
        public List<int> Deleted { get; } = [];
        public List<GradeRestoreRow> Restored { get; } = [];
        public int UndoneBatchId { get; private set; }
        public DateTime? UndoneAt { get; private set; }

        public Task EnsureSubjectsAsync(
            IReadOnlyCollection<string> subjectLabels, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<int> CreateBatchAsync(GradeImportBatch batch, CancellationToken ct = default) =>
            Task.FromResult(1);

        public Task CompleteBatchAsync(
            int batchId, int inserted, int updated, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task AddChangesAsync(
            IReadOnlyList<GradeImportChange> changes, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<GradeImportBatch?> GetBatchAsync(int batchId, CancellationToken ct = default) =>
            Task.FromResult(Batches.TryGetValue(batchId, out GradeImportBatch? batch) ? batch : null);

        public Task<IReadOnlyList<GradeImportBatch>> ListBatchesAsync(
            IReadOnlyCollection<int> batchIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeImportBatch>>(
                [.. batchIds.Where(Batches.ContainsKey).Select(id => Batches[id])]);

        public Task<GradeImportBatch?> GetLatestOpenBatchAsync(
            string schoolYear,
            string cycleCode,
            string? section,
            string subjectCode,
            string? semester,
            CancellationToken ct = default) =>
            Task.FromResult(
                LatestBatchId is int id && Batches.TryGetValue(id, out GradeImportBatch? batch)
                    ? batch
                    : null);

        public Task<IReadOnlyList<GradeImportChange>> ListChangesAsync(
            int batchId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeImportChange>>(
                Changes.Where(change => change.BatchId == batchId).ToList());

        public Task<IReadOnlyList<GradeRecord>> ListGradesAsync(
            IReadOnlyCollection<int> gradeIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(
                gradeIds
                    .Where(Grades.ContainsKey)
                    .Select(id => Grades[id])
                    .ToList());

        public Task DeleteGradesAsync(
            IReadOnlyCollection<int> gradeIds, CancellationToken ct = default)
        {
            Deleted.AddRange(gradeIds);
            return Task.CompletedTask;
        }

        public Task RestoreGradesAsync(
            IReadOnlyList<GradeRestoreRow> rows, CancellationToken ct = default)
        {
            Restored.AddRange(rows);
            return Task.CompletedTask;
        }

        public Task MarkBatchUndoneAsync(
            int batchId, DateTime undoneAtUtc, CancellationToken ct = default)
        {
            UndoneBatchId = batchId;
            UndoneAt = undoneAtUtc;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task UndoLatestAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var store = new FakeGradeImportStore();
        store.Batches[1] = new GradeImportBatch
        {
            Id = 1,
            SchoolYear = ActiveYear,
            CycleCode = ActorCycle,
            Section = "1A",
            SubjectCode = "MATH",
            Semester = "1",
        };
        store.LatestBatchId = 1;

        var actor = new StubActorProvider(Principal);
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var service = new GradeImportUndoService(store, actor, new StubUnitOfWork(), null, guard);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UndoLatestAsync(ClosedYear, 2));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);

        GradeUndoResult result = await service.UndoLatestAsync(ActiveYear, 1);
        Assert.True(result.Undone);
    }
}
