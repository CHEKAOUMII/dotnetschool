// Pencil2 — GradeImportUndoService tests (design §9, R10.4). The service must undo
// only the latest open batch of the caller's destination, must refuse the whole
// undo on any drift, and must keep the ledger after a successful undo.
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class GradeImportUndoServiceTests
{
    private const string Year = "2025/2026";
    private const int BatchId = 10;

    private static readonly ActorContext Writer =
        new(7, CycleCodes.Collegial, new HashSet<string> { Roles.Admin });

    private static readonly ActorContext Viewer =
        new(7, CycleCodes.Collegial, new HashSet<string> { Roles.Viewer });

    private sealed class StubActor(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class ImmediateUnitOfWork : IUnitOfWork
    {
        public int Calls { get; private set; }

        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
        {
            Calls++;
            return work(ct);
        }

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        {
            Calls++;
            return work(ct);
        }
    }

    private sealed class FakeImportStore : IGradeImportStore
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
            throw new NotImplementedException();

        public Task<int> CreateBatchAsync(GradeImportBatch batch, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task CompleteBatchAsync(
            int batchId, int inserted, int updated, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task AddChangesAsync(
            IReadOnlyList<GradeImportChange> changes, CancellationToken ct = default) =>
            throw new NotImplementedException();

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

    private static GradeImportBatch Batch(int id = BatchId, string year = Year) =>
        new()
        {
            Id = id,
            SchoolYear = year,
            CycleCode = CycleCodes.Collegial,
            Section = "1/1",
            SubjectCode = "MATH",
            Semester = "1",
            FileName = "grades.xlsx",
        };

    private static GradeRecord Grade(int id, double? grade, string? absence = null) =>
        new()
        {
            Id = id,
            SchoolYear = Year,
            CycleCode = CycleCodes.Collegial,
            StudentCode = "G100000001",
            Section = "1/1",
            Subject = "الرياضيات (فرض 1)",
            SubjectCode = "MATH",
            Assessment = "EXAM_1",
            Grade = grade,
            Absence = absence,
            Semester = "1",
        };

    private static GradeImportChange Change(
        int gradeId,
        string action,
        double? newGrade,
        string? newAbsence = null,
        double? oldGrade = null,
        string? oldAbsence = null) =>
        new()
        {
            BatchId = BatchId,
            GradeId = gradeId,
            Action = action,
            OldGrade = oldGrade,
            OldAbsence = oldAbsence,
            NewGrade = newGrade,
            NewAbsence = newAbsence,
        };

    private static (GradeImportUndoService Service, FakeImportStore Store, ImmediateUnitOfWork Unit)
        Create(ActorContext? actor = null)
    {
        var store = new FakeImportStore();
        var unit = new ImmediateUnitOfWork();
        var clock = new ImportTestClock();
        var actorProvider = new StubActor(actor ?? Writer);
        var guard = new AcademicWriteGuard(actorProvider, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var service = new GradeImportUndoService(
            store, actorProvider, unit, clock, guard);
        return (service, store, unit);
    }

    [Fact]
    public async Task UndoesInsertsAndRestoresUpdatesInOneUnitOfWork()
    {
        (GradeImportUndoService service, FakeImportStore store, ImmediateUnitOfWork unit) = Create();
        store.Batches[BatchId] = Batch();
        store.LatestBatchId = BatchId;
        store.Changes.Add(Change(101, GradeImportChangeActions.Insert, 15));
        store.Changes.Add(Change(
            102, GradeImportChangeActions.Update, newGrade: 14,
            oldGrade: 12, oldAbsence: GradeValues.JustifiedAbsence));
        store.Grades[101] = Grade(101, 15);
        store.Grades[102] = Grade(102, 14);

        GradeUndoResult result = await service.UndoLatestAsync(Year, BatchId);

        Assert.True(result.Undone);
        Assert.Equal(BatchId, result.BatchId);
        Assert.Equal(1, result.InsertedDeleted);
        Assert.Equal(1, result.UpdatedRestored);
        Assert.Null(result.ErrorCode);
        Assert.Equal([101], store.Deleted);
        GradeRestoreRow restore = Assert.Single(store.Restored);
        Assert.Equal(102, restore.GradeId);
        Assert.Equal(12, restore.Grade);
        Assert.Equal(GradeValues.JustifiedAbsence, restore.Absence);
        Assert.Equal(BatchId, store.UndoneBatchId);
        Assert.NotNull(store.UndoneAt);
        Assert.Equal(1, unit.Calls);
    }

    [Fact]
    public async Task AnyDriftedCellRefusesTheWholeUndo()
    {
        (GradeImportUndoService service, FakeImportStore store, _) = Create();
        store.Batches[BatchId] = Batch();
        store.LatestBatchId = BatchId;
        store.Changes.Add(Change(101, GradeImportChangeActions.Insert, 15));
        store.Changes.Add(Change(102, GradeImportChangeActions.Insert, 14));
        store.Grades[101] = Grade(101, 16);
        store.Grades[102] = Grade(102, 14);

        GradeUndoResult result = await service.UndoLatestAsync(Year, BatchId);

        Assert.False(result.Undone);
        Assert.Equal(ImportErrorCodes.GradeUndoConflict, result.ErrorCode);
        Assert.Equal([101], result.Conflicts);
        Assert.Empty(store.Deleted);
        Assert.Empty(store.Restored);
        Assert.Null(store.UndoneAt);
    }

    [Fact]
    public async Task AbsenceDriftAlsoRefusesTheUndo()
    {
        (GradeImportUndoService service, FakeImportStore store, _) = Create();
        store.Batches[BatchId] = Batch();
        store.LatestBatchId = BatchId;
        store.Changes.Add(Change(101, GradeImportChangeActions.Insert, null,
            newAbsence: GradeValues.JustifiedAbsence));
        store.Grades[101] = Grade(101, null, absence: null);

        GradeUndoResult result = await service.UndoLatestAsync(Year, BatchId);

        Assert.False(result.Undone);
        Assert.Equal(ImportErrorCodes.GradeUndoConflict, result.ErrorCode);
        Assert.Equal([101], result.Conflicts);
    }

    [Fact]
    public async Task MissingGradeRowsAreConflicts()
    {
        (GradeImportUndoService service, FakeImportStore store, _) = Create();
        store.Batches[BatchId] = Batch();
        store.LatestBatchId = BatchId;
        store.Changes.Add(Change(101, GradeImportChangeActions.Insert, 15));

        GradeUndoResult result = await service.UndoLatestAsync(Year, BatchId);

        Assert.False(result.Undone);
        Assert.Equal(ImportErrorCodes.GradeUndoConflict, result.ErrorCode);
        Assert.Equal([101], result.Conflicts);
        Assert.Empty(store.Deleted);
    }

    [Fact]
    public async Task RefusesWhenTheBatchIsNotTheLatestOpenOne()
    {
        (GradeImportUndoService service, FakeImportStore store, _) = Create();
        store.Batches[BatchId] = Batch();
        store.Batches[11] = Batch(11);
        store.LatestBatchId = 11;
        store.Changes.Add(Change(101, GradeImportChangeActions.Insert, 15));
        store.Grades[101] = Grade(101, 15);

        GradeUndoResult result = await service.UndoLatestAsync(Year, BatchId);

        Assert.False(result.Undone);
        Assert.Equal(ImportErrorCodes.GradeUndoNotLatest, result.ErrorCode);
        Assert.Empty(store.Deleted);
        Assert.Null(store.UndoneAt);
    }

    [Fact]
    public async Task RefusesAnAlreadyUndoneBatch()
    {
        (GradeImportUndoService service, FakeImportStore store, _) = Create();
        GradeImportBatch batch = Batch();
        batch.UndoneAt = DateTime.UtcNow;
        store.Batches[BatchId] = batch;
        store.LatestBatchId = BatchId;

        GradeUndoResult result = await service.UndoLatestAsync(Year, BatchId);

        Assert.False(result.Undone);
        Assert.Equal(ImportErrorCodes.GradeUndoAlreadyDone, result.ErrorCode);
        Assert.Empty(store.Deleted);
    }

    [Fact]
    public async Task UnknownBatchesAreNotFound()
    {
        (GradeImportUndoService service, _, _) = Create();

        GradeUndoResult result = await service.UndoLatestAsync(Year, 999);

        Assert.False(result.Undone);
        Assert.Equal(ImportErrorCodes.GradeUndoNotFound, result.ErrorCode);
    }

    [Fact]
    public async Task AnotherYearsBatchIsIndistinguishableFromMissing()
    {
        (GradeImportUndoService service, FakeImportStore store, _) = Create();
        store.Batches[BatchId] = Batch(year: "2024/2025");
        store.LatestBatchId = BatchId;

        GradeUndoResult result = await service.UndoLatestAsync(Year, BatchId);

        Assert.False(result.Undone);
        Assert.Equal(ImportErrorCodes.GradeUndoNotFound, result.ErrorCode);
        Assert.Empty(store.Deleted);
    }

    [Fact]
    public async Task AnUnknownLedgerActionIsAConflict()
    {
        (GradeImportUndoService service, FakeImportStore store, _) = Create();
        store.Batches[BatchId] = Batch();
        store.LatestBatchId = BatchId;
        store.Changes.Add(Change(101, "merge", 15));
        store.Grades[101] = Grade(101, 15);

        GradeUndoResult result = await service.UndoLatestAsync(Year, BatchId);

        Assert.False(result.Undone);
        Assert.Equal(ImportErrorCodes.GradeUndoConflict, result.ErrorCode);
        Assert.Equal([101], result.Conflicts);
    }

    [Fact]
    public async Task DuplicateChangeRowsForOneCellRefuseTheUndo()
    {
        (GradeImportUndoService service, FakeImportStore store, _) = Create();
        store.Batches[BatchId] = Batch();
        store.LatestBatchId = BatchId;
        store.Changes.Add(Change(101, GradeImportChangeActions.Insert, 15));
        store.Changes.Add(Change(101, GradeImportChangeActions.Insert, 15));
        store.Grades[101] = Grade(101, 15);

        GradeUndoResult result = await service.UndoLatestAsync(Year, BatchId);

        Assert.False(result.Undone);
        Assert.Equal(ImportErrorCodes.GradeUndoConflict, result.ErrorCode);
    }

    [Fact]
    public async Task ListUndoableKeepsOnlyTheLatestOpenBatchPerDestination()
    {
        (GradeImportUndoService service, FakeImportStore store, _) = Create();
        store.Batches[10] = Batch(10);
        store.Batches[11] = Batch(11);
        GradeImportBatch otherSubject = Batch(12);
        otherSubject.SubjectCode = "PHYS";
        store.Batches[12] = otherSubject;
        GradeImportBatch undone = Batch(13);
        undone.UndoneAt = DateTime.UtcNow;
        store.Batches[13] = undone;
        GradeImportBatch otherYear = Batch(14, year: "2024/2025");
        store.Batches[14] = otherYear;
        GradeImportBatch otherCycle = Batch(15);
        otherCycle.CycleCode = CycleCodes.Qualifiant;
        store.Batches[15] = otherCycle;

        IReadOnlySet<int> undoable =
            await service.ListUndoableAsync(Year, [10, 11, 12, 13, 14, 15]);

        Assert.Equal([11, 12], undoable.Order());
    }

    [Fact]
    public async Task ListUndoableIsEmptyWithoutCandidates()
    {
        (GradeImportUndoService service, _, _) = Create();

        IReadOnlySet<int> undoable = await service.ListUndoableAsync(Year, []);

        Assert.Empty(undoable);
    }

    [Fact]
    public async Task ViewerCannotListUndoable()
    {
        (GradeImportUndoService service, _, _) = Create(Viewer);

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => service.ListUndoableAsync(Year, [BatchId]));

        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
    }

    [Fact]
    public async Task ViewerCannotUndo()
    {
        (GradeImportUndoService service, FakeImportStore store, ImmediateUnitOfWork unit) =
            Create(Viewer);
        store.Batches[BatchId] = Batch();
        store.LatestBatchId = BatchId;

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => service.UndoLatestAsync(Year, BatchId));

        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
        Assert.Equal(0, unit.Calls);
        Assert.Empty(store.Deleted);
    }
}
