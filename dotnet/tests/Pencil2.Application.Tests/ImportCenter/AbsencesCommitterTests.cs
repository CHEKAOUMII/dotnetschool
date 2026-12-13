using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class AbsencesCommitterTests
{
    private const string Year = "2025/2026";
    private const string Code1 = "G100000001";
    private const string Code2 = "G100000002";
    private const string FileName = "export_abs_classe_1APIC-1_mois_10.xlsx";
    private const string Hash = "SHA256HASH123";

    private static readonly ActorContext AdminActor =
        new(42, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur });

    private static readonly TimeProvider Clock = new ImportTestClock();

    private static readonly ImportContext Context =
        new(Year, "10401E", CycleCodes.Collegial, 42);

    private sealed class StubActor(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class ImmediateUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
            work(ct);
    }

    private sealed class RecordingAbsenceRepo : IAbsenceRepository
    {
        public List<MonthlyAbsenceWrite> RecordedWrites { get; } = new();
        public List<AbsenceDto> StoredAbsences { get; } = new();

        // Finding-1 lock-ordering probe: every AcquireMonthLocksAsync call in order,
        // plus the shared "locks"/"list" call sequence, so tests can prove the
        // committer locks before it reads stored totals.
        public List<IReadOnlyList<(string StudentCode, string SchoolYear, string Month)>> LockCalls { get; } = new();
        public List<string> CallOrder { get; } = new();

        /// <summary>
        /// Runs inside lock acquisition, after recording. Tests use it to simulate a
        /// concurrent daily save committing while the importer waits on the lock:
        /// under READ COMMITTED the importer's next read then sees the winner's rows.
        /// </summary>
        public Action? OnLockAcquired { get; set; }

        public Task AcquireMonthLocksAsync(
            IEnumerable<(string StudentCode, string SchoolYear, string Month)> lockKeys,
            CancellationToken ct = default)
        {
            CallOrder.Add("locks");
            LockCalls.Add(lockKeys.ToList());
            OnLockAcquired?.Invoke();
            return Task.CompletedTask;
        }

        public Task<MonthlyAbsenceImportResult> ApplyMonthlyBatchAsync(
            string schoolYear,
            string cycleCode,
            IReadOnlyList<MonthlyAbsenceWrite> writes,
            CancellationToken ct = default)
        {
            RecordedWrites.AddRange(writes);
            int applied = writes.Count(w => !w.IsCleared);
            int cleared = writes.Count(w => w.IsCleared);
            return Task.FromResult(new MonthlyAbsenceImportResult(applied, cleared, 0));
        }

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            CallOrder.Add("list");
            return Task.FromResult<IReadOnlyList<AbsenceDto>>(StoredAbsences);
        }
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeStudentRepo : IStudentRepository
    {
        public List<Student> Rows { get; } = new();
        public Dictionary<string, string> CodeCycles { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>(Rows);

        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(CodeCycles);

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeStudentResolver : IAbsenceStudentResolver
    {
        public Task<AbsenceStudentOwner?> ResolveAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(new AbsenceStudentOwner(1, studentCode, cycleCode, ForeignCycle: false));

        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(IReadOnlyList<(string StudentCode, string SchoolYear)> keys, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceStudentOwner?>>(keys.Select(k => new AbsenceStudentOwner(1, k.StudentCode, cycleCode, ForeignCycle: false)).ToList());

        public Task<AbsenceStudentOwner?> FindByIdAsync(long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class RecordingAuditSink : IImportAuditSink
    {
        public ImportCommitResult? RecordedResult { get; private set; }

        public Task RecordCommittedAsync(ImportCommitResult result, ImportContext context, CancellationToken ct = default)
        {
            RecordedResult = result;
            return Task.CompletedTask;
        }

    }

    [Fact]
    public async Task MonthlyWritesProduceTypedSummaryForThePipelineAudit()
    {
        var repo = new RecordingAbsenceRepo();
        var resolver = new FakeStudentResolver();
        var uow = new ImmediateUnitOfWork();
        var actor = new StubActor(AdminActor);
        var absenceService = new AbsenceService(repo, resolver, uow, actor, timeProvider: Clock);
        var committer = new AbsencesCommitter(absenceService, uow);

        // Row 1: Code1, month 10, justified has (2 days, 6 hours), unjustified has (0 days, 0 hours) -> cleared
        // Row 2: Code2, month 10, justified has blank (null) -> skipped, unjustified has (1 day, 3 hours)
        var validRows = new[]
        {
            new ImportRow(1, new Dictionary<string, string?>
            {
                ["code"] = Code1,
                ["month"] = "10",
                ["justified_days"] = "2",
                ["justified_hours"] = "6",
                ["unjustified_days"] = "0",
                ["unjustified_hours"] = "0",
            }),
            new ImportRow(2, new Dictionary<string, string?>
            {
                ["code"] = Code2,
                ["month"] = "10",
                ["justified_days"] = null,
                ["justified_hours"] = null,
                ["unjustified_days"] = "1",
                ["unjustified_hours"] = "3",
            }),
        };

        var review = new ImportReviewReport(
            ImportKind.Absences,
            FileName,
            TotalRows: 2,
            ValidRows: 2,
            Rejects: Array.Empty<RowReject>(),
            UnmappableCodes: Array.Empty<string>(),
            CanCommit: true);

        var metadata = new Dictionary<string, string?>
        {
            ["absence.layout"] = "L2",
            ["section"] = "1APIC-1",
            ["absence.month"] = "10",
        };

        ImportCommitResult result = await committer.CommitAsync(
            validRows, review, Context, metadata, Hash);

        // Assert write mappings
        Assert.Equal(3, repo.RecordedWrites.Count);

        // Write 1: Code1 justified (2 days, 6 hours, IsCleared: false)
        MonthlyAbsenceWrite write1 = repo.RecordedWrites[0];
        Assert.Equal(Code1, write1.StudentCode);
        Assert.Equal("10", write1.Month);
        Assert.Equal(AbsenceType.Justified, write1.AbsenceType);
        Assert.Equal(2, write1.Days);
        Assert.Equal(6, write1.Hours);
        Assert.False(write1.IsCleared);

        // Write 2: Code1 unjustified (0 days, 0 hours, IsCleared: true)
        MonthlyAbsenceWrite write2 = repo.RecordedWrites[1];
        Assert.Equal(Code1, write2.StudentCode);
        Assert.Equal("10", write2.Month);
        Assert.Equal(AbsenceType.Unjustified, write2.AbsenceType);
        Assert.Equal(0, write2.Days);
        Assert.Equal(0, write2.Hours);
        Assert.True(write2.IsCleared);

        // Write 3: Code2 unjustified (1 day, 3 hours, IsCleared: false)
        MonthlyAbsenceWrite write3 = repo.RecordedWrites[2];
        Assert.Equal(Code2, write3.StudentCode);
        Assert.Equal("10", write3.Month);
        Assert.Equal(AbsenceType.Unjustified, write3.AbsenceType);
        Assert.Equal(1, write3.Days);
        Assert.Equal(3, write3.Hours);
        Assert.False(write3.IsCleared);

        // Assert commit result
        Assert.Equal(ImportKind.Absences, result.Kind);
        Assert.Equal(FileName, result.FileName);
        Assert.Equal(3, result.CommittedRows); // 2 applied + 1 cleared = 3
        Assert.Equal(0, result.SkippedRows);
        Assert.Equal(ImportSaveState.FullySaved, result.SaveState);

        // Assert typed absence summary was attached for the shared pipeline audit owner
        Assert.NotNull(result.AbsenceSummary);
        Assert.Equal("L2", result.AbsenceSummary.Layout);
        Assert.Equal("1APIC-1", result.AbsenceSummary.Section);
        Assert.Equal(2, result.AbsenceSummary.Applied);
        Assert.Equal(1, result.AbsenceSummary.Cleared);
        Assert.Equal(0, result.AbsenceSummary.Skipped);
        Assert.Single(result.AbsenceSummary.Months);
        Assert.Equal("10", result.AbsenceSummary.Months[0]);
    }

    [Fact]
    public async Task HalfBlankPairResolvesAgainstStoredRowBeforeWriting()
    {
        var repo = new RecordingAbsenceRepo();
        repo.StoredAbsences.Add(new AbsenceDto(
            Id: 1, StudentId: 1, StudentCode: Code1, FullName: "تلميذ تجريبي", Section: "1APIC-1",
            AbsenceDate: null, Month: "10", AbsenceType: AbsenceType.Justified, Hours: 7, Days: 2,
            Reason: null, SchoolYear: Year, CycleCode: CycleCodes.Collegial));
        repo.StoredAbsences.Add(new AbsenceDto(
            Id: 2, StudentId: 1, StudentCode: Code1, FullName: "تلميذ تجريبي", Section: "1APIC-1",
            AbsenceDate: null, Month: "10", AbsenceType: AbsenceType.Unjustified, Hours: 4, Days: 1,
            Reason: null, SchoolYear: Year, CycleCode: CycleCodes.Collegial));

        var resolver = new FakeStudentResolver();
        var uow = new ImmediateUnitOfWork();
        var actor = new StubActor(AdminActor);
        var absenceService = new AbsenceService(repo, resolver, uow, actor, timeProvider: Clock);
        var committer = new AbsencesCommitter(absenceService, uow);

        var validRows = new[]
        {
            new ImportRow(1, new Dictionary<string, string?>
            {
                ["code"] = Code1,
                ["month"] = "10",
                ["justified_days"] = null,
                ["justified_hours"] = "12",
                ["unjustified_days"] = "5",
                ["unjustified_hours"] = null,
            }),
            new ImportRow(2, new Dictionary<string, string?>
            {
                ["code"] = Code2,
                ["month"] = "10",
                ["justified_days"] = "3",
                ["justified_hours"] = null,
                ["unjustified_days"] = null,
                ["unjustified_hours"] = null,
            }),
        };

        var review = new ImportReviewReport(
            ImportKind.Absences,
            FileName,
            TotalRows: 2,
            ValidRows: 2,
            Rejects: Array.Empty<RowReject>(),
            UnmappableCodes: Array.Empty<string>(),
            CanCommit: true);

        ImportCommitResult result = await committer.CommitAsync(validRows, review, Context);

        Assert.Equal(3, repo.RecordedWrites.Count);

        // Code1 justified: days kept 2, hours 12
        MonthlyAbsenceWrite w1 = repo.RecordedWrites[0];
        Assert.Equal(Code1, w1.StudentCode);
        Assert.Equal(AbsenceType.Justified, w1.AbsenceType);
        Assert.Equal(2, w1.Days);
        Assert.Equal(12, w1.Hours);

        // Code1 unjustified: days 5, hours kept 4
        MonthlyAbsenceWrite w2 = repo.RecordedWrites[1];
        Assert.Equal(Code1, w2.StudentCode);
        Assert.Equal(AbsenceType.Unjustified, w2.AbsenceType);
        Assert.Equal(5, w2.Days);
        Assert.Equal(4, w2.Hours);

        // Code2 justified: days 3, hours 0
        MonthlyAbsenceWrite w3 = repo.RecordedWrites[2];
        Assert.Equal(Code2, w3.StudentCode);
        Assert.Equal(AbsenceType.Justified, w3.AbsenceType);
        Assert.Equal(3, w3.Days);
        Assert.Equal(0, w3.Hours);
    }

    [Fact]
    public async Task CellScopeRejectInReviewIsSkippedByCommitter()
    {
        var repo = new RecordingAbsenceRepo();
        var resolver = new FakeStudentResolver();
        var uow = new ImmediateUnitOfWork();
        var actor = new StubActor(AdminActor);
        var absenceService = new AbsenceService(repo, resolver, uow, actor, timeProvider: Clock);
        var committer = new AbsencesCommitter(absenceService, uow);

        var validRows = new[]
        {
            new ImportRow(15, new Dictionary<string, string?>
            {
                ["code"] = Code1,
                ["month"] = "9",
                ["justified_days"] = "1",
                ["justified_hours"] = "2",
                ["unjustified_days"] = "0",
                ["unjustified_hours"] = "0",
            }),
            new ImportRow(15, new Dictionary<string, string?>
            {
                ["code"] = Code1,
                ["month"] = "10",
                ["justified_days"] = "bad",
                ["justified_hours"] = "bad",
                ["unjustified_days"] = "0",
                ["unjustified_hours"] = "0",
            }),
        };

        var review = new ImportReviewReport(
            ImportKind.Absences,
            FileName,
            TotalRows: 2,
            ValidRows: 1,
            Rejects: [new RowReject(15, ImportErrorCodes.InvalidAbsenceNumber, "bad number") { Field = "10" }],
            UnmappableCodes: Array.Empty<string>(),
            CanCommit: true);

        ImportCommitResult result = await committer.CommitAsync(validRows, review, Context);

        // Only month 9 was committed (2 writes: justified and unjustified cleared)
        Assert.Equal(2, repo.RecordedWrites.Count);
        Assert.All(repo.RecordedWrites, w => Assert.Equal("9", w.Month));
    }

    [Fact]
    public async Task L3BadMonthCellDoesNotDropWholeYearAndMatchesPreviewToCommitCountsEndToEnd()
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.Add(new Student
        {
            Id = 1,
            Code = Code1,
            Section = "1APIC-1",
            SchoolYear = Year,
            CycleCode = CycleCodes.Collegial,
        });

        var repo = new RecordingAbsenceRepo();
        var resolver = new FakeStudentResolver();
        var uow = new ImmediateUnitOfWork();
        var actor = new StubActor(AdminActor);
        var auditSink = new RecordingAuditSink();

        var absenceService = new AbsenceService(repo, resolver, uow, actor, timeProvider: Clock);
        var validator = new AbsencesValidator(studentRepo, repo);
        var committer = new AbsencesCommitter(absenceService, uow);

        var pipeline = new ImportPipeline(
            readers: Array.Empty<IImportReader>(),
            validators: new[] { validator },
            committers: new[] { committer },
            actor: actor,
            stages: new ImportStageStore(),
            unitOfWork: uow,
            auditSink: auditSink,
            clock: Clock);

        string[] months = ["09", "10", "11", "12", "01", "02", "03", "04", "05", "06"];
        var rows = new List<ImportRow>();

        // Row 15: known student Code1 across 10 months. Month 10 has a bad cell.
        foreach (string m in months)
        {
            rows.Add(new ImportRow(15, new Dictionary<string, string?>
            {
                ["code"] = Code1,
                ["month"] = m,
                ["section"] = "1APIC-1",
                ["justified_days"] = m == "10" ? "invalid" : "1",
                ["justified_hours"] = m == "10" ? "bad" : "2",
                ["unjustified_days"] = null,
                ["unjustified_hours"] = null,
            }));
        }

        // Row 25: unknown student across 10 months.
        foreach (string m in months)
        {
            rows.Add(new ImportRow(25, new Dictionary<string, string?>
            {
                ["code"] = Code2,
                ["month"] = m,
                ["section"] = "1APIC-1",
                ["justified_days"] = "1",
                ["justified_hours"] = "2",
                ["unjustified_days"] = null,
                ["unjustified_hours"] = null,
            }));
        }

        ImportReviewReport previewReview = await validator.ValidateAsync(rows, FileName, Context);
        Assert.Empty(repo.LockCalls);
        repo.CallOrder.Clear();

        // Preview: 9 valid rows for student 1 (month 10 rejected), 0 valid rows for student 2.
        Assert.Equal(9, previewReview.ValidRows);
        // Rejects: exactly 1 cell reject for row 15 (Field = "10") and exactly 1 row reject for row 25 (unknown student deduped).
        Assert.Equal(2, previewReview.Rejects.Count);
        RowReject cellReject = Assert.Single(previewReview.Rejects, r => r.RowNumber == 15);
        Assert.Equal("10", cellReject.Field);
        Assert.Equal(ImportErrorCodes.InvalidAbsenceNumber, cellReject.Code);

        RowReject unknownStudentReject = Assert.Single(previewReview.Rejects, r => r.RowNumber == 25);
        Assert.Null(unknownStudentReject.Field);
        Assert.Equal(ImportErrorCodes.UnknownStudent, unknownStudentReject.Code);

        // Register stage in pipeline and commit
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Absences, FileName, rows, previewReview, Context);

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.Equal("locks", repo.CallOrder[0]);
        Assert.Equal("list", repo.CallOrder[1]);
        // Commit count must equal preview count!
        Assert.Equal(previewReview.ValidRows, result.CommittedRows);
        Assert.Equal(9, result.CommittedRows);
        Assert.Equal(ImportSaveState.PartiallySaved, result.SaveState);

        // Committer executed 9 writes for Code1, month 10 was skipped
        Assert.Equal(9, repo.RecordedWrites.Count);
        Assert.All(repo.RecordedWrites, w => Assert.Equal(Code1, w.StudentCode));
        Assert.DoesNotContain(repo.RecordedWrites, w => w.Month == "10");
    }

    private static (AbsencesCommitter Committer, RecordingAbsenceRepo Repo) CreateCommitter(
        ActorContext actor)
    {
        var repo = new RecordingAbsenceRepo();
        var uow = new ImmediateUnitOfWork();
        var absenceService = new AbsenceService(repo, new FakeStudentResolver(), uow, new StubActor(actor), timeProvider: Clock);
        return (new AbsencesCommitter(absenceService, uow, new StubActor(actor)), repo);
    }

    private static ImportReviewReport EmptyReview() => new(
        ImportKind.Absences,
        FileName,
        TotalRows: 1,
        ValidRows: 1,
        Rejects: Array.Empty<RowReject>(),
        UnmappableCodes: Array.Empty<string>(),
        CanCommit: true);

    [Fact]
    public async Task MismatchedDestinationCycleIsRefusedAndWritesNothing()
    {
        (AbsencesCommitter committer, RecordingAbsenceRepo repo) = CreateCommitter(AdminActor);
        ImportContext foreignContext = Context with { CycleCode = CycleCodes.Qualifiant };
        var rows = new[]
        {
            new ImportRow(11, new Dictionary<string, string?>
            {
                ["code"] = Code1,
                ["month"] = "10",
                ["justified_days"] = "2",
                ["justified_hours"] = "6",
                ["unjustified_days"] = "1",
                ["unjustified_hours"] = "3",
            }),
        };

        // The session actor is collegial; a preview staged for the qualifiant
        // cycle must fail closed instead of being redirected into collegial.
        await Assert.ThrowsAsync<AuthorizationException>(
            () => committer.CommitAsync(rows, EmptyReview(), foreignContext));
        Assert.Empty(repo.RecordedWrites);
    }

    [Fact]
    public async Task ActorWithoutAbsencesWriteCapabilityIsRefused()
    {
        var viewer = new ActorContext(7, CycleCodes.Collegial, new HashSet<string> { Roles.Specialiste });
        (AbsencesCommitter committer, RecordingAbsenceRepo repo) = CreateCommitter(viewer);
        var rows = new[]
        {
            new ImportRow(11, new Dictionary<string, string?>
            {
                ["code"] = Code1,
                ["month"] = "10",
                ["justified_days"] = "2",
                ["justified_hours"] = "6",
                ["unjustified_days"] = null,
                ["unjustified_hours"] = null,
            }),
        };

        await Assert.ThrowsAsync<AuthorizationException>(
            () => committer.CommitAsync(rows, EmptyReview(), Context));
        Assert.Empty(repo.RecordedWrites);
    }

    [Fact]
    public async Task MatchingDestinationCommitsThroughActorGuard()
    {
        (AbsencesCommitter committer, RecordingAbsenceRepo repo) = CreateCommitter(AdminActor);
        var rows = new[]
        {
            new ImportRow(11, new Dictionary<string, string?>
            {
                ["code"] = Code1,
                ["month"] = "10",
                ["justified_days"] = "2",
                ["justified_hours"] = "6",
                ["unjustified_days"] = null,
                ["unjustified_hours"] = null,
            }),
        };

        ImportCommitResult result = await committer.CommitAsync(rows, EmptyReview(), Context);

        Assert.Single(repo.RecordedWrites);
        Assert.Equal(ImportSaveState.FullySaved, result.SaveState);
    }

    [Fact]
    public async Task InvalidEntryIsSkippedByFreshParseWhileSiblingEntryPersists()
    {
        (AbsencesCommitter committer, RecordingAbsenceRepo repo) = CreateCommitter(AdminActor);
        // No review cell rejects: the committer's shared parse must itself skip
        // the non-0.5 justified days (previously only the validator checked this)
        // and still persist the valid unjustified entry of the same row.
        var rows = new[]
        {
            new ImportRow(11, new Dictionary<string, string?>
            {
                ["code"] = Code1,
                ["month"] = "10",
                ["justified_days"] = "1.3",
                ["justified_hours"] = "2",
                ["unjustified_days"] = "2",
                ["unjustified_hours"] = "4",
            }),
        };

        ImportCommitResult result = await committer.CommitAsync(rows, EmptyReview(), Context);

        MonthlyAbsenceWrite write = Assert.Single(repo.RecordedWrites);
        Assert.Equal(AbsenceType.Unjustified, write.AbsenceType);
        Assert.Equal(2, write.Days);
        Assert.Equal(4, write.Hours);
        Assert.Equal(1, result.CommittedRows);
    }

    [Fact]
    public async Task OutOfRangeEntryIsSkippedByFreshParse()
    {
        (AbsencesCommitter committer, RecordingAbsenceRepo repo) = CreateCommitter(AdminActor);
        var rows = new[]
        {
            new ImportRow(11, new Dictionary<string, string?>
            {
                ["code"] = Code1,
                ["month"] = "10",
                ["justified_days"] = "5",
                ["justified_hours"] = "305",
                ["unjustified_days"] = "1",
                ["unjustified_hours"] = "2",
            }),
        };

        await committer.CommitAsync(rows, EmptyReview(), Context);

        MonthlyAbsenceWrite write = Assert.Single(repo.RecordedWrites);
        Assert.Equal(AbsenceType.Unjustified, write.AbsenceType);
    }

    // Finding 1 regression: blank-cell resolution must read stored totals only
    // after acquiring the month locks. The OnLockAcquired hook stands in for a
    // concurrent daily save that commits +2h while the importer waits on the
    // lock; under READ COMMITTED the importer's locked read then sees 6h, so the
    // blank hours resolve to 6 (not the stale 4) and the imported 2 days survive.
    [Fact]
    public async Task BlankCellResolvesFromTotalsReadAfterMonthLocks()
    {
        (AbsencesCommitter committer, RecordingAbsenceRepo repo) = CreateCommitter(AdminActor);
        repo.StoredAbsences.Add(new AbsenceDto(
            Id: 1, StudentId: 1, StudentCode: Code1, FullName: "تلميذ تجريبي", Section: "1APIC-1",
            AbsenceDate: null, Month: "10", AbsenceType: AbsenceType.Unjustified, Hours: 4, Days: 1,
            Reason: null, SchoolYear: Year, CycleCode: CycleCodes.Collegial));
        repo.OnLockAcquired = () =>
        {
            // Concurrent daily save committed while the importer waited: 4h + 2h.
            repo.StoredAbsences[0] = repo.StoredAbsences[0] with { Hours = 6 };
        };
        var rows = new[]
        {
            new ImportRow(11, new Dictionary<string, string?>
            {
                ["code"] = Code1,
                ["month"] = "10",
                ["justified_days"] = null,
                ["justified_hours"] = null,
                ["unjustified_days"] = "2",
                ["unjustified_hours"] = null,
            }),
        };

        await committer.CommitAsync(rows, EmptyReview(), Context);

        // The committer locks before reading stored totals; ImportMonthlyAsync then
        // re-acquires the same keys on the same transaction before applying the batch.
        Assert.Equal(3, repo.CallOrder.Count);
        Assert.Equal("locks", repo.CallOrder[0]);
        Assert.Equal("list", repo.CallOrder[1]);
        Assert.Equal("locks", repo.CallOrder[2]);
        Assert.Equal(2, repo.LockCalls.Count);
        Assert.All(repo.LockCalls, keys =>
            Assert.Equal(new[] { (Code1, Year, "10") }, keys));
        MonthlyAbsenceWrite write = Assert.Single(repo.RecordedWrites);
        Assert.Equal(2, write.Days);
        Assert.Equal(6, write.Hours);
        Assert.False(write.IsCleared);
    }

    // Finding 1: overlapping batches entered in reverse input order must take the
    // same distinct canonical keys in deterministic sorted order, so two imports
    // serialize on identical lock sequences instead of deadlocking.
    [Fact]
    public async Task ReverseOrderOverlappingBatchLocksDistinctSortedKeys()
    {
        (AbsencesCommitter committer, RecordingAbsenceRepo repo) = CreateCommitter(AdminActor);
        ImportRow Row(int number, string code, string month) => new(number, new Dictionary<string, string?>
        {
            ["code"] = code,
            ["month"] = month,
            ["justified_days"] = null,
            ["justified_hours"] = null,
            ["unjustified_days"] = "1",
            ["unjustified_hours"] = "2",
        });
        var rows = new[]
        {
            Row(11, Code2, "11"),
            Row(12, Code1, "10"),
            Row(13, Code2, "10"),
            Row(14, Code1, "11"),
            Row(15, Code1, "10"), // duplicate bucket: locked once, written twice as before
        };

        await committer.CommitAsync(rows, EmptyReview(), Context);

        var expectedKeys = new[]
        {
            (Code1, Year, "10"),
            (Code1, Year, "11"),
            (Code2, Year, "10"),
            (Code2, Year, "11"),
        };
        // Committer locks once before reading totals; ImportMonthlyAsync re-acquires
        // the same distinct sorted keys before applying. Both calls must agree.
        Assert.Equal(2, repo.LockCalls.Count);
        Assert.All(repo.LockCalls, keys => Assert.Equal(expectedKeys, keys));
        Assert.Equal(5, repo.RecordedWrites.Count);
    }

    // Finding 1: with nothing stageable (fully blank entries), the committer must
    // not lock or read totals at all, and must still report nothing saved.
    [Fact]
    public async Task FullyBlankImportTakesNoLocksAndWritesNothing()
    {
        (AbsencesCommitter committer, RecordingAbsenceRepo repo) = CreateCommitter(AdminActor);
        var rows = new[]
        {
            new ImportRow(11, new Dictionary<string, string?>
            {
                ["code"] = Code1,
                ["month"] = "10",
                ["justified_days"] = null,
                ["justified_hours"] = null,
                ["unjustified_days"] = null,
                ["unjustified_hours"] = null,
            }),
        };

        ImportCommitResult result = await committer.CommitAsync(rows, EmptyReview(), Context);

        Assert.Empty(repo.LockCalls);
        Assert.Empty(repo.RecordedWrites);
        Assert.Equal(0, result.CommittedRows);
        Assert.Equal(ImportSaveState.NoneSaved, result.SaveState);
    }
}
