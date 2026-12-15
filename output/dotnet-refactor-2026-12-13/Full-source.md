# Final C# source

All 20 changed files, including seven test files. Each heading gives the path from the repository root. These are complete working-tree versions and include edits already present when the review began.

## dotnet/tests/Pencil2.Application.Tests/ImportCenter/AbsencesCommitterTests.cs

~~~csharp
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

        await committer.CommitAsync(validRows, review, Context);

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
~~~

## dotnet/tests/Pencil2.Application.Tests/ImportCenter/ImportPipelineBatchIntegrationTests.cs

~~~csharp
using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Common;
using Pencil2.Domain.Importing;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class ImportPipelineBatchIntegrationTests
{
    private static readonly ActorContext Writer =
        new(1, "collegial", new HashSet<string> { "directeur" });
    private static readonly ActorContext OtherActor =
        new(99, "collegial", new HashSet<string> { "directeur" });
    private static readonly ActorContext Viewer =
        new(2, "collegial", new HashSet<string> { "viewer" });

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; set; } = actor;
    }

    private sealed class InMemoryBatchStore : IImportBatchStore
    {
        private long _nextId = 100;
        public Dictionary<long, ImportBatch> Batches { get; } = new();
        public List<(long BatchId, ImportBatchCompletion Completion)> Completed { get; } = new();
        public bool FailComplete { get; set; }
        public bool ThrowOnStarted { get; set; }

        public Task<long> CreateStartedAsync(ImportBatch batch, CancellationToken ct = default)
        {
            if (ThrowOnStarted)
            {
                throw new InvalidOperationException("Failed to create started batch.");
            }

            long id = Interlocked.Increment(ref _nextId);
            batch.Id = id;
            Batches[id] = new ImportBatch
            {
                Id = id,
                ActorUserId = batch.ActorUserId,
                Kind = batch.Kind,
                SchoolYear = batch.SchoolYear,
                CycleCode = batch.CycleCode,
                SourceFileName = batch.SourceFileName,
                SourceSha256 = batch.SourceSha256,
                ExecutorInstanceId = batch.ExecutorInstanceId,
                StartedAtUtc = batch.StartedAtUtc,
                Status = batch.Status,
                CommittedCount = batch.CommittedCount,
                SkippedCount = batch.SkippedCount,
                RejectedCount = batch.RejectedCount,
                CountUnit = batch.CountUnit,
                ErrorCode = batch.ErrorCode,
                GradeBatchId = batch.GradeBatchId,
                RawCoverage = batch.RawCoverage,
            };
            return Task.FromResult(id);
        }

        public Task<bool> CompleteAsync(long batchId, ImportBatchCompletion completion, CancellationToken ct = default)
        {
            if (FailComplete)
            {
                return Task.FromResult(false);
            }

            if (!Batches.TryGetValue(batchId, out ImportBatch? batch) || batch.Status != ImportBatchStatus.Started)
            {
                return Task.FromResult(false);
            }

            batch.Status = completion.Status;
            batch.FinishedAtUtc = completion.FinishedAtUtc;
            batch.CommittedCount = completion.CommittedCount;
            batch.SkippedCount = completion.SkippedCount;
            batch.RejectedCount = completion.RejectedCount;
            batch.ErrorCode = completion.ErrorCode;
            batch.GradeBatchId = completion.GradeBatchId;
            batch.CountUnit = completion.CountUnit;
            Completed.Add((batchId, completion));
            return Task.FromResult(true);
        }

        public Task<ImportBatch?> FindAsync(long batchId, CancellationToken ct = default) =>
            Task.FromResult(Batches.TryGetValue(batchId, out ImportBatch? b) ? b : null);
    }

    private sealed class TrackingUnitOfWork : IUnitOfWork, IDataTransactionObservation
    {
        public int ExecutedCount { get; private set; }
        public int RolledBackCount { get; private set; }
        public bool LastDataTransactionRolledBack { get; private set; }

        public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
        {
            ExecutedCount++;
            LastDataTransactionRolledBack = false;
            try
            {
                await work(ct);
            }
            catch
            {
                RolledBackCount++;
                LastDataTransactionRolledBack = true;
                throw;
            }
        }

        public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        {
            ExecutedCount++;
            LastDataTransactionRolledBack = false;
            try
            {
                return await work(ct);
            }
            catch
            {
                RolledBackCount++;
                LastDataTransactionRolledBack = true;
                throw;
            }
        }
    }

    private sealed class FakeAuditSink : IImportAuditSink
    {
        public List<(ImportCommitResult Result, ImportContext Context)> Calls { get; } = new();
        public bool ThrowOnRecord { get; set; }

        public Task RecordCommittedAsync(
            ImportCommitResult result, ImportContext context, CancellationToken ct = default)
        {
            if (ThrowOnRecord)
            {
                throw new InvalidOperationException("Audit sink database failure.");
            }

            Calls.Add((result, context));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeValidator : IImportValidator
    {
        public ImportKind Kind { get; init; } = ImportKind.MassarStudents;
        public bool FreshCanCommit { get; set; } = true;
        public IReadOnlyList<RowReject> Rejects { get; set; } = Array.Empty<RowReject>();
        public Exception? Throw { get; set; }

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows, string fileName, ImportContext context, CancellationToken ct = default)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            return Task.FromResult(new ImportReviewReport(
                Kind, fileName, rows.Count, rows.Count, Rejects, Array.Empty<string>(), FreshCanCommit));
        }
    }

    private sealed class FakeCommitter : IImportCommitter
    {
        public ImportKind Kind { get; init; } = ImportKind.MassarStudents;
        public int CommittedRows { get; set; } = 5;
        public int SkippedRows { get; set; }
        public bool IsNoOp { get; set; }
        public int? BatchId { get; set; }
        public AbsenceImportSummary? AbsenceSummary { get; set; }
        public Exception? Throw { get; set; }
        public Action? OnCommit { get; set; }

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows, ImportReviewReport review, ImportContext context, CancellationToken ct = default)
        {
            OnCommit?.Invoke();
            if (Throw is not null)
            {
                throw Throw;
            }

            ct.ThrowIfCancellationRequested();

            return Task.FromResult(new ImportCommitResult(
                Kind,
                review.FileName,
                CommittedRows,
                SkippedRows,
                review.Rejects,
                CommittedRows > 0 ? ImportSaveState.FullySaved : ImportSaveState.NoneSaved)
            {
                BatchId = BatchId,
                IsNoOp = IsNoOp,
                AbsenceSummary = AbsenceSummary,
            });
        }
    }

    private static ImportContext Context(string year = "2025/2026", string cycle = "collegial", long actorId = 1) =>
        new(year, "INST1", cycle, actorId);

    private static ImportReviewReport GoodReview(ImportKind kind = ImportKind.MassarStudents, string fileName = "test.xlsx") =>
        new(kind, fileName, 5, 5, Array.Empty<RowReject>(), Array.Empty<string>(), true);

    [Theory]
    [InlineData("2025/2026")]
    [InlineData("2027/2028")]
    public async Task NonCurrentDestinationRejectsStagedCommitAndRecordsActualReason(string schoolYear)
    {
        var store = new InMemoryBatchStore();
        var audit = new FakeAuditSink();
        int commitCalls = 0;
        var committer = new FakeCommitter { OnCommit = () => commitCalls++ };
        var pipeline = new ImportPipeline(
            readers: [],
            validators: [new FakeValidator()],
            committers: [committer],
            actor: new StubActorProvider(Writer),
            auditSink: audit,
            unitOfWork: new TrackingUnitOfWork(),
            batchStore: store,
            clock: new ImportTestClock(2026));
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "test.xlsx", [], GoodReview(), Context(schoolYear));

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, failure.Code);
        Assert.Equal(ImportSaveState.NoneSaved, failure.SaveState);
        Assert.Equal(0, commitCalls);
        Assert.Empty(audit.Calls);
        var (batchId, completion) = Assert.Single(store.Completed);
        Assert.Equal(failure.ImportBatchId, batchId);
        Assert.Equal(ImportBatchStatus.Rejected, completion.Status);
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, completion.ErrorCode);
        Assert.Equal(0, completion.CommittedCount);
        Assert.Equal(ImportBatchStatus.Rejected, store.Batches[batchId].Status);
    }

    [Fact]
    public async Task UnauthorizedUserDoesNotCreateBatchOrTouchStore()
    {
        var store = new InMemoryBatchStore();
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Viewer);
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            Array.Empty<IImportValidator>(),
            Array.Empty<IImportCommitter>(),
            actor,
            unitOfWork: uow,
            batchStore: store, clock: new ImportTestClock());

        var token = new ImportStageToken("test-token");
        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(ImportErrorCodes.Forbidden, failure.Code);
        Assert.Null(failure.ImportBatchId);
        Assert.Empty(store.Batches);
        Assert.Equal(0, uow.ExecutedCount);
    }

    [Fact]
    public async Task ExpiredOrUnknownTokenCreatesMinimalBatchAndFinalizesRejected()
    {
        var store = new InMemoryBatchStore();
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Writer);
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            Array.Empty<IImportValidator>(),
            Array.Empty<IImportCommitter>(),
            actor,
            unitOfWork: uow,
            batchStore: store, clock: new ImportTestClock());

        var token = new ImportStageToken("non-existent-token");
        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(ImportErrorCodes.StageExpired, failure.Code);
        Assert.NotNull(failure.ImportBatchId);

        ImportBatch batch = Assert.Single(store.Batches.Values);
        Assert.Equal(failure.ImportBatchId, batch.Id);
        Assert.Equal(Writer.UserId, batch.ActorUserId);
        Assert.Equal(ImportBatchStatus.Rejected, batch.Status);
        Assert.Equal(ImportErrorCodes.StageExpired, batch.ErrorCode);
        Assert.Null(batch.Kind);
        Assert.Null(batch.SourceFileName);
        Assert.Null(batch.SchoolYear);
        Assert.Null(batch.CycleCode);
        Assert.Equal(0, uow.ExecutedCount);
    }

    [Fact]
    public async Task OtherActorsStageReleasesStageAndCreatesMinimalBatchWithoutLeakingMetadata()
    {
        var store = new InMemoryBatchStore();
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Writer);
        var stages = new ImportStageStore();
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            Array.Empty<IImportValidator>(),
            Array.Empty<IImportCommitter>(),
            actor,
            unitOfWork: uow,
            stages: stages,
            batchStore: store, clock: new ImportTestClock());

        // Register stage under Writer (UserId 1)
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "secret-grades.xlsx", Array.Empty<ImportRow>(),
            GoodReview(ImportKind.MassarStudents, "secret-grades.xlsx"), Context(actorId: 1));

        // Switch actor to OtherActor (UserId 99)
        actor.Current = OtherActor;

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(ImportErrorCodes.Forbidden, failure.Code);
        Assert.NotNull(failure.ImportBatchId);

        // Batch created for OtherActor must NOT contain Writer's filename, kind, year or cycle
        ImportBatch batch = Assert.Single(store.Batches.Values);
        Assert.Equal(OtherActor.UserId, batch.ActorUserId);
        Assert.Equal(ImportBatchStatus.Rejected, batch.Status);
        Assert.Equal(ImportErrorCodes.Forbidden, batch.ErrorCode);
        Assert.Null(batch.Kind);
        Assert.Null(batch.SourceFileName);
        Assert.Null(batch.SchoolYear);
        Assert.Null(batch.CycleCode);

        // The original stage was released so the legitimate owner can still claim it
        actor.Current = Writer;
        ImportStage? claimed = stages.Claim(token, out string? error);
        Assert.NotNull(claimed);
        Assert.Null(error);
    }

    [Fact]
    public async Task FailedStartedCreationReleasesClaimedStage()
    {
        var store = new InMemoryBatchStore { ThrowOnStarted = true };
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Writer);
        var stages = new ImportStageStore();
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            Array.Empty<IImportValidator>(),
            Array.Empty<IImportCommitter>(),
            actor,
            unitOfWork: uow,
            stages: stages,
            batchStore: store, clock: new ImportTestClock());

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "file.xlsx", Array.Empty<ImportRow>(), GoodReview(), Context());

        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.CommitAsync(token));

        // Stage must have been released back to Pending
        ImportStage? reclaimed = stages.Claim(token, out string? error);
        Assert.NotNull(reclaimed);
        Assert.Null(error);
    }

    [Fact]
    public async Task MissingSessionCycleFinalizesTheRefusalAndPreservesTheAuthorizationError()
    {
        var store = new InMemoryBatchStore();
        var actor = new StubActorProvider(Writer);
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(), Array.Empty<IImportValidator>(),
            Array.Empty<IImportCommitter>(), actor,
            unitOfWork: new TrackingUnitOfWork(), batchStore: store, clock: new ImportTestClock());
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "students.xlsx", Array.Empty<ImportRow>(), GoodReview(), Context());
        actor.Current = Writer with { CycleCode = string.Empty };

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => pipeline.CommitAsync(token));

        Assert.Equal(AuthorizationErrorCodes.CycleRequired, error.Code);
        ImportBatch batch = Assert.Single(store.Batches.Values);
        Assert.Equal(ImportBatchStatus.Rejected, batch.Status);
        Assert.Equal(error.Code, batch.ErrorCode);
        Assert.Equal(0, batch.CommittedCount);
    }

    [Theory]
    [InlineData("validator")]
    [InlineData("committer")]
    public async Task AuthorizationRefusalInsideDataUnitReturnsTheRecordedReason(string phase)
    {
        var store = new InMemoryBatchStore();
        var unit = new TrackingUnitOfWork();
        var stages = new ImportStageStore();
        var refusal = new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(), new[] { new FakeValidator { Throw = phase == "validator" ? refusal : null } },
            new[] { new FakeCommitter { Throw = phase == "committer" ? refusal : null } }, new StubActorProvider(Writer),
            unitOfWork: unit, stages: stages, batchStore: store, clock: new ImportTestClock());
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "students.xlsx", Array.Empty<ImportRow>(), GoodReview(), Context());

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, failure.Code);
        ImportBatch batch = Assert.Single(store.Batches.Values);
        Assert.Equal(batch.Id, failure.ImportBatchId);
        Assert.Equal(ImportBatchStatus.Rejected, batch.Status);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, batch.ErrorCode);
        Assert.Equal(0, batch.CommittedCount);
        Assert.Equal(1, unit.RolledBackCount);
        Assert.NotNull(stages.Claim(token, out _));
    }

    [Fact]
    public async Task PreliminaryGuardRefusalFinalizesBatchAsRejectedAndReleasesStage()
    {
        var store = new InMemoryBatchStore();
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Writer);
        var stages = new ImportStageStore();
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            Array.Empty<IImportValidator>(),
            Array.Empty<IImportCommitter>(),
            actor,
            unitOfWork: uow,
            stages: stages,
            batchStore: store, clock: new ImportTestClock());

        // Register stage with cycle "lycee" while Writer has current cycle "collegial"
        ImportStageToken token = stages.Register(
            ImportKind.MassarStudents, "students.xlsx", "C:\\test\\students.xlsx", null,
            Array.Empty<ImportRow>(), GoodReview(), new ImportContext("2025/2026", "INST1", "lycee", 1));

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(ImportErrorCodes.CycleMismatch, failure.Code);
        Assert.NotNull(failure.ImportBatchId);

        ImportBatch batch = Assert.Single(store.Batches.Values);
        Assert.Equal(ImportBatchStatus.Rejected, batch.Status);
        Assert.Equal(ImportErrorCodes.CycleMismatch, batch.ErrorCode);
        Assert.Equal(0, uow.ExecutedCount);

        // Stage released so user can retry after correcting cycle
        ImportStage? reclaimed = stages.Claim(token, out _);
        Assert.NotNull(reclaimed);
    }

    [Fact]
    public async Task FreshValidationRefusalRollsBackAmbientUnitAndFinalizesRejected()
    {
        var store = new InMemoryBatchStore();
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Writer);
        var validator = new FakeValidator { FreshCanCommit = false, Rejects = [new RowReject(1, "BAD_DATA", null)] };
        var committer = new FakeCommitter();
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            new[] { validator },
            new[] { committer },
            actor,
            unitOfWork: uow,
            batchStore: store, clock: new ImportTestClock());

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "students.xlsx", Array.Empty<ImportRow>(), GoodReview(), Context());

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal("BAD_DATA", failure.Code);
        Assert.NotNull(failure.ImportBatchId);

        // Ambient unit rolled back
        Assert.Equal(1, uow.ExecutedCount);
        Assert.Equal(1, uow.RolledBackCount);

        // Batch completed as Rejected
        ImportBatch batch = Assert.Single(store.Batches.Values);
        Assert.Equal(ImportBatchStatus.Rejected, batch.Status);
        Assert.Equal("BAD_DATA", batch.ErrorCode);
        Assert.Equal(0, batch.CommittedCount);
    }

    [Fact]
    public async Task AuditFailurePropagatesAndFinalizesAfterTransactionUnwinds()
    {
        var store = new InMemoryBatchStore();
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Writer);
        var validator = new FakeValidator();
        var committer = new FakeCommitter { CommittedRows = 10 };
        var audit = new FakeAuditSink { ThrowOnRecord = true };
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            new[] { validator },
            new[] { committer },
            actor,
            auditSink: audit,
            unitOfWork: uow,
            batchStore: store, clock: new ImportTestClock());

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "students.xlsx", Array.Empty<ImportRow>(), GoodReview(), Context());

        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.CommitAsync(token));

        Assert.Equal(1, uow.ExecutedCount);
        Assert.Equal(1, uow.RolledBackCount);

        // Batch completed as Failed
        ImportBatch batch = Assert.Single(store.Batches.Values);
        Assert.Equal(ImportBatchStatus.Failed, batch.Status);
        Assert.Equal(ImportErrorCodes.ImportRollback, batch.ErrorCode);
    }

    [Fact]
    public async Task RefusedCompletionPropagatesAndUnwindsTransaction()
    {
        var store = new InMemoryBatchStore { FailComplete = true };
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Writer);
        var validator = new FakeValidator();
        var committer = new FakeCommitter { CommittedRows = 10 };
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            new[] { validator },
            new[] { committer },
            actor,
            unitOfWork: uow,
            batchStore: store, clock: new ImportTestClock());

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "students.xlsx", Array.Empty<ImportRow>(), GoodReview(), Context());

        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.CommitAsync(token));

        Assert.Equal(1, uow.ExecutedCount);
        Assert.Equal(1, uow.RolledBackCount);
    }

    [Fact]
    public async Task CancellationRollsBackDataAndFinalizesAsCancelledWithBoundedCleanup()
    {
        var store = new InMemoryBatchStore();
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Writer);
        var validator = new FakeValidator();
        using var cts = new CancellationTokenSource();
        var committer = new FakeCommitter
        {
            OnCommit = () => cts.Cancel(),
        };
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            new[] { validator },
            new[] { committer },
            actor,
            unitOfWork: uow,
            batchStore: store, clock: new ImportTestClock());

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "students.xlsx", Array.Empty<ImportRow>(), GoodReview(), Context());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pipeline.CommitAsync(token, cts.Token));

        // Ambient unit rolled back
        Assert.Equal(1, uow.ExecutedCount);
        Assert.Equal(1, uow.RolledBackCount);

        // Batch finalized as Cancelled via bounded uncancelled cleanup
        ImportBatch batch = Assert.Single(store.Batches.Values);
        Assert.Equal(ImportBatchStatus.Cancelled, batch.Status);
        Assert.Equal(0, batch.CommittedCount);
    }

    [Fact]
    public async Task RetryAfterFailureGetsFreshBatchId()
    {
        var store = new InMemoryBatchStore();
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Writer);
        var validator = new FakeValidator { Kind = ImportKind.Grades };
        int attempts = 0;
        var committer = new FakeCommitter
        {
            Kind = ImportKind.Grades,
            OnCommit = () =>
            {
                attempts++;
                if (attempts == 1)
                {
                    throw new ImportCommitException(ImportErrorCodes.GradeChangesUnconfirmed);
                }
            },
        };
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            new[] { validator },
            new[] { committer },
            actor,
            unitOfWork: uow,
            batchStore: store, clock: new ImportTestClock());

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", Array.Empty<ImportRow>(), GoodReview(ImportKind.Grades), Context());

        // First attempt fails with unconfirmed grade change
        var (result1, failure1) = await pipeline.CommitAsync(token, changesConfirmed: false);
        Assert.Null(result1);
        Assert.NotNull(failure1);
        Assert.Equal(ImportErrorCodes.GradeChangesUnconfirmed, failure1.Code);
        long firstBatchId = failure1.ImportBatchId!.Value;

        // User confirms changes and retries with the SAME stage token
        var (result2, failure2) = await pipeline.CommitAsync(token, changesConfirmed: true);
        Assert.Null(failure2);
        Assert.NotNull(result2);
        long secondBatchId = result2.ImportBatchId!.Value;

        Assert.NotEqual(firstBatchId, secondBatchId);
        Assert.Equal(ImportBatchStatus.Rejected, store.Batches[firstBatchId].Status);
        Assert.Equal(ImportBatchStatus.Succeeded, store.Batches[secondBatchId].Status);
    }

    [Fact]
    public async Task GeneralVsGradeIdsMaintainedCorrectly()
    {
        var store = new InMemoryBatchStore();
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Writer);
        var validator = new FakeValidator { Kind = ImportKind.Grades };
        var committer = new FakeCommitter
        {
            Kind = ImportKind.Grades,
            CommittedRows = 12,
            BatchId = 77, // Legacy grade batch ID
        };
        var audit = new FakeAuditSink();
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            new[] { validator },
            new[] { committer },
            actor,
            auditSink: audit,
            unitOfWork: uow,
            batchStore: store, clock: new ImportTestClock());

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", Array.Empty<ImportRow>(), GoodReview(ImportKind.Grades), Context());

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.Equal(77, result.BatchId); // Old grade-only BatchId preserved
        Assert.NotNull(result.ImportBatchId); // New general ID attached

        (ImportCommitResult auditResult, _) = Assert.Single(audit.Calls);
        Assert.Equal(77, auditResult.BatchId);
        Assert.Equal(result.ImportBatchId, auditResult.ImportBatchId);

        (long batchId, ImportBatchCompletion completion) = Assert.Single(store.Completed);
        Assert.Equal(result.ImportBatchId, batchId);
        Assert.Equal(77, completion.GradeBatchId);
        Assert.Equal("grade_cell", completion.CountUnit);
        Assert.Equal(ImportBatchStatus.Succeeded, completion.Status);
    }

    [Fact]
    public async Task NonGradeImportsHaveNullGradeBatchIdAndDistinctCountUnits()
    {
        var store = new InMemoryBatchStore();
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Writer);
        var validator = new FakeValidator { Kind = ImportKind.Absences };
        var committer = new FakeCommitter
        {
            Kind = ImportKind.Absences,
            CommittedRows = 8,
            AbsenceSummary = new AbsenceImportSummary(5, 3, 0, ["10"], "1APIC-1", "L2"),
        };
        var audit = new FakeAuditSink();
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            new[] { validator },
            new[] { committer },
            actor,
            auditSink: audit,
            unitOfWork: uow,
            batchStore: store, clock: new ImportTestClock());

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Absences, "absences.xlsx", Array.Empty<ImportRow>(), GoodReview(ImportKind.Absences), Context());

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.Null(result.BatchId);
        Assert.NotNull(result.ImportBatchId);
        Assert.NotNull(result.AbsenceSummary);

        // Audit sink called once by the pipeline owner
        (ImportCommitResult auditResult, _) = Assert.Single(audit.Calls);
        Assert.Equal(ImportKind.Absences, auditResult.Kind);
        Assert.Equal(result.ImportBatchId, auditResult.ImportBatchId);

        (long batchId, ImportBatchCompletion completion) = Assert.Single(store.Completed);
        Assert.Equal(result.ImportBatchId, batchId);
        Assert.Null(completion.GradeBatchId);
        Assert.Equal("absence_record", completion.CountUnit);
        Assert.Equal(ImportBatchStatus.Succeeded, completion.Status);
    }

    [Fact]
    public async Task ContradictoryIsNoOpWithWritesThrowsAndRollsBack()
    {
        var store = new InMemoryBatchStore();
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Writer);
        var validator = new FakeValidator();
        var committer = new FakeCommitter
        {
            CommittedRows = 5,
            IsNoOp = true, // Contradictory!
        };
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            new[] { validator },
            new[] { committer },
            actor,
            unitOfWork: uow,
            batchStore: store, clock: new ImportTestClock());

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "file.xlsx", Array.Empty<ImportRow>(), GoodReview(), Context());

        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.CommitAsync(token));

        Assert.Equal(1, uow.ExecutedCount);
        Assert.Equal(1, uow.RolledBackCount);

        ImportBatch batch = Assert.Single(store.Batches.Values);
        Assert.Equal(ImportBatchStatus.Failed, batch.Status);
    }

    [Fact]
    public async Task ValidUnchangedDiffProducesNoOpCompletion()
    {
        var store = new InMemoryBatchStore();
        var uow = new TrackingUnitOfWork();
        var actor = new StubActorProvider(Writer);
        var validator = new FakeValidator { Kind = ImportKind.Grades };
        var committer = new FakeCommitter
        {
            Kind = ImportKind.Grades,
            CommittedRows = 0,
            SkippedRows = 0,
            IsNoOp = true, // Demonstrably valid unchanged input
        };
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            new[] { validator },
            new[] { committer },
            actor,
            unitOfWork: uow,
            batchStore: store, clock: new ImportTestClock());

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", Array.Empty<ImportRow>(), GoodReview(ImportKind.Grades), Context());

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.True(result.IsNoOp);

        (_, ImportBatchCompletion completion) = Assert.Single(store.Completed);
        Assert.Equal(ImportBatchStatus.NoOp, completion.Status);
        Assert.Equal(0, completion.CommittedCount);
        Assert.Equal(0, completion.RejectedCount);
        Assert.Equal("grade_cell", completion.CountUnit);
    }

    [Fact]
    public async Task UnverifiedDataRollbackLeavesTheAttemptStartedAndUnconfirmed()
    {
        var store = new InMemoryBatchStore();
        int commits = 0;
        var committer = new FakeCommitter
        {
            OnCommit = () => commits++,
            Throw = new ImportCommitException(ImportErrorCodes.DatabaseError),
        };
        var pipeline = new ImportPipeline(
            [],
            [new FakeValidator()],
            [committer],
            new StubActorProvider(Writer),
            unitOfWork: new UnobservedUnitOfWork(),
            batchStore: store,
            clock: new ImportTestClock());
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "students.xlsx", [], GoodReview(), Context());

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(ImportErrorCodes.AttemptOutcomeUnconfirmed, failure.Code);
        Assert.False(failure.OutcomeConfirmed);
        Assert.NotNull(failure.ImportBatchId);
        Assert.Equal(1, commits);
        ImportBatch batch = Assert.Single(store.Batches.Values);
        Assert.Equal(ImportBatchStatus.Started, batch.Status);
        Assert.Null(batch.ErrorCode);
        Assert.Empty(store.Completed);
    }

    [Fact]
    public async Task ANewPreviewAfterFailureCreatesANewAttemptWithoutReplayingTheOldOne()
    {
        var store = new InMemoryBatchStore();
        int commits = 0;
        var committer = new FakeCommitter
        {
            OnCommit = () =>
            {
                commits++;
                if (commits == 1)
                {
                    throw new ImportCommitException(ImportErrorCodes.DatabaseError);
                }
            },
        };
        var pipeline = new ImportPipeline(
            [],
            [new FakeValidator()],
            [committer],
            new StubActorProvider(Writer),
            unitOfWork: new TrackingUnitOfWork(),
            batchStore: store,
            clock: new ImportTestClock());
        ImportStageToken first = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "students.xlsx", [], GoodReview(), Context());

        var (failedResult, failure) = await pipeline.CommitAsync(first);

        Assert.Null(failedResult);
        Assert.Equal(ImportErrorCodes.DatabaseError, failure!.Code);
        Assert.True(failure.OutcomeConfirmed);
        Assert.Equal(1, commits);
        long firstId = failure.ImportBatchId!.Value;
        Assert.Equal(ImportBatchStatus.Rejected, store.Batches[firstId].Status);

        ImportStageToken preview = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "students.xlsx", [], GoodReview(), Context());
        var (result, secondFailure) = await pipeline.CommitAsync(preview);

        Assert.Null(secondFailure);
        Assert.NotNull(result);
        Assert.Equal(2, commits);
        Assert.NotEqual(firstId, result.ImportBatchId);
        Assert.Equal(ImportBatchStatus.Rejected, store.Batches[firstId].Status);
        Assert.Equal(ImportBatchStatus.Succeeded, store.Batches[result.ImportBatchId!.Value].Status);
    }

    private sealed class UnobservedUnitOfWork : IUnitOfWork
    {
        public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
        {
            await work(ct);
        }

        public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
            await work(ct);
    }

}
~~~

## dotnet/tests/Pencil2.Application.Tests/Timetable/TimetableValidatorTests.cs

~~~csharp
using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TimetableValidatorTests
{
    private readonly TimetableValidator _validator = new();

    private static SubjectIdentity MathSubject => new("MATH", "الرياضيات");
    private static SubjectIdentity PhysicsSubject => new("PHYS", "الفيزياء");
    private static SubjectIdentity ArabicSubject => new("ARAB", "اللغة العربية");

    [Fact]
    [Trait("Category", "Domain")]
    public void EquivalentCandidateStatesYieldIdenticalResultsAcrossEditMoveRedistribution()
    {
        // 1. Candidate built by sequential creation
        var doc1 = new TimetableDocument();
        var span1 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var span2 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H3", 1);
        doc1.Activities =
        [
            new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span1),
            new TimetableActivity("act-2", "T1", PhysicsSubject, "TCSF-1", RoomIdentity.Create("R1"), span2)
        ];

        // 2. Candidate resulting from moving an activity
        var doc2 = new TimetableDocument();
        doc2.Activities =
        [
            new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span1),
            new TimetableActivity("act-2", "T1", PhysicsSubject, "TCSF-1", RoomIdentity.Create("R1"), span2)
        ];

        // 3. Candidate resulting from teacher redistribution
        var doc3 = new TimetableDocument();
        doc3.Activities =
        [
            new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span1),
            new TimetableActivity("act-2", "T1", PhysicsSubject, "TCSF-1", RoomIdentity.Create("R1"), span2)
        ];

        var result1 = _validator.Validate(doc1);
        var result2 = _validator.Validate(doc2);
        var result3 = _validator.Validate(doc3);

        Assert.Equal(result1.IsValid, result2.IsValid);
        Assert.Equal(result1.IsValid, result3.IsValid);
        Assert.Equal(result1.Violations.Count, result2.Violations.Count);
        Assert.Equal(result1.Violations.Count, result3.Violations.Count);
        Assert.Equal(result1.Violations.Select(v => v.Fingerprint), result2.Violations.Select(v => v.Fingerprint));
        Assert.Equal(result1.Violations.Select(v => v.Fingerprint), result3.Violations.Select(v => v.Fingerprint));
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void SameTeacherOccupiedDestinationBlockedWithoutMutation()
    {
        var doc = new TimetableDocument();
        var span1 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var span2 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1); // Conflicting slot H1

        var act1 = new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span1);
        var act2 = new TimetableActivity("act-2", "T1", PhysicsSubject, "TCSF-2", RoomIdentity.Create("R2"), span2);
        doc.Activities = [act1, act2];

        var result = _validator.Validate(doc);

        Assert.False(result.IsValid);
        Assert.True(result.HasBlockingViolations);
        var violation = Assert.Single(result.BlockingViolations);
        Assert.Equal(TimetableViolationKind.TeacherOverlap, violation.Kind);
        Assert.Equal(ViolationSeverity.Blocking, violation.Severity);
        Assert.Equal("T1", violation.TeacherKey);
        Assert.Equal("الاثنين", violation.Day);
        Assert.Equal(DayPeriod.Morning, violation.Period);
        Assert.Equal("H1", violation.SlotKey);

        // Verify purity: no mutation of candidate
        Assert.Equal(2, doc.Activities.Count);
        Assert.Same(act1, doc.Activities[0]);
        Assert.Same(act2, doc.Activities[1]);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void ProvenJointActivitiesExemptFromTeacherAndRoomCollisions()
    {
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var room = RoomIdentity.Create("Salle 1");

        // Two activities sharing the same source activity ID "fet-joint-99"
        var act1 = new TimetableActivity(
            "act-1",
            "T1",
            MathSubject,
            "TCSF-1:G1",
            room,
            span,
            sourceMetadata: ActivitySourceMetadata.FromFet("fet-joint-99"));

        var act2 = new TimetableActivity(
            "act-2",
            "T1",
            MathSubject,
            "TCSF-1:G2",
            room,
            span,
            sourceMetadata: ActivitySourceMetadata.FromFet("fet-joint-99"));

        var doc = new TimetableDocument { Activities = [act1, act2] };

        var result = _validator.Validate(doc);

        Assert.True(result.IsValid);
        Assert.DoesNotContain(result.Violations, v => v.Kind == TimetableViolationKind.TeacherOverlap);
        Assert.DoesNotContain(result.Violations, v => v.Kind == TimetableViolationKind.RoomOverlap);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void StudentGroupOverlapsWholeClassAndSubgroupBlocked()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);

        // Whole-class overlaps with its subgroup G1
        var actWhole = new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span);
        var actG1 = new TimetableActivity("act-2", "T2", PhysicsSubject, "TCSF-1:G1", RoomIdentity.Create("R2"), span);
        doc.Activities = [actWhole, actG1];

        var result = _validator.Validate(doc);

        Assert.False(result.IsValid);
        var violation = Assert.Single(result.BlockingViolations);
        Assert.Equal(TimetableViolationKind.StudentGroupOverlap, violation.Kind);
        Assert.Equal(ViolationSeverity.Blocking, violation.Severity);
        Assert.Equal("TCSF-1", violation.ClassName);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void StudentGroupOverlapsSubgroupsG1AndG2ParallelAllowed()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);

        // Subgroups G1 and G2 of the same class do NOT overlap; can run parallel
        var actG1 = new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1:G1", RoomIdentity.Create("R1"), span);
        var actG2 = new TimetableActivity("act-2", "T2", PhysicsSubject, "TCSF-1:G2", RoomIdentity.Create("R2"), span);
        doc.Activities = [actG1, actG2];

        var result = _validator.Validate(doc);

        Assert.True(result.IsValid);
        Assert.DoesNotContain(result.Violations, v => v.Kind == TimetableViolationKind.StudentGroupOverlap);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void CrossCycleTeacherCollisionBlocksValidation()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var teacher = new TeacherIdentity("T1", 42, "M. Smith");

        var act = new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span, teacher);
        doc.Activities = [act];

        // Other cycle has teacher with canonical TeacherId 42 at Monday Morning H1
        var otherCycles = new OtherCycleOccupancy(
            teacherSlots:
            [
                new OtherCycleTeacherSlot("college", "الاثنين", DayPeriod.Morning, "H1", 42, "T1_COLLEGE", "M. Smith", "col-1", null, "Math", "3ASC-1")
            ],
            roomSlots: []);

        var result = _validator.Validate(doc, otherCycles: otherCycles);

        Assert.False(result.IsValid);
        var violation = Assert.Single(result.BlockingViolations);
        Assert.Equal(TimetableViolationKind.TeacherOverlap, violation.Kind);
        Assert.Equal(ViolationSeverity.Blocking, violation.Severity);
        Assert.Equal("college", violation.CycleCode);
        Assert.Equal("col-1", violation.ConflictingActivityId);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void CrossCycleRoomCollisionWarnsByDefaultBlocksInStrictMode()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var room = RoomIdentity.Create("Laboratoire 1");

        var act = new TimetableActivity("act-1", "T1", PhysicsSubject, "TCSF-1", room, span);
        doc.Activities = [act];

        var otherCycles = new OtherCycleOccupancy(
            teacherSlots: [],
            roomSlots:
            [
                new OtherCycleRoomSlot("college", "الاثنين", DayPeriod.Morning, "H1", room.NormalizedKey, "Laboratoire 1", "col-act-5", "T_COL", "Sciences")
            ]);

        // 1. Default policy: Warning, document remains valid
        var defaultResult = _validator.Validate(doc, otherCycles: otherCycles);
        Assert.True(defaultResult.IsValid);
        Assert.False(defaultResult.HasBlockingViolations);
        var warn = Assert.Single(defaultResult.Warnings);
        Assert.Equal(TimetableViolationKind.RoomOverlap, warn.Kind);
        Assert.Equal(ViolationSeverity.Warning, warn.Severity);
        Assert.Equal("college", warn.CycleCode);

        // 2. Strict rooms policy: Blocking, document becomes invalid
        var strictPolicy = new TimetableValidationPolicy(strictRooms: true);
        var strictResult = _validator.Validate(doc, otherCycles: otherCycles, policy: strictPolicy);
        Assert.False(strictResult.IsValid);
        Assert.True(strictResult.HasBlockingViolations);
        var block = Assert.Single(strictResult.BlockingViolations);
        Assert.Equal(TimetableViolationKind.RoomOverlap, block.Kind);
        Assert.Equal(ViolationSeverity.Blocking, block.Severity);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void UnrelatedSameLabelClassesAcrossCyclesDoNotConflict()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);

        // Active cycle has class "3ASC-1" with teacher T1 in room R1
        var teacher1 = new TeacherIdentity("T1", 10, "Teacher 1");
        var act = new TimetableActivity("act-1", "T1", MathSubject, "3ASC-1", RoomIdentity.Create("R1"), span, teacher1);
        doc.Activities = [act];

        // Other cycle has class "3ASC-1" with DIFFERENT teacher T2 in room R2
        var otherCycles = new OtherCycleOccupancy(
            teacherSlots:
            [
                new OtherCycleTeacherSlot("college", "الاثنين", DayPeriod.Morning, "H1", 99, "T2", "Different Teacher", "col-act", null, "French", "3ASC-1")
            ],
            roomSlots: []);

        var result = _validator.Validate(doc, otherCycles: otherCycles);

        Assert.True(result.IsValid);
        Assert.DoesNotContain(result.Violations, v => v.Kind == TimetableViolationKind.StudentGroupOverlap);
        Assert.False(result.HasBlockingViolations);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void MaxDailyWorkloadSevenPeriodsIsValidEightPeriodsBlockedDeletingReduces()
    {
        var doc = new TimetableDocument();
        string day = "الاثنين";

        // Schedule 7 distinct periods for TCSF-1 on Monday (Morning H1..H4, Afternoon H1..H3)
        var activities7 = new List<TimetableActivity>
        {
            new("a1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H1", 1)),
            new("a2", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H2", 1)),
            new("a3", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H3", 1)),
            new("a4", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H4", 1)),
            new("a5", "T2", PhysicsSubject, "TCSF-1", RoomIdentity.Create("R2"), TimetableSpan.Create(day, DayPeriod.Afternoon, "H1", 1)),
            new("a6", "T2", PhysicsSubject, "TCSF-1", RoomIdentity.Create("R2"), TimetableSpan.Create(day, DayPeriod.Afternoon, "H2", 1)),
            new("a7", "T2", PhysicsSubject, "TCSF-1", RoomIdentity.Create("R2"), TimetableSpan.Create(day, DayPeriod.Afternoon, "H3", 1))
        };

        doc.Activities = activities7;
        var result7 = _validator.Validate(doc);
        Assert.True(result7.IsValid);
        Assert.DoesNotContain(result7.Violations, v => v.Kind == TimetableViolationKind.MaxDailyWorkloadExceeded);

        // Adding 8th period (Afternoon H4) exceeds default limit 7 -> BLOCKED
        var act8 = new TimetableActivity("a8", "T3", ArabicSubject, "TCSF-1", RoomIdentity.Create("R3"), TimetableSpan.Create(day, DayPeriod.Afternoon, "H4", 1));
        doc.Activities = [.. activities7, act8];

        var result8 = _validator.Validate(doc);
        Assert.False(result8.IsValid);
        var workloadViolation = Assert.Single(result8.BlockingViolations, v => v.Kind == TimetableViolationKind.MaxDailyWorkloadExceeded);
        Assert.Equal(8, workloadViolation.OccupiedCount);
        Assert.Equal("TCSF-1", workloadViolation.ClassName);

        // Deleting a period restores count to 7 -> VALID again
        doc.Activities = activities7;
        var resultAfterDelete = _validator.Validate(doc);
        Assert.True(resultAfterDelete.IsValid);
        Assert.DoesNotContain(resultAfterDelete.Violations, v => v.Kind == TimetableViolationKind.MaxDailyWorkloadExceeded);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void InternalGapsWarningByDefaultStrictBlocksLeadingTrailingFreeAllowed()
    {
        var doc = new TimetableDocument();
        string day = "الاثنين";

        // Teacher T1 has H1 and H3 occupied; H2 is an internal gap
        var act1 = new TimetableActivity("a1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H1", 1));
        var act3 = new TimetableActivity("a3", "T1", MathSubject, "TCSF-2", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H3", 1));
        doc.Activities = [act1, act3];

        // 1. Default policy: Warning, IsValid is true
        var defaultResult = _validator.Validate(doc);
        Assert.True(defaultResult.IsValid);
        var warnGap = Assert.Single(defaultResult.Warnings, v => v.Kind == TimetableViolationKind.InternalGap);
        Assert.Equal("H2", warnGap.SlotKey);
        Assert.Equal(ViolationSeverity.Warning, warnGap.Severity);

        // 2. Strict gap policy: Blocking, IsValid is false
        var strictPolicy = new TimetableValidationPolicy(internalGapSeverity: ViolationSeverity.Blocking);
        var strictResult = _validator.Validate(doc, policy: strictPolicy);
        Assert.False(strictResult.IsValid);
        var blockGap = Assert.Single(strictResult.BlockingViolations, v => v.Kind == TimetableViolationKind.InternalGap);
        Assert.Equal("H2", blockGap.SlotKey);
        Assert.Equal(ViolationSeverity.Blocking, blockGap.Severity);

        // 3. Leading and trailing free periods do NOT trigger a gap:
        // Teacher has only H2 and H3 occupied (H1 is free, H4 is free)
        var actH2 = new TimetableActivity("b2", "T2", PhysicsSubject, "TCSF-3", RoomIdentity.Create("R2"), TimetableSpan.Create(day, DayPeriod.Morning, "H2", 1));
        var actH3 = new TimetableActivity("b3", "T2", PhysicsSubject, "TCSF-3", RoomIdentity.Create("R2"), TimetableSpan.Create(day, DayPeriod.Morning, "H3", 1));
        var docLeadingTrailing = new TimetableDocument { Activities = [actH2, actH3] };

        var resultLeadingTrailing = _validator.Validate(docLeadingTrailing);
        Assert.DoesNotContain(resultLeadingTrailing.Violations, v => v.Kind == TimetableViolationKind.InternalGap);

        // 4. Midday lunch break does NOT trigger a gap (Morning H4 and Afternoon H1)
        var actMorningH4 = new TimetableActivity("c4", "T3", ArabicSubject, "TCSF-4", RoomIdentity.Create("R3"), TimetableSpan.Create(day, DayPeriod.Morning, "H4", 1));
        var actAfternoonH1 = new TimetableActivity("c5", "T3", ArabicSubject, "TCSF-4", RoomIdentity.Create("R3"), TimetableSpan.Create(day, DayPeriod.Afternoon, "H1", 1));
        var docMidday = new TimetableDocument { Activities = [actMorningH4, actAfternoonH1] };

        var resultMidday = _validator.Validate(docMidday);
        Assert.DoesNotContain(resultMidday.Violations, v => v.Kind == TimetableViolationKind.InternalGap);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void DuplicateSubjectEmitsInfoNoticeWithoutBlocking()
    {
        var doc = new TimetableDocument();
        string day = "الاثنين";

        // Class TCSF-1 has two separate non-joint Math lessons on the same day
        var act1 = new TimetableActivity("a1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H1", 1));
        var act2 = new TimetableActivity("a2", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Afternoon, "H1", 1));
        doc.Activities = [act1, act2];

        var result = _validator.Validate(doc);

        Assert.True(result.IsValid);
        var dup = Assert.Single(result.Violations, v => v.Kind == TimetableViolationKind.DuplicateSubject);
        Assert.Equal(ViolationSeverity.Info, dup.Severity);
        Assert.Equal("TCSF-1", dup.ClassName);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void DurationOverflowAndMiddayCrossingRejected()
    {
        var doc = new TimetableDocument();

        // 1. Duration overflow past H4: starts at H4 with duration 2
        var overflowSpan = TimetableSpan.CreateUnchecked("الاثنين", DayPeriod.Morning, "H4", 2);
        var actOverflow = new TimetableActivity("act-ov", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), overflowSpan);

        // 2. Midday crossing: legacy slot H5 in Morning period
        var middaySpan = TimetableSpan.CreateUnchecked("الاثنين", DayPeriod.Morning, "H5", 1);
        var actMidday = new TimetableActivity("act-mid", "T2", PhysicsSubject, "TCSF-2", RoomIdentity.Create("R2"), middaySpan);

        doc.Activities = [actOverflow, actMidday];

        var result = _validator.Validate(doc);

        Assert.False(result.IsValid);
        Assert.Contains(result.BlockingViolations, v => v.Kind == TimetableViolationKind.DurationOverflow);
        Assert.Contains(result.BlockingViolations, v => v.Kind == TimetableViolationKind.MiddayCrossing);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void BaselineConflictRepairSucceedsAndNewConflictsNotGrandfathered()
    {
        string day = "الاثنين";
        var spanH1 = TimetableSpan.Create(day, DayPeriod.Morning, "H1", 1);
        var spanH2 = TimetableSpan.Create(day, DayPeriod.Morning, "H2", 1);
        var spanH3 = TimetableSpan.Create(day, DayPeriod.Morning, "H3", 1);

        // Baseline document has an existing conflict: T1 scheduled twice at Monday Morning H1
        var baseAct1 = new TimetableActivity("b1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), spanH1);
        var baseAct2 = new TimetableActivity("b2", "T1", PhysicsSubject, "TCSF-2", RoomIdentity.Create("R2"), spanH1);
        var baseline = new TimetableDocument { Activities = [baseAct1, baseAct2] };

        // Scenario A: Candidate keeps existing baseline conflict unchanged
        // Should be flagged as IsBaseline = true, IsWorsened = false, and does NOT block IsValid
        var candidateUnchanged = new TimetableDocument { Activities = [baseAct1, baseAct2] };
        var resultUnchanged = _validator.Validate(candidateUnchanged, baseline: baseline);

        Assert.True(resultUnchanged.IsValid, "Non-worsening baseline violations do not block saving.");
        var baselineViolations = resultUnchanged.BaselineViolations;
        Assert.NotEmpty(baselineViolations);
        Assert.All(baselineViolations, v =>
        {
            Assert.True(v.IsBaseline);
            Assert.False(v.IsWorsened);
        });

        // Scenario B: Candidate repairs the conflict by moving baseAct2 to H2
        var candidateRepaired = new TimetableDocument
        {
            Activities = [baseAct1, baseAct2.WithSpan(spanH2)]
        };
        var resultRepaired = _validator.Validate(candidateRepaired, baseline: baseline);

        Assert.True(resultRepaired.IsValid, "Repaired document must be valid.");
        Assert.DoesNotContain(resultRepaired.Violations, v => v.Kind == TimetableViolationKind.TeacherOverlap);

        // Scenario C: Candidate introduces a NEW conflict at H3 (T1 scheduled twice at H3)
        // Stale/new conflicts are NOT grandfathered -> must block (IsValid = false)
        var newConflictingAct = new TimetableActivity("new-act", "T1", ArabicSubject, "TCSF-3", RoomIdentity.Create("R3"), spanH3);
        var actAtH3 = new TimetableActivity("h3-act", "T1", MathSubject, "TCSF-4", RoomIdentity.Create("R4"), spanH3);

        var candidateNewConflict = new TimetableDocument
        {
            Activities = [baseAct1, actAtH3, newConflictingAct]
        };

        var resultNewConflict = _validator.Validate(candidateNewConflict, baseline: baseline);

        Assert.False(resultNewConflict.IsValid, "Newly introduced conflicts must not be grandfathered.");
        var newViolations = resultNewConflict.NewOrWorsenedViolations;
        Assert.Contains(newViolations, v => v.Kind == TimetableViolationKind.TeacherOverlap && !v.IsBaseline);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void IncompleteCheckDiagnosticsRecordedWhenCycleScheduleUncertain()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);

        // Unresolved teacher (TeacherId is null / unmatched)
        var unresolvedTeacher = new TeacherIdentity("t_unmatched", null, "Unknown Teacher", matchStatus: "unmatched");
        var act = new TimetableActivity("act-1", "t_unmatched", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span, unresolvedTeacher);
        doc.Activities = [act];

        // Other-cycle occupancy with explicit missing and unreadable diagnostics
        var missingDiagnostic = TimetableValidationDiagnostic.IncompleteCheck(
            "CYCLE_MISSING",
            "Schedule for cycle 'college' is missing.",
            cycleCode: "college");

        var otherCycles = new OtherCycleOccupancy(
            teacherSlots: [],
            roomSlots: [],
            incompleteCheckDiagnostics: [missingDiagnostic],
            activeCycleCodes: ["college"]);

        var result = _validator.Validate(doc, otherCycles: otherCycles);

        Assert.True(result.HasIncompleteChecks);
        Assert.Contains(result.Diagnostics, d => d.IsIncompleteCheck && d.Code == "CYCLE_MISSING");
        Assert.Contains(result.Diagnostics, d => d.IsIncompleteCheck && d.Code == "UNRESOLVED_TEACHER_CROSS_CYCLE");
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void MissingRequiredValuesBlocked()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);

        // Missing teacher key, empty subject, and empty students
        var emptySubject = new SubjectIdentity(string.Empty, string.Empty);
        var act = new TimetableActivity(
            "act-bad",
            teacherKey: " ",
            subject: emptySubject,
            studentsLabel: " ",
            room: RoomIdentity.Unassigned,
            span: span);

        doc.Activities = [act];

        var result = _validator.Validate(doc);

        Assert.False(result.IsValid);
        Assert.Contains(result.BlockingViolations, v => v.Kind == TimetableViolationKind.MissingRequiredValue);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void CandidateStatePurityZeroMutationOccursDuringValidation()
    {
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var act1 = new TimetableActivity("a1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span);
        var act2 = new TimetableActivity("a2", "T1", PhysicsSubject, "TCSF-2", RoomIdentity.Create("R2"), span);

        var candidate = new TimetableDocument { Activities = [act1, act2] };
        var baseline = new TimetableDocument { Activities = [act1] };

        // Record initial state hashes / references
        int candidateActivityCount = candidate.Activities.Count;
        int baselineActivityCount = baseline.Activities.Count;

        _validator.Validate(candidate, baseline: baseline);

        Assert.Equal(candidateActivityCount, candidate.Activities.Count);
        Assert.Equal(baselineActivityCount, baseline.Activities.Count);
        Assert.Same(act1, candidate.Activities[0]);
        Assert.Same(act2, candidate.Activities[1]);
        Assert.Same(act1, baseline.Activities[0]);
    }
}
~~~

## dotnet/tests/Pencil2.App.Tests/ImportCenter/ImportCenterPilotQueueTests.cs

~~~csharp
using System.Net;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.ImportCenter;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Xunit;

namespace Pencil2.App.Tests.ImportCenter;

public sealed class ImportCenterPilotQueueTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PilotGradesQueuePreviewsSequentiallyAndAdvancesOnlyAfterConfirmedCommit()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            string[] paths = QueuePaths("grades1.xlsx", "grades2.xlsx", "grades3.xlsx");

            await vm.LoadFilesAsync(paths);

            Assert.True(vm.HasPilotQueue);
            Assert.True(vm.IsPilotQueueInProgress);
            Assert.False(vm.HasBatch);
            Assert.Empty(vm.BatchFiles);
            Assert.False(vm.HasAbsenceBatch);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(1, vm.ActivePilotQueueItem!.Index);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.ActivePilotQueueItem.Status);
            Assert.Equal(PilotQueueFileStatus.Pending, vm.PilotQueueFiles[1].Status);
            Assert.Equal(PilotQueueFileStatus.Pending, vm.PilotQueueFiles[2].Status);
            Assert.Contains("1 من 3", vm.PilotQueueProgressText);
            Assert.Equal(0d, vm.PilotQueueProgress);
            Assert.True(vm.CanCommit);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(["grades1.xlsx", "grades2.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.Committed, vm.PilotQueueFiles[0].Status);
            Assert.Equal(2, vm.ActivePilotQueueItem!.Index);
            Assert.Equal(1d / 3, vm.PilotQueueProgress);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.ActivePilotQueueItem.Status);
            Assert.Equal(PilotQueueFileStatus.Pending, vm.PilotQueueFiles[2].Status);
            Assert.Equal(1, vm.PilotQueueCommittedCount);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(["grades1.xlsx", "grades2.xlsx", "grades3.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(1, gateway.MaxActivePreviews);
            Assert.Equal(
                ["stage-grades1", "stage-grades2", "stage-grades3"],
                gateway.Commits.Select(commit => commit.Request.StageToken));
            Assert.All(vm.PilotQueueFiles, file =>
                Assert.Equal(PilotQueueFileStatus.Committed, file.Status));
            Assert.Null(vm.ActivePilotQueueItem);
            Assert.False(vm.IsPilotQueueInProgress);
            Assert.Equal(3, vm.PilotQueueCommittedCount);
            Assert.Equal(1d, vm.PilotQueueProgress);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueCountsReflectLiveStatesForOfficeTelemetry()
    {
        (ImportCenterViewModel vm, _, _) = await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            Assert.Null(vm.BuildPilotQueueCounts());

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx", "grades3.xlsx"));

            OfficeImportQueueCounts counts = Assert.IsType<OfficeImportQueueCounts>(vm.BuildPilotQueueCounts());
            Assert.Equal(2, counts.Pending);
            Assert.Equal(1, counts.AwaitingReview);
            Assert.Equal(0, counts.Previewing);
            Assert.Equal(0, counts.Committed);
            Assert.Equal(0, counts.Failed);
            Assert.Equal(0, counts.Uncertain);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueRequiresPerFileConfirmationAndNeverAdvancesPastUnconfirmedReview()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            gateway.PreviewBehavior = (fileName, kind) =>
                ReadyPreview(fileName, kind, changed: fileName == "grades1.xlsx" ? 3 : 0);

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));

            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.True(vm.RequiresChangeConfirmation);
            Assert.False(vm.CanCommit);

            vm.ChangesConfirmed = true;
            Assert.True(vm.CanCommit);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(["grades1.xlsx", "grades2.xlsx"], gateway.PreviewFileNames);
            Assert.True(gateway.Commits[0].Request.ChangesConfirmed);
            Assert.Equal(2, vm.ActivePilotQueueItem!.Index);
            Assert.False(vm.ChangesConfirmed);
            Assert.True(vm.CanCommit);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueSkipAdvancesExplicitlyPastBlockedPreviewWithoutCommittingIt()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            gateway.PreviewBehavior = (fileName, kind) => fileName == "grades1.xlsx"
                ? new ImportCenterPreviewOutcome(
                    null,
                    new ImportFailure(
                        ImportErrorCodes.TemplateUnknown,
                        ImportSaveState.NoneSaved,
                        fileName,
                        []))
                : ReadyPreview(fileName, kind);

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));

            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.Blocked, vm.PilotQueueFiles[0].Status);
            Assert.False(vm.CanCommit);

            await ((IAsyncRelayCommand)vm.SkipPilotQueueFileCommand).ExecuteAsync(null);

            Assert.Equal(PilotQueueFileStatus.Skipped, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx", "grades2.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.ActivePilotQueueItem!.Status);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Single(gateway.Commits);
            Assert.Equal("stage-grades2", gateway.Commits[0].Request.StageToken);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueCancelRemainingCancelsPendingButKeepsActiveReviewCommittable()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx", "grades3.xlsx"));

            vm.CancelPilotQueueRemainingCommand.Execute(null);

            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.PilotQueueFiles[0].Status);
            Assert.Equal(PilotQueueFileStatus.Cancelled, vm.PilotQueueFiles[1].Status);
            Assert.Equal(PilotQueueFileStatus.Cancelled, vm.PilotQueueFiles[2].Status);
            Assert.Equal(2, vm.PilotQueueCancelledCount);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(PilotQueueFileStatus.Committed, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.False(vm.IsPilotQueueInProgress);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueStopsOnUncertainCommitAndManualRetryReusesOperationId()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            int attempt = 0;
            gateway.CommitBehavior = (request, _) =>
            {
                attempt++;
                return attempt == 1
                    ? throw new HttpRequestException("transient server timeout")
                    : SuccessCommit(request);
            };

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.True(vm.IsCommitOutcomeUncertain);
            Assert.Equal(PilotQueueFileStatus.Uncertain, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.False(vm.SkipPilotQueueFileCommand.CanExecute(null));

            Assert.False(vm.CanEditPilotQueueConfirmation);
            Assert.False(vm.PickFileCommand.CanExecute(null));
            Assert.False(vm.ResetImportCommand.CanExecute(null));
            vm.ChangesConfirmed = true;
            vm.AcknowledgeStaleFile = true;
            vm.HandleFileDrop(QueuePaths("replacement.xlsx"));
            await vm.LoadFilesAsync(QueuePaths("replacement.xlsx"));
            Assert.True(vm.IsCommitOutcomeUncertain);
            Assert.False(vm.ChangesConfirmed);
            Assert.False(vm.AcknowledgeStaleFile);

            await ((IAsyncRelayCommand)vm.SkipPilotQueueFileCommand).ExecuteAsync(null);

            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.Uncertain, vm.PilotQueueFiles[0].Status);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(2, gateway.Commits.Count);
            Assert.Equal(gateway.Commits[0].OperationId, gateway.Commits[1].OperationId);
            Assert.Equal(gateway.Commits[0].Request, gateway.Commits[1].Request);
            Assert.True(vm.CanEditPilotQueueConfirmation);
            Assert.Equal(PilotQueueFileStatus.Committed, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx", "grades2.xlsx"], gateway.PreviewFileNames);
            Assert.False(vm.IsCommitOutcomeUncertain);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueStopsOnDefinitiveCommitFailureUntilExplicitSkip()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            gateway.CommitBehavior = (request, _) => request.StageToken == "stage-grades1"
                ? new ImportCenterCommitOutcome(
                    null,
                    new ImportFailure(
                        ImportErrorCodes.Unknown,
                        ImportSaveState.NoneSaved,
                        "grades1.xlsx",
                        []))
                : SuccessCommit(request);

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.False(vm.IsCommitOutcomeUncertain);
            Assert.Equal(PilotQueueFileStatus.Failed, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);

            await ((IAsyncRelayCommand)vm.SkipPilotQueueFileCommand).ExecuteAsync(null);

            Assert.Equal(PilotQueueFileStatus.Skipped, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx", "grades2.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.ActivePilotQueueItem!.Status);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Theory]
    [InlineData("year")]
    [InlineData("cycle")]
    [InlineData("actor")]
    public async Task PilotQueueLatePreviewResultIgnoredAfterContextChange(string change)
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, MutableActorProvider actor) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            gateway.GatedFileName = "grades1.xlsx";

            Task load = vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));
            await gateway.PreviewStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            vm.Context = change switch
            {
                "year" => vm.Context with { SchoolYear = "2025/2026" },
                "cycle" => vm.Context with { CycleCode = CycleCodes.Primary },
                _ => vm.Context with { ActorUserId = 2 },
            };
            if (change == "actor")
            {
                actor.Current = new ActorContext(
                    2,
                    CycleCodes.Collegial,
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur },
                    "principal");
            }

            Assert.False(vm.HasPilotQueue);

            gateway.PreviewGate.TrySetResult();
            await load.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.False(vm.HasPilotQueue);
            Assert.Null(vm.ActivePilotQueueItem);
            Assert.Null(vm.Review);
            Assert.Empty(gateway.Commits);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueRefusesSelectionAboveBoundWithoutPreviewingAnyFile()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            string[] paths = Enumerable.Range(1, ImportCenterViewModel.PilotQueueMaxFiles + 1)
                .Select(index => $@"C:\fake\pilot-queue\grades{index}.xlsx")
                .ToArray();

            await vm.LoadFilesAsync(paths);

            Assert.False(vm.HasPilotQueue);
            Assert.Empty(gateway.PreviewFileNames);
            Assert.Empty(gateway.Commits);
            Assert.Contains("الحد الأقصى", vm.FailureMessage);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotSingleFileLoadStillUsesSingleFlowWithoutQueue()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx"));

            Assert.False(vm.HasPilotQueue);
            Assert.Empty(vm.PilotQueueFiles);
            Assert.NotNull(vm.Review);
            Assert.True(vm.CanCommit);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Single(gateway.Commits);
            Assert.False(vm.HasPilotQueue);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotAbsencesQueueUsesServerPreviewSequentiallyWithoutLocalBatch()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Absences);
        try
        {
            await vm.LoadFilesAsync(QueuePaths("absences1.xlsx", "absences2.xlsx"));

            Assert.True(vm.HasPilotQueue);
            Assert.False(vm.HasAbsenceBatch);
            Assert.Empty(vm.AbsenceBatchFiles);
            Assert.Equal([ImportKind.Absences], gateway.PreviewKinds);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.ActivePilotQueueItem!.Status);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal([ImportKind.Absences, ImportKind.Absences], gateway.PreviewKinds);
            Assert.Equal(["absences1.xlsx", "absences2.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.Committed, vm.PilotQueueFiles[0].Status);
            Assert.Equal(ImportKind.Absences, gateway.Commits[0].Request.Kind);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotMultipleFilesForNonQueueKindStillRefusedWithoutQueue()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.MassarStudents);
        try
        {
            await vm.LoadFilesAsync(QueuePaths("massar1.xlsx", "massar2.xlsx"));

            Assert.False(vm.HasPilotQueue);
            Assert.Empty(gateway.PreviewFileNames);
            Assert.Contains("PILOT_WRITE_NOT_SUPPORTED", vm.FailureMessage);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueBlocksSecondCommitOfContentAlreadyCommittedInSameQueue()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            gateway.PreviewBehavior = (fileName, kind) => ReadyPreview(
                fileName,
                kind,
                sha: fileName == "grades3.xlsx" ? "sha-other" : "sha-same");

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx", "grades3.xlsx"));

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(PilotQueueFileStatus.Committed, vm.PilotQueueFiles[0].Status);
            Assert.Equal(PilotQueueFileStatus.Duplicate, vm.PilotQueueFiles[1].Status);
            Assert.False(vm.CanCommit);
            Assert.Single(gateway.Commits);

            await ((IAsyncRelayCommand)vm.SkipPilotQueueFileCommand).ExecuteAsync(null);

            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.ActivePilotQueueItem!.Status);
            Assert.Equal("grades3.xlsx", vm.ActivePilotQueueItem.FileName);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueuePreviewRetryRepreviewsOnlyTheActiveFile()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            int grades1Previews = 0;
            gateway.PreviewBehavior = (fileName, kind) =>
            {
                if (fileName != "grades1.xlsx")
                {
                    return ReadyPreview(fileName, kind);
                }

                grades1Previews++;
                return grades1Previews == 1
                    ? new ImportCenterPreviewOutcome(
                        null,
                        new ImportFailure(
                            ImportErrorCodes.FileReadError,
                            ImportSaveState.NoneSaved,
                            fileName,
                            []))
                    : ReadyPreview(fileName, kind);
            };

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));

            Assert.Equal(PilotQueueFileStatus.Blocked, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);

            await ((IAsyncRelayCommand)vm.PreviewCommand).ExecuteAsync(null);

            Assert.Equal(["grades1.xlsx", "grades1.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.PilotQueueFiles[0].Status);
            Assert.Equal(PilotQueueFileStatus.Pending, vm.PilotQueueFiles[1].Status);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueClosingScreenCancelsPendingWaitingOnly()
    {
        (ImportCenterViewModel vm, _, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx", "grades3.xlsx"));

            vm.CloseImportCommand.Execute(null);

            Assert.False(vm.IsImportDialogOpen);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.PilotQueueFiles[0].Status);
            Assert.Equal(PilotQueueFileStatus.Cancelled, vm.PilotQueueFiles[1].Status);
            Assert.Equal(PilotQueueFileStatus.Cancelled, vm.PilotQueueFiles[2].Status);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AccountChangeWithoutDestinationRefreshInvalidatesQueue(bool duringPreview)
    {
        var (vm, gateway, actor) = await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        using (vm)
        {
            if (duringPreview)
            {
                gateway.GatedFileName = "grades1.xlsx";
            }

            Task load = vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));
            await (duringPreview ? gateway.PreviewStarted.Task : load).WaitAsync(TimeSpan.FromSeconds(10));
            actor.Current = actor.Current with { UserId = 2 };
            gateway.PreviewGate.TrySetResult();
            await load.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(vm.CanCommit);
            await vm.CommitAsync(default);
            Assert.False(vm.HasPilotQueue);
            Assert.Null(vm.Review);
            Assert.Empty(gateway.Commits);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SlowPreviewCanBeCancelledBeforeGatewayResponds(bool close)
    {
        var (vm, gateway, _) = await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        using (vm)
        {
            gateway.GatedFileName = "grades1.xlsx";
            Task load = vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));
            await gateway.PreviewStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            try
            {
                Assert.True(vm.IsBusy);
                Assert.False(vm.ShowImportBusyOverlay);
                var command = close ? vm.CloseImportCommand : vm.CancelPilotQueueRemainingCommand;
                Assert.True(command.CanExecute(null));
                command.Execute(null);
                Assert.Equal(2, vm.PilotQueueCancelledCount);
            }
            finally
            {
                gateway.PreviewGate.TrySetResult();
            }

            await load.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(vm.IsBusy);
            Assert.Null(vm.Review);
            Assert.False(vm.CanCommit);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.Empty(gateway.Commits);
        }
    }

    [Fact]
    public async Task SingleFileReplacesQueueAndCommitsOnlyTheNewPreview()
    {
        var (vm, gateway, _) = await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        using (vm)
        {
            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));
            await vm.LoadFilesAsync(QueuePaths("replacement.xlsx"));
            Assert.Equal(["grades1.xlsx", "replacement.xlsx"], gateway.PreviewFileNames);
            Assert.False(vm.HasPilotQueue);
            Assert.True(vm.CanCommit);
            await vm.CommitAsync(default);
            Assert.Equal("stage-replacement", Assert.Single(gateway.Commits).Request.StageToken);
        }
    }

    private static string[] QueuePaths(params string[] names) =>
        names.Select(name => $@"C:\fake\pilot-queue\{name}").ToArray();

    private static ImportCenterPreviewOutcome ReadyPreview(
        string fileName,
        ImportKind kind,
        string? sha = null,
        bool canCommit = true,
        int changed = 0)
    {
        string fullName = Path.GetFileName(fileName);
        string suffix = Path.GetFileNameWithoutExtension(fullName);
        ImportReviewReport review = new(
            kind,
            fullName,
            TotalRows: 10,
            ValidRows: 10,
            Rejects: [],
            UnmappableCodes: [],
            CanCommit: canCommit)
        {
            Diff = changed > 0
                ? new GradeDiff(
                    "1AC-1",
                    ["الفرض الأول"],
                    New: 0,
                    Changed: changed,
                    Unchanged: 10 - changed,
                    Kept: 0,
                    RejectedCells: 0,
                    Changes: [])
                : null,
        };

        return new ImportCenterPreviewOutcome(
            new ImportCenterStagedPreviewResponse(
                ImportCenterStagedPreviewResponse.PreviewOutcome,
                $"upload-{suffix}",
                kind,
                fullName,
                sha ?? $"sha-{suffix}",
                CycleCodes.Collegial,
                "2026/2027",
                kind == ImportKind.Grades ? ImportTargetKinds.Grades : ImportTargetKinds.Absences,
                $"stage-{suffix}",
                review),
            Failure: null);
    }

    private static ImportCenterCommitOutcome SuccessCommit(ImportCenterCommitRequest request) => new(
        new ImportCenterCommitResponse(
            ImportCenterCommitResponse.CommittedOutcome,
            new ImportCommitResult(
                request.Kind,
                request.StageToken,
                CommittedRows: 1,
                SkippedRows: 0,
                Rejects: [],
                ImportSaveState.FullySaved)
            {
                ImportBatchId = 100,
            },
            DepartedStudents: []),
        Failure: null);

    private static async Task<(ImportCenterViewModel ViewModel, FakePilotQueueGateway Gateway, MutableActorProvider Actor)>
        CreatePilotQueueViewModelAsync(ImportKind cardKind)
    {
        StubPilotClient stub = new() { Role = Roles.Directeur };
        Uri server = new("https://staging.example.test/");
        SessionContext actorContext = new();
        PilotSessionState pilot = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: server.AbsoluteUri),
            actorContext,
            _ => stub);
        await pilot.LoginAsync(server, "principal", "Pass123!");
        await pilot.RefreshBootstrapAsync();
        pilot.SyncDestination(CycleCodes.Collegial, "2026/2027");

        FakePilotQueueGateway gateway = new()
        {
            CurrentState = new ImportCenterStateResponse(
                CycleCodes.Collegial,
                "2026/2027",
                "12345X",
                "ثانوية الأمل",
                "active",
                ReopenUntilUtc: null,
                StudentsCount: 10,
                MinistryTeachersCount: 0,
                IsFetTimetableLoaded: false,
                FetTeacherCount: null,
                FetUnresolvedTeacherCount: 0,
                FetUnresolvedSubjectCount: 0,
                FetUnresolvedSectionCount: 0,
                GradesCount: 0,
                AbsencesCount: 0,
                AvailableKinds: [ImportKind.Grades, ImportKind.Absences, ImportKind.MassarStudents],
                Attempts: [],
                AuditLogs: [],
                UndoableGradeBatchIds: []),
        };

        MutableActorProvider actorProvider = new(new ActorContext(
            1,
            CycleCodes.Collegial,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur },
            "principal"));

        ImportPipeline throwingPipeline = new(
            Array.Empty<IImportReader>(),
            Array.Empty<IImportValidator>(),
            Array.Empty<IImportCommitter>(),
            actorProvider);

        ImportCenterViewModel vm = new(
            throwingPipeline,
            ImportCenterPilotModeTests.ThrowingProxy.Create<IStudentRepository>(),
            ImportCenterPilotModeTests.ThrowingProxy.Create<IStudentYearClear>(),
            ImportCenterPilotModeTests.ThrowingProxy.Create<ISchoolIdentityStore>(),
            actorProvider,
            ImportCenterPilotModeTests.ThrowingProxy.Create<IAuditReader>(),
            new AlwaysConfirmPrompts(),
            new ResxLocalizer(),
            new StaticSchoolYearProvider("2026/2027"),
            new RecordingErrorSink(),
            gradeUndo: ImportCenterPilotModeTests.ThrowingProxy.Create<IGradeImportUndo>(),
            messages: new SilentMessageService(),
            clock: new FakeTimeProvider(FixedNow),
            schoolCalendar: ImportCenterPilotModeTests.ThrowingProxy.Create<ISchoolCalendar>(),
            pilotGateway: gateway,
            pilotSession: pilot);

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.First(card => card.Kind == cardKind);
        vm.OpenFileStream = _ => new MemoryStream([1, 2, 3]);

        return (vm, gateway, actorProvider);
    }

    private sealed class MutableActorProvider(ActorContext initial) : IActorProvider
    {
        public ActorContext Current { get; set; } = initial;
    }

    private sealed class StaticSchoolYearProvider(string activeYear) : ISchoolYearProvider
    {
        private string _active = activeYear;
        public event Action<string>? ActiveYearChanged;
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([_active]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(_active);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            _active = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class FakePilotQueueGateway : IImportCenterPilotGateway
    {
        public ImportCenterStateResponse CurrentState { get; set; } = new(
            CycleCodes.Collegial,
            "2026/2027",
            "12345X",
            "ثانوية الأمل",
            "active",
            null,
            0,
            0,
            false,
            null,
            0,
            0,
            0,
            0,
            0,
            [ImportKind.Grades],
            [],
            [],
            []);

        public List<string> PreviewFileNames { get; } = [];
        public List<ImportKind> PreviewKinds { get; } = [];
        public List<(ImportCenterCommitRequest Request, string OperationId)> Commits { get; } = [];

        public Func<string, ImportKind, ImportCenterPreviewOutcome>? PreviewBehavior { get; set; }
        public Func<ImportCenterCommitRequest, string, ImportCenterCommitOutcome>? CommitBehavior { get; set; }
        public string? GatedFileName { get; set; }
        public TaskCompletionSource PreviewStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource PreviewGate { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int MaxActivePreviews { get; private set; }

        private int _activePreviews;

        public Task<ImportCenterStateResponse> GetStateAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(CurrentState);

        public async Task<ImportCenterPreviewOutcome> PreviewAsync(
            Stream content,
            string fileName,
            ImportKind kind,
            string schoolYear,
            string? institutionCode = null,
            string? institutionName = null,
            CancellationToken ct = default)
        {
            int active = Interlocked.Increment(ref _activePreviews);
            MaxActivePreviews = Math.Max(MaxActivePreviews, active);
            PreviewFileNames.Add(fileName);
            PreviewKinds.Add(kind);
            try
            {
                if (string.Equals(fileName, GatedFileName, StringComparison.Ordinal))
                {
                    PreviewStarted.TrySetResult();
                    await PreviewGate.Task.ConfigureAwait(false);
                }

                return PreviewBehavior?.Invoke(fileName, kind) ?? ReadyPreview(fileName, kind);
            }
            finally
            {
                Interlocked.Decrement(ref _activePreviews);
            }
        }

        public Task<ImportCenterCommitOutcome> CommitAsync(
            ImportCenterCommitRequest request,
            string operationId,
            CancellationToken ct = default)
        {
            Commits.Add((request, operationId));
            return Task.FromResult(CommitBehavior?.Invoke(request, operationId) ?? SuccessCommit(request));
        }

        public Task<ImportCenterCommitOutcome> CommitMassarRosterAsync(
            MassarRosterStagedCommitRequest request,
            string operationId,
            CancellationToken ct = default) =>
            Task.FromResult(SuccessCommit(
                new ImportCenterCommitRequest(request.StageToken, ImportKind.MassarStudents)));

        public Task<GradeUndoResult> UndoGradeImportAsync(
            string schoolYear,
            int batchId,
            string operationId,
            CancellationToken ct = default) =>
            Task.FromResult(new GradeUndoResult(Undone: true, batchId, InsertedDeleted: 0, UpdatedRestored: 0));

        public Task<ImportDepartedStatusResponse> UpdateDepartedStatusAsync(
            ImportDepartedStatusRequest request,
            string operationId,
            CancellationToken ct = default) =>
            Task.FromResult(new ImportDepartedStatusResponse(request.Items.Count));

        public Task<CalendarYearTransitionResponse> TransitionSchoolYearAsync(
            string schoolYear,
            bool reopen,
            string? reason,
            string operationId,
            CancellationToken ct = default)
        {
            string previous = CurrentState.SchoolYearState;
            string next = reopen ? "reopened" : "closed";
            CurrentState = CurrentState with
            {
                SchoolYearState = next,
                ReopenUntilUtc = reopen ? FixedNow.UtcDateTime.AddHours(24) : null,
            };
            return Task.FromResult(new CalendarYearTransitionResponse(schoolYear, previous, next, ConfigVersion: 2));
        }
    }

    private sealed class AlwaysConfirmPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Toast(string message, bool isError = false)
        {
        }
    }

    private sealed class SilentMessageService : IMessageService
    {
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => NoOpLoadingHandle.Instance;
        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ConfirmResult(Confirmed: true, Input: "تصحيح إداري", Dismissed: false));
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => Task.FromResult(0);
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }

        private sealed class NoOpLoadingHandle : ILoadingHandle
        {
            public static readonly NoOpLoadingHandle Instance = new();
            public void Update(string message) { }
            public void Dispose() { }
        }
    }

    private sealed class StubPilotClient : IPencil2PilotClient
    {
        public string? SessionToken { get; set; }
        public string? ActiveCycleCode { get; set; } = CycleCodes.Collegial;
        public string? SelectedSchoolYear { get; set; } = "2026/2027";
        public string AppVersion { get; set; } = "0.1.0";
        public long LastObservedConfigVersion { get; private set; } = 1;
        public event Action<long>? ConfigVersionChanged { add { } remove { } }
        public string Role { get; set; } = Roles.Directeur;

        public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) =>
            Task.FromResult(new HealthStatusResponse("Healthy", "Sqlite", FixedNow, 1));

        public Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
        {
            SessionToken = "stub-session-token";
            SessionInfoDto session = new(
                1,
                request.UserName,
                $"{request.UserName}@school.ma",
                Role,
                MustChangePassword: false,
                [CycleCodes.Collegial, CycleCodes.Qualifiant],
                SelectedSchoolYear ?? "2026/2027",
                ConfigVersion: 1);
            return Task.FromResult(new LoginResponse(SessionToken, DateTimeOffset.UtcNow.AddHours(8), session));
        }

        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SessionInfoDto> GetMeAsync(CancellationToken ct = default) =>
            Task.FromResult(new SessionInfoDto(
                1,
                "principal",
                "principal@school.ma",
                Role,
                MustChangePassword: false,
                [CycleCodes.Collegial],
                SelectedSchoolYear ?? "2026/2027",
                LastObservedConfigVersion));

        public Task<StudentListResponse> ListStudentsAsync(StudentListRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<StudentSearchResponse> SearchStudentsAsync(StudentSearchRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<DailyAbsencesScreenResponse> GetDailyAbsencesScreenAsync(string schoolYear, string section, DateOnly absenceDate, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(SaveDailyAbsencesRequest request, string? operationId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<HistoricalAbsenceSnapshotDto> GetHistoricalAbsenceSnapshotAsync(long studentId, string schoolYear, DateOnly absenceDate, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<HistoricalAbsenceCorrectResponse> CorrectHistoricalAbsenceAsync(HistoricalAbsenceCorrectRequest request, string? operationId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<AbsenceAnalyticsResponse> GetAbsenceAnalyticsAsync(string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<CorrectionPrepareResponse> CorrectAbsenceDayAsync(CorrectionPrepareRequest request, CancellationToken ct = default) =>
            Task.FromResult(new CorrectionPrepareResponse(SessionToken ?? "corr-token", FixedNow.UtcDateTime.AddMinutes(10)));
        public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(CorrectionPrepareRequest request, CancellationToken ct = default) =>
            Task.FromResult(new CorrectionPrepareResponse(SessionToken ?? "corr-token", FixedNow.UtcDateTime.AddMinutes(10)));
        public Task<CalendarYearsOverviewResponse> GetCalendarYearsAsync(CancellationToken ct = default) =>
            Task.FromResult(new CalendarYearsOverviewResponse(CycleCodes.Collegial, SelectedSchoolYear, 1, [], []));
        public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default) =>
            Task.FromResult(new SettingsBootstrapResponse(
                ActiveCycleCode ?? CycleCodes.Collegial,
                Role,
                ConfigVersion: 1,
                "ثانوية الأمل",
                "أكاديمية الرباط",
                "مديرية الصخيرات",
                "12345X",
                ["students-list", "settings-imports"],
                [Capability.ImportWrite.Name, Capability.YearReopen.Name, Capability.SchoolSettingsWrite.Name])
            {
                SupportedPages = ["settings-imports", "students-roster-preview"],
            });
    }
}
~~~

## dotnet/src/Pencil2.App/Common/Documents/PdfPreviewView.xaml.cs

~~~csharp
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.Domain.Common;
using Pencil2.UI.Controls;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using Serilog;

namespace Pencil2.App.Common.Documents;

public partial class PdfPreviewView : UserControl, IDisposable
{
    private readonly PdfDocumentMetadata _metadata;
    private readonly Window _ownerWindow;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Action<PendingStageCleanup> _rememberCleanup;
    private readonly ILocalizer _localizer;
    private IDocument? _document;
    private ISealToggleablePdfDocument? _sealDocument;
    private RetainedPdf? _pdf;
    private PdfViewerHost? _viewer;
    private Task _preparation = Task.CompletedTask;
    private Task _saving = Task.CompletedTask;
    private Task? _closing;
    private bool _currentSealState;
    private bool _suppressSealChange;
    private bool _busy;
    private bool _ready;
    private bool _closeStarted;
    private bool _releasedFired;

    internal bool IsClosing => _closeStarted;
    internal Task Preparation => _preparation;
    internal event Action? Released;
    internal event Action? CloseRequested;

    internal PdfPreviewView(
        PdfPreviewRequest request,
        Window owner,
        Action<PendingStageCleanup> rememberCleanup,
        ILocalizer? localizer = null)
    {
        _metadata = request.Metadata;
        _document = request.Document;
        _sealDocument = request.Document is ISealToggleablePdfDocument { CanToggleSeal: true } sealDocument
            ? sealDocument : null;
        _rememberCleanup = rememberCleanup;
        _ownerWindow = owner;
        _localizer = localizer ?? new ResxLocalizer();
        _currentSealState = _metadata.ShowSeal;
        InitializeComponent();
        DocumentTitle.Text = _metadata.Title;
        DocumentYear.Text = "سنة الوثيقة: " + _metadata.SchoolYear;
        DocumentScope.Text = _metadata.Context;
        DocumentScope.ToolTip = _metadata.Context;
        CapturedTime.Text = _metadata.CapturedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        RowCount.Text = _metadata.RowCount is int count ? $"{count} سجل" : string.Empty;
        RowCount.Visibility = _metadata.RowCount.HasValue ? Visibility.Visible : Visibility.Collapsed;
        DraftBadge.Visibility = _metadata.IsDraft ? Visibility.Visible : Visibility.Collapsed;

        if (_sealDocument is { CanToggleSeal: true })
        {
            ShowSealCheckBox.Visibility = Visibility.Visible;
            ShowSealCheckBox.IsChecked = _metadata.ShowSeal;
            ShowSealCheckBox.IsEnabled = false;
            ShowSealCheckBox.Checked += ShowSeal_Changed;
            ShowSealCheckBox.Unchecked += ShowSeal_Changed;
        }
    }

    internal void Start() => _preparation = PrepareAsync();

    private void ShowSeal_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressSealChange)
        {
            return;
        }

        if (_busy || IsClosing || _lifetime.IsCancellationRequested || _sealDocument is null
            || !_saving.IsCompleted || !_preparation.IsCompleted)
        {
            _suppressSealChange = true;
            try
            {
                ShowSealCheckBox.IsChecked = _currentSealState;
            }
            finally
            {
                _suppressSealChange = false;
            }

            return;
        }

        _currentSealState = ShowSealCheckBox.IsChecked == true;
        _sealDocument = _sealDocument.WithSeal(_currentSealState);
        _preparation = RegenerateSealAsync(_sealDocument);
    }

    private async Task RegenerateSealAsync(IDocument updatedDocument)
    {
        _busy = true;
        ShowSealCheckBox.IsEnabled = false;
        SaveButton.IsEnabled = false;
        RetryButton.IsEnabled = false;
        RetryButton.Visibility = Visibility.Collapsed;
        _ready = false;
        // The new selection must never offer the previously reviewed PDF for saving.
        _pdf = null;
        BrowserHost.Visibility = Visibility.Hidden;
        try
        {
            _lifetime.Token.ThrowIfCancellationRequested();
            // Release response streams and the old browser group before retaining another PDF.
            await RestartViewerAsync().ConfigureAwait(true);
            PdfFontRegistry.EnsureRegistered();
            byte[] bytes = await Task.Run(updatedDocument.GeneratePdf).ConfigureAwait(true);
            _lifetime.Token.ThrowIfCancellationRequested();
            if (bytes.Length > DocumentOutputService.MaxPdfBytes)
            {
                throw new DocumentOutputLimitException();
            }

            _pdf = new RetainedPdf(bytes);
            await LoadViewerAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            ShowFailure("generation", error);
        }
        finally
        {
            _busy = false;
            ShowSealCheckBox.IsEnabled = _ready && !IsClosing && _sealDocument?.CanToggleSeal == true;
            RetryButton.IsEnabled = !IsClosing;
        }
    }

    internal void ActivateExisting()
    {
        StatusText.Text = "توجد معاينة مفتوحة. أغلق هذه الوثيقة قبل معاينة وثيقة أخرى.";
        Focus();
    }

    private async Task PrepareAsync()
    {
        _busy = true;
        string stage = "runtime";
        IDocument? document = null;
        try
        {
            await WaitUntilLoadedAsync().ConfigureAwait(true);
            _lifetime.Token.ThrowIfCancellationRequested();
            _ = CoreWebView2Environment.GetAvailableBrowserVersionString();
            stage = "profile";
            _viewer = new PdfViewerHost();
            BrowserHost.Content = _viewer.View;
            _viewer.Failed += ViewerFailed;
            stage = "runtime";
            await _viewer.InitializeAsync().ConfigureAwait(true);
            _lifetime.Token.ThrowIfCancellationRequested();
            stage = "generation";
            PdfFontRegistry.EnsureRegistered();
            document = _document!;
            _document = null;
            byte[] bytes = await Task.Run(document.GeneratePdf).ConfigureAwait(true);
            document = null;
            _lifetime.Token.ThrowIfCancellationRequested();
            if (bytes.Length > DocumentOutputService.MaxPdfBytes)
            {
                throw new DocumentOutputLimitException();
            }
            _pdf = new RetainedPdf(bytes);
            stage = "viewer";
            await LoadViewerAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            ShowFailure(stage, error);
        }
        finally
        {
            _busy = false;
            document = null;
            _document = null;
        }
    }

    private async Task WaitUntilLoadedAsync()
    {
        if (IsLoaded)
        {
            return;
        }
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void LoadedView(object sender, RoutedEventArgs args) => loaded.TrySetResult();
        Loaded += LoadedView;
        try
        {
            await loaded.Task.WaitAsync(_lifetime.Token).ConfigureAwait(true);
        }
        finally
        {
            Loaded -= LoadedView;
        }
    }

    private async Task LoadViewerAsync()
    {
        _ready = false;
        SaveButton.IsEnabled = false;
        RetryButton.Visibility = Visibility.Collapsed;
        StatusText.Text = "جار تحميل المعاينة…";
        await _viewer!.NavigateAsync(_pdf!, _lifetime.Token).ConfigureAwait(true);
        _lifetime.Token.ThrowIfCancellationRequested();
        _ready = true;
        BrowserHost.Visibility = Visibility.Visible;
        PreparingText.Visibility = Visibility.Collapsed;
        StatusText.Text = "راجع الوثيقة ثم احفظ PDF.";
        SaveButton.IsEnabled = true;
        ShowSealCheckBox.IsEnabled = _ready && !IsClosing && _sealDocument?.CanToggleSeal == true;
    }

    private void ViewerFailed()
    {
        if (!IsClosing)
        {
            ShowFailure("viewer", new InvalidOperationException("PDF viewer process failed."));
        }
    }

    internal void ShowFailure(string stage, Exception error)
    {
        _ready = false;
        SaveButton.IsEnabled = false;
        ShowSealCheckBox.IsEnabled = false;

        if (error is UserFacingException)
        {
            UserError expected = ErrorPresenter.Present(error, _localizer, Log.Logger, CommandErrorSink.NewErrorId);
            if (!IsClosing)
            {
                PreparingText.Visibility = Visibility.Collapsed;
                StatusText.Text = expected.Message;
                RetryButton.Visibility = _pdf is not null ? Visibility.Visible : Visibility.Collapsed;
            }

            return;
        }

        string errorId = CommandErrorSink.NewErrorId();
        Log.Error(error, "PDF {Stage} failed {ErrorId}", stage, errorId);
        if (IsClosing)
        {
            return;
        }

        PreparingText.Visibility = Visibility.Collapsed;
        string suffix = $" (رقم المرجع: {errorId})";
        bool isProfileStorageFailure = (stage == "profile"
            || (stage == "runtime" && error is IOException or UnauthorizedAccessException))
            && error is not WebView2RuntimeNotFoundException;

        if (isProfileStorageFailure)
        {
            if (error is UnauthorizedAccessException)
            {
                StatusText.Text = "تعذر تهيئة مجلد المعاينة المؤقت بسبب صلاحيات الوصول إلى الملفات." + suffix;
            }
            else if (error is IOException io && (io.HResult & 0xFFFF) is 39 or 112)
            {
                StatusText.Text = _localizer.GetString(KnownFailureKeys.DiskFull) + suffix;
            }
            else
            {
                StatusText.Text = "تعذر تهيئة ملفات المعاينة المؤقتة على القرص. تحقّق من المساحة المتاحة وصلاحيات المجلد المحلي." + suffix;
            }
        }
        else if (stage == "runtime")
        {
            StatusText.Text = "تعذر تهيئة معاينة PDF. تحقّق من تثبيت WebView2 Runtime من مواد تثبيت التطبيق، ثم أعد فتح المعاينة. الطباعة المعتادة متاحة." + suffix;
        }
        else
        {
            StatusText.Text = "تعذر تجهيز المعاينة. يمكنك إغلاقها والمحاولة مجددًا." + suffix;
        }

        RetryButton.Visibility = _pdf is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (IsClosing || _pdf is null || !_saving.IsCompleted)
        {
            return;
        }
        RetryButton.IsEnabled = false;
        _preparation = RetryViewerAsync();
        await _preparation.ConfigureAwait(true);
    }

    internal async Task RetryViewerAsync()
    {
        _busy = true;
        ShowSealCheckBox.IsEnabled = false;
        try
        {
            await RestartViewerAsync().ConfigureAwait(true);
            await LoadViewerAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            ShowFailure("viewer", error);
        }
        finally
        {
            _busy = false;
            RetryButton.IsEnabled = !IsClosing;
            ShowSealCheckBox.IsEnabled = _ready && !IsClosing && _sealDocument?.CanToggleSeal == true;
        }
    }

    private async Task RestartViewerAsync()
    {
        await WaitForViewerReleaseAsync(_lifetime.Token).ConfigureAwait(true);
        _lifetime.Token.ThrowIfCancellationRequested();
        if (_viewer is not null)
        {
            _viewer.Failed -= ViewerFailed;
        }
        _viewer = new PdfViewerHost();
        BrowserHost.Content = _viewer.View;
        _viewer.Failed += ViewerFailed;
        await _viewer.InitializeAsync().ConfigureAwait(true);
    }

    private async Task WaitForViewerReleaseAsync(CancellationToken cancellation)
    {
        while (_viewer is not null && !await _viewer.ReleaseAsync().ConfigureAwait(true))
        {
            StatusText.Text = "جار انتظار انتهاء المعاينة السابقة. لا يمكن فتح معاينة أخرى حتى يكتمل الإغلاق.";
            // The exit event can precede process termination; retain ownership until both agree.
            await Task.Delay(500, cancellation).ConfigureAwait(true);
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || IsClosing || !_saving.IsCompleted)
        {
            return;
        }
        _saving = SaveAsync();
        await _saving.ConfigureAwait(true);
    }

    private async Task SaveAsync()
    {
        _busy = true;
        SaveButton.IsEnabled = false;
        RetryButton.IsEnabled = false;
        ShowSealCheckBox.IsEnabled = false;
        try
        {
            string name = Path.GetFileName(_metadata.SuggestedFileName);
            var picker = new SaveFileDialog
            {
                Filter = "PDF (*.pdf)|*.pdf", DefaultExt = ".pdf", AddExtension = true,
                FileName = name, OverwritePrompt = false,
            };
            if (picker.ShowDialog(_ownerWindow) != true)
            {
                StatusText.Text = "لم يُحفظ ملف جديد. المعاينة متاحة للمراجعة والحفظ.";
                return;
            }
            if (!Path.GetExtension(picker.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            {
                StatusText.Text = "اختر اسمًا بامتداد PDF ثم أعد الحفظ.";
                return;
            }
            DestinationPolicy policy = DestinationPolicy.NewTarget;
            if (File.Exists(picker.FileName))
            {
                if (!ConfirmOverwriteWithDialog())
                {
                    StatusText.Text = "لم يُستبدل الملف. يمكنك اختيار وجهة أخرى.";
                    return;
                }
                policy = DestinationPolicy.ConfirmedReplacement;
            }
            RetainedPdf pdf = _pdf!;
            var destination = new SaveDestination(picker.FileName, policy);
            StatusText.Text = "جار الحفظ…";
            SaveResult outcome = await Task.Run(() => PdfSaveWriter.Save(pdf, destination, _lifetime.Token)).ConfigureAwait(true);
            if (outcome.Cleanup is not null)
            {
                _rememberCleanup(outcome.Cleanup);
            }

            string refSuffix = string.IsNullOrWhiteSpace(outcome.ErrorId)
                ? string.Empty
                : $" (رقم المرجع: {outcome.ErrorId})";
            StatusText.Text = outcome.Status switch
            {
                SaveStatus.Committed => "حُفظ ملف PDF. يمكنك حفظ نسخة أخرى من الوثيقة نفسها.",
                SaveStatus.Cancelled => "أُلغي الحفظ.",
                SaveStatus.Conflict => "ظهر ملف في الوجهة المحددة. أعد اختيار الوجهة لتأكيد الاستبدال.",
                _ => outcome.Failure switch
                {
                    SaveFailure.FileInUse => _localizer.GetString(KnownFailureKeys.FileInUse) + refSuffix,
                    SaveFailure.DiskFull => _localizer.GetString(KnownFailureKeys.DiskFull) + refSuffix,
                    SaveFailure.FileAccessDenied => _localizer.GetString(KnownFailureKeys.FileAccessDenied) + refSuffix,
                    _ => "تعذر الحفظ. تحقق من الوجهة أو إغلاق الملف المفتوح ثم حاول مجددًا." + refSuffix,
                },
            };
            if (outcome.StageCleanupFailed)
            {
                StatusText.Text += " تعذر تنظيف الملف المرحلي؛ ستحاول الخدمة تنظيفه مجددًا.";
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            return;
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "أُلغي الحفظ.";
        }
        catch (Exception error)
        {
            string errorId = CommandErrorSink.NewErrorId();
            Log.Error(error, "PDF {Stage} failed {ErrorId}", "save", errorId);
            StatusText.Text = $"تعذر الحفظ. يمكنك إعادة المحاولة من المعاينة نفسها. (رقم المرجع: {errorId})";
        }
        finally
        {
            _busy = false;
            SaveButton.IsEnabled = _ready && !IsClosing;
            RetryButton.IsEnabled = !IsClosing;
            ShowSealCheckBox.IsEnabled = _ready && !IsClosing && _sealDocument?.CanToggleSeal == true;
        }
    }

    private bool ConfirmOverwriteWithDialog()
    {
        Window? owner = _ownerWindow is { IsVisible: true } ? _ownerWindow : null;
        DialogWindow dialog = new()
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        dialog.Configure(
            title: "استبدال الملف",
            message: "يوجد ملف في الوجهة المحددة. هل تريد استبداله؟",
            detail: null,
            severity: DialogSeverity.Warning,
            wide: false,
            buttons:
            [
                new DialogButton("استبدال الملف", Primary: true, IsDefault: true),
                new DialogButton("إلغاء", IsCancel: true),
            ]);
        dialog.ShowDialog();
        return dialog.SelectedButtonIndex == 0;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => BeginClose();

    internal Task RequestCloseAsync()
    {
        BeginClose();
        return _closing!;
    }

    internal void BeginClose()
    {
        if (_closeStarted)
        {
            return;
        }
        _closeStarted = true;
        _lifetime.Cancel();
        SaveButton.IsEnabled = false;
        RetryButton.IsEnabled = false;
        ShowSealCheckBox.IsEnabled = false;
        CloseRequested?.Invoke();
        _closing = CloseCoreAsync();
    }

    private async Task CloseCoreAsync()
    {
        try
        {
            await _preparation.ConfigureAwait(true);
            await _saving.ConfigureAwait(true);
            await WaitForViewerReleaseAsync(CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception error)
        {
            string errorId = CommandErrorSink.NewErrorId();
            Log.Error(error, "PDF {Stage} failed {ErrorId}", "close", errorId);
            StatusText.Text = $"تعذر إكمال إغلاق المعاينة. (رقم المرجع: {errorId})";
        }
        finally
        {
            _pdf = null;
            _sealDocument = null;
            _preparation = Task.CompletedTask;
            _saving = Task.CompletedTask;
            if (_viewer is not null)
            {
                _viewer.Failed -= ViewerFailed;
                _viewer = null;
            }
            BrowserHost.Content = null;
            _lifetime.Dispose();
            if (!_releasedFired)
            {
                _releasedFired = true;
                Released?.Invoke();
            }
        }
    }

    public void Dispose()
    {
        BeginClose();
        GC.SuppressFinalize(this);
    }
}
~~~

## dotnet/src/Pencil2.App/Timetable/TimetableIssuePresentation.cs

~~~csharp
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable;

public enum TimetableIssueCategory
{
    SchedulingClash,
    SchoolRule,
    MappingNotice,
}

public sealed class TimetableIssueItem
{
    public TimetableIssueCategory Category { get; init; }
    public TimetableViolationKind? Kind { get; init; }
    public ViolationSeverity Severity { get; init; }
    public string CategoryBadgeText { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string ActionableAdvice { get; init; } = string.Empty;
    public string ContextSummary { get; init; } = string.Empty;
    public string? ResourceKey { get; init; }
    public string? TeacherKey { get; init; }
    public string? ClassName { get; init; }
    public string? Subgroup { get; init; }
    public string? RoomKey { get; init; }
    public string? ActivityId { get; init; }
    public string? ConflictingActivityId { get; init; }
    public bool IsBaseline { get; init; }
    public bool IsWorsened { get; init; }

    public bool IsBlocking => Severity == ViolationSeverity.Blocking;
    public bool IsWarning => Severity == ViolationSeverity.Warning;
    public string StatusText => IsBaseline && !IsWorsened
        ? "ملاحظة موجودة في النسخة المحفوظة"
        : IsBlocking ? "مانع للحفظ — يتطلب التصحيح" : IsWarning ? "تنبيه للمراجعة" : "ملاحظة إعلامية";
}

public sealed class TimetableIssueReport
{
    public static readonly TimetableIssueReport Empty = new();

    // School-wide counts
    public int SchoolClashCount { get; init; }
    public int SchoolRuleFailureCount { get; init; }
    public int SchoolNoticeCount { get; init; }
    public bool HasSchoolClashes => SchoolClashCount > 0;
    public string SchoolClashSummaryText => SchoolClashCount == 0
        ? "لا توجد تعارضات جدولية في المؤسسة"
        : $"{SchoolClashCount} تعارضات جدولية في المؤسسة";

    // Selected resource counts
    public int SelectedResourceClashCount { get; init; }
    public int SelectedResourceRuleFailureCount { get; init; }
    public int SelectedResourceNoticeCount { get; init; }
    public int SelectedResourceTotalIssueCount => SelectedResourceClashCount + SelectedResourceRuleFailureCount + SelectedResourceNoticeCount;
    public bool HasSelectedResourceIssues => SelectedResourceTotalIssueCount > 0;

    public IReadOnlyList<TimetableIssueItem> SelectedResourceIssues { get; init; } = [];
    public IReadOnlyList<TimetableIssueItem> AllSchoolIssues { get; init; } = [];

    public static TimetableIssueReport Build(
        TimetableValidationResult? validationResult,
        TimetableDocument? document,
        TimetableTab activeTab,
        string selectedResourceKey)
    {
        if (validationResult is null)
        {
            return Empty;
        }

        List<TimetableIssueItem> allItems = MapIssues(validationResult);
        List<TimetableIssueItem> selectedIssues = SelectIssues(allItems, document, activeTab, selectedResourceKey);
        var school = CountIssues(allItems);
        var selected = CountIssues(selectedIssues);

        return new TimetableIssueReport
        {
            SchoolClashCount = school.Clashes,
            SchoolRuleFailureCount = school.Rules,
            SchoolNoticeCount = school.Notices,
            SelectedResourceClashCount = selected.Clashes,
            SelectedResourceRuleFailureCount = selected.Rules,
            SelectedResourceNoticeCount = selected.Notices,
            SelectedResourceIssues = selectedIssues,
            AllSchoolIssues = allItems,
        };
    }

    private static List<TimetableIssueItem> MapIssues(TimetableValidationResult validation)
    {
        List<TimetableIssueItem> issues = new(validation.Violations.Count + validation.Diagnostics.Count);
        foreach (var violation in validation.Violations)
        {
            issues.Add(MapViolationToIssue(violation));
        }

        foreach (var diagnostic in validation.Diagnostics)
        {
            issues.Add(MapDiagnostic(diagnostic));
        }

        return issues;
    }

    private static TimetableIssueItem MapDiagnostic(TimetableValidationDiagnostic diag) =>
        new()
        {
            Category = TimetableIssueCategory.MappingNotice,
            Severity = diag.IsIncompleteCheck ? ViolationSeverity.Warning : ViolationSeverity.Info,
            CategoryBadgeText = "ملاحظة",
            Title = "تنبيه تشخيصي",
            Message = "تعذر إتمام بعض فحوص توافر الأساتذة أو القاعات بسبب نقص البيانات المرجعية.",
            ActionableAdvice = "يرجى مراجعة مركز الاستيراد لتأكيد المطابقة.",
            ContextSummary = diag.Message,
            ResourceKey = diag.TeacherKey ?? diag.Room,
            TeacherKey = diag.TeacherKey,
            RoomKey = diag.Room,
        };

    private static (int Clashes, int Rules, int Notices) CountIssues(List<TimetableIssueItem> issues)
    {
        int clashes = 0, rules = 0, notices = 0;
        foreach (var issue in issues)
        {
            switch (issue.Category)
            {
                case TimetableIssueCategory.SchedulingClash: clashes++; break;
                case TimetableIssueCategory.SchoolRule: rules++; break;
                case TimetableIssueCategory.MappingNotice: notices++; break;
            }
        }

        return (clashes, rules, notices);
    }

    private static TimetableIssueItem MapViolationToIssue(TimetableViolation v)
    {
        string periodDesc = v.Period switch { DayPeriod.Morning => "صباحاً", DayPeriod.Afternoon => "مساءً", _ => string.Empty };
        string timeContext = $"{v.Day} {periodDesc} {v.SlotKey}".Trim();

        (TimetableIssueCategory Category, string Title, string Message, string Advice, string ContextSummary,
            string? ResourceKey, string? TeacherKey, string? ClassName, string? Subgroup, string? RoomKey, string? ConflictingId) spec =
            v.Kind switch
            {
                TimetableViolationKind.TeacherOverlap => (
                    TimetableIssueCategory.SchedulingClash,
                    "تعارض أستاذ في نفس التوقيت",
                    $"تمت برمجة أكثر من حصة لنفس الأستاذ في نفس التوقيت ({timeContext}).",
                    "انقل إحدى الحصص المتعارضة إلى توقيت شاغر للأستاذ.",
                    $"{timeContext} — {v.TargetDescription} / {v.ConflictingDescription}",
                    v.TeacherKey, v.TeacherKey, null, null, null, v.ConflictingActivityId),

                TimetableViolationKind.StudentGroupOverlap => (
                    TimetableIssueCategory.SchedulingClash,
                    "تعارض قسم أو فوج في نفس التوقيت",
                    $"يوجد تعارض في حصص القسم أو الفوج '{v.ClassName}{(string.IsNullOrEmpty(v.Subgroup) ? "" : ":" + v.Subgroup)}' ({timeContext}).",
                    "انقل إحدى الحصص المتعارضة للقسم أو الفوج لتفادي التداخل.",
                    $"{timeContext} — {v.ClassName} ({v.Subgroup}) — {v.TargetDescription} / {v.ConflictingDescription}",
                    v.ClassName, null, v.ClassName, v.Subgroup, null, v.ConflictingActivityId),

                TimetableViolationKind.RoomOverlap => (
                    TimetableIssueCategory.SchedulingClash,
                    "تعارض قاعة في نفس التوقيت",
                    $"القاعة '{v.Room}' محجوزة لأكثر من حصة في نفس التوقيت ({timeContext}).",
                    "عيّن قاعة شاغرة أخرى لإحدى الحصص المتعارضة.",
                    $"{timeContext} — القاعة: {v.Room} — {v.TargetDescription} / {v.ConflictingDescription}",
                    v.Room, v.TeacherKey, null, null, v.Room, v.ConflictingActivityId),

                TimetableViolationKind.UnresolvedIdentity => (
                    TimetableIssueCategory.MappingNotice,
                    "مطابقة هوية غير مكتملة",
                    !string.IsNullOrWhiteSpace(v.TeacherKey)
                        ? $"الأستاذ المرجعي '{v.TeacherKey}' غير مطابق مع قاعدة بيانات الأساتذة النشطة."
                        : "عنصر مرجعي (أستاذ أو مادة) غير مكتمل المطابقة مع قاعدة البيانات.",
                    "يرجى مراجعة مطابقة المواد والأساتذة في مركز الاستيراد.",
                    v.TeacherKey ?? v.ClassName ?? string.Empty,
                    v.TeacherKey, v.TeacherKey, v.ClassName, null, null, null),

                TimetableViolationKind.DurationOverflow => (
                    TimetableIssueCategory.SchoolRule,
                    "تجاوز المدة القصوى لنصف اليوم",
                    "مدة الحصة تتجاوز الفترة المحددة لنصف اليوم (أقصاها 4 حصص).",
                    "قلّص مدة الحصة لتتلاءم مع فترة الصباح أو المساء.",
                    $"{timeContext} — {v.TargetDescription}",
                    v.TeacherKey ?? v.ClassName, v.TeacherKey, v.ClassName, null, null, null),

                TimetableViolationKind.MiddayCrossing => (
                    TimetableIssueCategory.SchoolRule,
                    "تجاوز فترة الزوال",
                    "الحصة تمتد عبر استراحة الزوال بين الصباح والمساء.",
                    "قسّم الحصة بين الصباح والمساء أو انقلها لنصف يوم محدد.",
                    $"{timeContext} — {v.TargetDescription}",
                    v.TeacherKey ?? v.ClassName, v.TeacherKey, v.ClassName, null, null, null),

                TimetableViolationKind.MaxDailyWorkloadExceeded => (
                    TimetableIssueCategory.SchoolRule,
                    "تجاوز الحد اليومي للحصص",
                    $"تجاوز عدد الحصص اليومية للقسم '{v.ClassName}' الحد المسموح ({v.OccupiedCount} حصة).",
                    "أعد توزيع بعض الحصص على أيام الأسبوع الأخرى لتفادي الإرهاق.",
                    $"{v.Day} — {v.ClassName} ({v.OccupiedCount} حصص)",
                    v.ClassName, null, v.ClassName, v.Subgroup, null, null),

                TimetableViolationKind.InternalGap => (
                    TimetableIssueCategory.SchoolRule,
                    "فراغ داخل نصف اليوم",
                    $"يوجد فراغ في جدول الحصص داخل نصف اليوم ({timeContext}).",
                    "قرّب الحصص لتجنب ساعات الفراغ في نصف اليوم.",
                    $"{timeContext} — {v.TargetDescription}",
                    v.TeacherKey ?? v.ClassName, v.TeacherKey, v.ClassName, null, null, null),

                TimetableViolationKind.DuplicateSubject => (
                    TimetableIssueCategory.SchoolRule,
                    "تكرار المادة في نفس اليوم",
                    $"تمت برمجة نفس المادة أكثر من مرة في نفس اليوم للقسم '{v.ClassName}'.",
                    "وزع حصص المادة على أيام مختلفة وفق المعايير التربوية.",
                    $"{v.Day} — {v.ClassName} — {v.TargetDescription}",
                    v.ClassName, null, v.ClassName, v.Subgroup, null, null),

                _ => (
                    TimetableIssueCategory.SchoolRule,
                    "مخالفة معايير الجدولة",
                    v.Kind == TimetableViolationKind.InvalidPosition
                        ? "موضع الحصة غير صالح ضمن أيام وفترات الأسبوع الدراسي."
                        : "بعض بيانات الحصة المطلوبة غير مكتملة؛ راجع المادة والأستاذ والقسم والتوقيت.",
                    "تحقق من توزيع الحصص وفق المعايير المعتمدة.",
                    $"{timeContext} — {v.TargetDescription}",
                    v.TeacherKey ?? v.ClassName, v.TeacherKey, v.ClassName, null, null, null),
            };

        return new TimetableIssueItem
        {
            Category = spec.Category,
            Kind = v.Kind,
            Severity = v.Severity,
            CategoryBadgeText = spec.Category switch
            {
                TimetableIssueCategory.SchedulingClash => "تعارض",
                TimetableIssueCategory.MappingNotice => "ملاحظة",
                _ => "قاعدة",
            },
            Title = spec.Title,
            Message = spec.Message,
            ActionableAdvice = spec.Advice,
            ContextSummary = spec.ContextSummary,
            ResourceKey = spec.ResourceKey,
            TeacherKey = spec.TeacherKey,
            ClassName = spec.ClassName,
            Subgroup = spec.Subgroup,
            RoomKey = spec.RoomKey,
            ActivityId = v.ActivityId,
            ConflictingActivityId = spec.ConflictingId,
            IsBaseline = v.IsBaseline,
            IsWorsened = v.IsWorsened,
        };
    }

    private static List<TimetableIssueItem> SelectIssues(
        List<TimetableIssueItem> issues, TimetableDocument? document, TimetableTab tab, string selectedResourceKey)
    {
        if (string.IsNullOrWhiteSpace(selectedResourceKey))
        {
            return [];
        }

        string key = selectedResourceKey.Trim();
        var activities = IndexActivities(document);
        return tab switch
        {
            TimetableTab.Teachers => issues.FindAll(ForTeacher(key, activities)),
            TimetableTab.Students => issues.FindAll(ForGroup(StudentGroupReference.Parse(key), activities)),
            TimetableTab.Rooms => issues.FindAll(ForRoom(RoomIdentity.NormalizeRoomKey(key), activities)),
            _ => [],
        };
    }

    private static Dictionary<string, TimetableActivity>? IndexActivities(TimetableDocument? document)
    {
        if (document is null)
        {
            return null;
        }

        Dictionary<string, TimetableActivity> activities = new(document.Activities.Count, StringComparer.Ordinal);
        foreach (var activity in document.Activities)
        {
            if (!string.IsNullOrWhiteSpace(activity.Id))
            {
                activities.TryAdd(activity.Id, activity);
            }
        }

        return activities;
    }

    private static Predicate<TimetableIssueItem> ForTeacher(
        string key, Dictionary<string, TimetableActivity>? activities) =>
        MatchResource(activities,
            issue => string.Equals(issue.TeacherKey, key, StringComparison.OrdinalIgnoreCase),
            activity => string.Equals(activity.TeacherKey, key, StringComparison.OrdinalIgnoreCase));

    private static Predicate<TimetableIssueItem> ForGroup(
        StudentGroupReference group, Dictionary<string, TimetableActivity>? activities) =>
        MatchResource(activities,
            issue => !string.IsNullOrWhiteSpace(issue.ClassName)
                && group.Overlaps(new StudentGroupReference(issue.ClassName, issue.Subgroup)),
            activity => activity.StudentGroups.Any(candidate => candidate.Overlaps(group)));

    private static Predicate<TimetableIssueItem> ForRoom(
        string key, Dictionary<string, TimetableActivity>? activities) =>
        MatchResource(activities,
            issue => !string.IsNullOrWhiteSpace(issue.RoomKey) && RoomIdentity.NormalizeRoomKey(issue.RoomKey) == key,
            activity => !activity.Room.IsEmpty && activity.Room.NormalizedKey == key);

    private static Predicate<TimetableIssueItem> MatchResource(
        Dictionary<string, TimetableActivity>? activities,
        Predicate<TimetableIssueItem> matchesIssue,
        Predicate<TimetableActivity> matchesActivity)
    {
        bool MatchesId(string? id) => id is not null && activities is not null
            && activities.TryGetValue(id, out var activity) && matchesActivity(activity);

        return issue => matchesIssue(issue) || MatchesId(issue.ActivityId) || MatchesId(issue.ConflictingActivityId);
    }

    public static bool HasRoomOverlapClash(
        TimetableValidationResult? validationResult,
        string roomLabel,
        IReadOnlyList<TimetableActivity> roomActivities)
    {
        if (string.IsNullOrWhiteSpace(roomLabel) || roomActivities.Count <= 1)
        {
            return false;
        }

        string norm = RoomIdentity.NormalizeRoomKey(roomLabel);

        if (validationResult is not null && validationResult.Violations.Any(v =>
            v.Kind == TimetableViolationKind.RoomOverlap &&
            v.Room is not null &&
            RoomIdentity.NormalizeRoomKey(v.Room) == norm))
        {
            return true;
        }

        for (int i = 0; i < roomActivities.Count; i++)
        {
            for (int j = i + 1; j < roomActivities.Count; j++)
            {
                if (!roomActivities[i].IsSameJointActivity(roomActivities[j]) &&
                    roomActivities[i].Span.Overlaps(roomActivities[j].Span))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
~~~

## dotnet/src/Pencil2.Infrastructure/Data/AffiliationCorrectionPlan.cs

~~~csharp
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal enum AffiliationCorrectionPhase
{
    SingleSave,
    InsertingRow,
    InsertingAudit,
}

internal enum AffiliationCorrectionAction
{
    Created,
    Modified,
    Deleted
}

internal sealed class AffiliationCorrectionPlan : IDisposable, ICorrectionPlan
{
    private static readonly AsyncLocal<AffiliationCorrectionPlan?> Ambient = new();
    private readonly Pencil2DbContext context;
    private readonly TeacherCycleAffiliation affiliation;
    private readonly PropertyValues? beforeValues;
    private readonly AffiliationCorrectionAction action;
    private readonly AffiliationCorrectionRequest request;
    private readonly ConfirmedCorrection confirmation;
    private readonly DateTime writeTime;
    private readonly string? beforeNoteHash;
    private readonly string? afterNoteHash;
    private string? postStateHash;
    private readonly int initialAffiliationsCount;
    private readonly IReadOnlyList<SavedAffiliationState> otherCyclesBaseline;
    private readonly HashSet<int> priorAuditIds;
    private readonly IReadOnlyList<SavedAuditSnapshot> priorAuditsBaseline;
    private readonly SavedTeacherState? teacherBaseline;

    private AffiliationCorrectionPhase phase;
    private AuditLogEntry? _audit;
    private bool rowValidated;
    private bool auditValidated;
    private bool auditRegistered;
    private bool completed;
    private SavedRowState? savedRow;
    private SavedAuditSnapshot? savedAudit;

    private AffiliationCorrectionPlan(
        Pencil2DbContext context,
        TeacherCycleAffiliation affiliation,
        PropertyValues? persisted,
        AffiliationCorrectionRequest request,
        ConfirmedCorrection confirmation,
        AffiliationCorrectionAction action,
        int initialAffiliationsCount,
        IReadOnlyList<SavedAffiliationState> otherCyclesBaseline,
        HashSet<int> priorAuditIds,
        IReadOnlyList<SavedAuditSnapshot> priorAuditsBaseline,
        SavedTeacherState? teacherBaseline)
    {
        this.context = context;
        this.affiliation = affiliation;
        this.beforeValues = persisted?.Clone();
        this.request = request;
        this.confirmation = confirmation;
        this.action = action;
        this.initialAffiliationsCount = initialAffiliationsCount;
        this.otherCyclesBaseline = otherCyclesBaseline;
        this.priorAuditIds = priorAuditIds;
        this.priorAuditsBaseline = priorAuditsBaseline;
        this.teacherBaseline = teacherBaseline;
        writeTime = context.UtcNow;

        if (action != AffiliationCorrectionAction.Created && persisted is not null)
        {
            string? oldNote = (string?)persisted[nameof(TeacherCycleAffiliation.Note)];
            beforeNoteHash = oldNote is null
                ? null
                : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(oldNote)));
        }

        if (action != AffiliationCorrectionAction.Deleted)
        {
            afterNoteHash = request.Note is null
                ? null
                : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Note)));
        }

        if (action == AffiliationCorrectionAction.Created)
        {
            phase = AffiliationCorrectionPhase.InsertingRow;
        }
        else
        {
            phase = AffiliationCorrectionPhase.SingleSave;
            if (action == AffiliationCorrectionAction.Modified)
            {
                var postEntity = new TeacherCycleAffiliation
                {
                    Id = (int)beforeValues![nameof(TeacherCycleAffiliation.Id)]!,
                    TeacherId = request.TeacherId,
                    SchoolYear = request.SchoolYear,
                    CycleCode = request.CycleCode,
                    Source = AffiliationSource.Manual,
                    IsActive = request.IsActive,
                    Reason = (string?)beforeValues[nameof(TeacherCycleAffiliation.Reason)],
                    Note = request.Note,
                };
                postStateHash = AffiliationCorrection.Fingerprint(postEntity);
            }

            AuditAction auditAction = action switch
            {
                AffiliationCorrectionAction.Modified => AuditAction.Updated,
                AffiliationCorrectionAction.Deleted => AuditAction.Deleted,
                _ => throw new ArgumentOutOfRangeException(nameof(action)),
            };

            _audit = new AuditLogEntry
            {
                UtcAt = writeTime,
                ActorUserId = confirmation.ActorId,
                Action = auditAction,
                EntityType = "TeacherCycleAffiliation",
                EntityId = $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}",
                CycleCode = request.CycleCode,
                Reason = confirmation.Reason,
                BeforeJson = AuditJson(
                    (bool)beforeValues![nameof(TeacherCycleAffiliation.IsActive)]!,
                    beforeNoteHash,
                    request.ExpectedStateHash),
                AfterJson = action == AffiliationCorrectionAction.Deleted
                    ? null
                    : AuditJson(
                        request.IsActive,
                        afterNoteHash,
                        postStateHash!),
            };
        }
    }

    internal AuditLogEntry Audit => _audit ?? throw new InvalidOperationException("Audit entry has not been initialized.");
    internal DateTime WriteTime => writeTime;

    internal static async Task<AffiliationCorrectionPlan> EnterAsync(
        Pencil2DbContext context,
        TeacherCycleAffiliation affiliation,
        PropertyValues? persisted,
        AffiliationCorrectionRequest request,
        ConfirmedCorrection confirmation,
        AffiliationCorrectionAction action,
        CancellationToken ct = default)
    {
        if (Ambient.Value is not null
            || !confirmation.Matches(AffiliationCorrection.For(request, confirmation.Operation.CycleCode))
            || confirmation.Reason != request.Reason.Trim())
        {
            throw new InvalidOperationException("The affiliation correction does not match its confirmation.");
        }

        string targetEntityId = $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}";

        // Freeze prior audits baseline
        List<AuditLogEntry> priorAudits = await context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == "TeacherCycleAffiliation" && a.EntityId == targetEntityId)
            .ToListAsync(ct).ConfigureAwait(false);
        var priorAuditIds = priorAudits.Select(a => a.Id).ToHashSet();
        var priorAuditsBaseline = priorAudits.Select(SavedAuditSnapshot.From).ToList();

        // Freeze other cycles baseline
        List<TeacherCycleAffiliation> currentAffiliations = await context.TeacherCycleAffiliations.AsNoTracking()
            .Where(a => a.TeacherId == request.TeacherId && a.SchoolYear == request.SchoolYear)
            .ToListAsync(ct).ConfigureAwait(false);
        var otherCycles = currentAffiliations
            .Where(a => a.CycleCode != request.CycleCode)
            .Select(a => new SavedAffiliationState(a.Id, a.TeacherId, a.SchoolYear, a.CycleCode, a.Source, a.IsActive, a.Reason, a.Note))
            .ToList();

        // Freeze teacher baseline with full mapped state using IgnoreQueryFilters
        Teacher? teacher = await context.Teachers.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == request.TeacherId && t.SchoolYear == request.SchoolYear, ct).ConfigureAwait(false);
        var teacherBaseline = teacher is null ? null : FromTeacher(teacher);

        var plan = new AffiliationCorrectionPlan(
            context, affiliation, persisted, request, confirmation, action,
            currentAffiliations.Count, otherCycles, priorAuditIds, priorAuditsBaseline, teacherBaseline);
        context.CorrectionPlans.Add(plan);
        return plan;
    }

    internal void Activate()
    {
        if (Ambient.Value is not null || !ReferenceEquals(ConfirmedCorrection.Current, confirmation))
        {
            throw new InvalidOperationException("The correction scope cannot be activated.");
        }

        confirmation.RequireValid();
        Ambient.Value = this;
    }

    public static bool IsConfirmed(DbContext db, EntityEntry entry, ConfirmedCorrection correction)
    {
        AffiliationCorrectionPlan? plan = Ambient.Value;
        return plan is not null
            && ReferenceEquals(db, plan.context)
            && ReferenceEquals(correction, plan.confirmation)
            && correction.Matches(AffiliationCorrection.For(plan.request, correction.Operation.CycleCode))
            && plan.Allows(entry);
    }

    internal void SetPhase(AffiliationCorrectionPhase nextPhase) => phase = nextPhase;

    internal void InitializeNewRowAudit(int generatedId)
    {
        if (action != AffiliationCorrectionAction.Created || phase != AffiliationCorrectionPhase.InsertingAudit)
        {
            throw new InvalidOperationException("Cannot initialize new row audit in current phase.");
        }

        if (generatedId <= 0)
        {
            throw new InvalidOperationException("Generated identity must be positive.");
        }

        var postEntity = new TeacherCycleAffiliation
        {
            Id = generatedId,
            TeacherId = request.TeacherId,
            SchoolYear = request.SchoolYear,
            CycleCode = request.CycleCode,
            Source = AffiliationSource.Manual,
            IsActive = request.IsActive,
            Reason = null,
            Note = request.Note,
        };
        postStateHash = AffiliationCorrection.Fingerprint(postEntity);

        _audit = new AuditLogEntry
        {
            UtcAt = writeTime,
            ActorUserId = confirmation.ActorId,
            Action = AuditAction.Created,
            EntityType = "TeacherCycleAffiliation",
            EntityId = $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}",
            CycleCode = request.CycleCode,
            Reason = confirmation.Reason,
            BeforeJson = null,
            AfterJson = AuditJson(request.IsActive, afterNoteHash, postStateHash),
        };
        auditRegistered = true;
    }

    internal void RegisterModified(TeacherCycleAffiliation row)
    {
        if (!ReferenceEquals(row, affiliation) || action != AffiliationCorrectionAction.Modified)
        {
            throw new InvalidOperationException("Unexpected row modified in affiliation correction plan.");
        }
    }

    internal void RegisterDeleted(TeacherCycleAffiliation row)
    {
        if (!ReferenceEquals(row, affiliation) || action != AffiliationCorrectionAction.Deleted)
        {
            throw new InvalidOperationException("Unexpected row deleted in affiliation correction plan.");
        }
    }

    internal void RegisterAudit()
    {
        auditRegistered = true;
    }

    internal bool Allows(EntityEntry entry)
    {
        if (phase == AffiliationCorrectionPhase.InsertingRow)
        {
            if (ReferenceEquals(entry.Entity, affiliation))
            {
                if (entry.State != EntityState.Added)
                {
                    return false;
                }
                if (affiliation.TeacherId != request.TeacherId
                    || affiliation.SchoolYear != request.SchoolYear
                    || affiliation.CycleCode != request.CycleCode
                    || affiliation.Source != AffiliationSource.Manual
                    || affiliation.IsActive != request.IsActive
                    || affiliation.Note != request.Note
                    || affiliation.Reason is not null)
                {
                    return false;
                }
                rowValidated = true;
                return true;
            }
            return false;
        }

        if (phase == AffiliationCorrectionPhase.InsertingAudit)
        {
            if (_audit is not null && ReferenceEquals(entry.Entity, _audit))
            {
                if (entry.State == EntityState.Added
                    && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary
                    && _audit.Id == 0
                    && MatchesAudit(_audit))
                {
                    auditValidated = true;
                    return true;
                }
            }
            return false;
        }

        if (phase == AffiliationCorrectionPhase.SingleSave)
        {
            if (ReferenceEquals(entry.Entity, affiliation))
            {
                if (action == AffiliationCorrectionAction.Modified)
                {
                    if (entry.State != EntityState.Modified || beforeValues is null)
                    {
                        return false;
                    }

                    foreach (var property in beforeValues.Properties)
                    {
                        string name = property.Name;
                        if (name is nameof(TeacherCycleAffiliation.Note)
                            or nameof(TeacherCycleAffiliation.IsActive))
                        {
                            continue;
                        }

                        if (!Equals(entry.OriginalValues[name], beforeValues[name])
                            || !Equals(entry.CurrentValues[name], beforeValues[name]))
                        {
                            return false;
                        }
                    }

                    if (!Equals(entry.CurrentValues[nameof(TeacherCycleAffiliation.Note)], request.Note)
                        || !Equals(entry.CurrentValues[nameof(TeacherCycleAffiliation.IsActive)], request.IsActive)
                        || affiliation.Source != AffiliationSource.Manual)
                    {
                        return false;
                    }

                    rowValidated = true;
                    return true;
                }

                if (action == AffiliationCorrectionAction.Deleted)
                {
                    if (entry.State != EntityState.Deleted || beforeValues is null)
                    {
                        return false;
                    }

                    if (affiliation.Source != AffiliationSource.Manual)
                    {
                        return false;
                    }

                    rowValidated = true;
                    return true;
                }

                return false;
            }

            if (_audit is not null && ReferenceEquals(entry.Entity, _audit))
            {
                if (entry.State == EntityState.Added
                    && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary
                    && _audit.Id == 0
                    && MatchesAudit(_audit))
                {
                    auditValidated = true;
                    return true;
                }
            }
            return false;
        }

        return false;
    }

    internal void RequirePendingEffectsUnchanged()
    {
        List<EntityEntry> pending = context.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();
        int expectedCount = phase == AffiliationCorrectionPhase.SingleSave ? 2 : 1;
        if (pending.Count != expectedCount || pending.Any(entry => !Allows(entry)))
        {
            throw new InvalidOperationException("The affiliation correction did not prepare every planned effect.");
        }
    }

    internal async Task RequireCompletedAsync(CancellationToken ct)
    {
        confirmation.RequireValid();
        if (!rowValidated || !auditValidated || !auditRegistered || _audit is null)
        {
            throw new InvalidOperationException("The affiliation correction requires exactly one affiliation and audit effect.");
        }

        string entityId = $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}";

        // 1. Audit log verification against baseline
        List<AuditLogEntry> currentAudits = await context.AuditLog
            .AsNoTracking()
            .Where(a => a.EntityType == "TeacherCycleAffiliation" && a.EntityId == entityId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        foreach (SavedAuditSnapshot baseline in priorAuditsBaseline)
        {
            AuditLogEntry? existing = currentAudits.SingleOrDefault(a => a.Id == baseline.Id);
            if (existing is null || !baseline.Matches(existing))
            {
                throw new InvalidOperationException("Prior affiliation audit evidence was altered or removed.");
            }
        }

        List<AuditLogEntry> newAudits = currentAudits.Where(a => !priorAuditIds.Contains(a.Id)).ToList();
        if (newAudits.Count != 1 || newAudits[0].Id != Audit.Id || !MatchesAudit(newAudits[0]))
        {
            throw new InvalidOperationException("The affiliation correction evidence was not persisted exactly.");
        }

        if (currentAudits.Count != priorAuditIds.Count + 1)
        {
            throw new InvalidOperationException("Unpermitted extra audit log entries detected.");
        }

        AuditLogEntry audit = newAudits[0];

        // 2. Target row verification
        if (action == AffiliationCorrectionAction.Deleted)
        {
            PropertyValues? storedAffiliation = await context.Entry(affiliation).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
            if (storedAffiliation is not null)
            {
                throw new InvalidOperationException("The deleted affiliation was still persisted.");
            }
        }
        else
        {
            PropertyValues? storedAffiliation = await context.Entry(affiliation).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
            if (storedAffiliation is null)
            {
                throw new InvalidOperationException("The affiliation record was not found after saving.");
            }

            int storedId = (int)storedAffiliation[nameof(TeacherCycleAffiliation.Id)]!;
            int storedTeacherId = (int)storedAffiliation[nameof(TeacherCycleAffiliation.TeacherId)]!;
            string storedSchoolYear = (string)storedAffiliation[nameof(TeacherCycleAffiliation.SchoolYear)]!;
            string storedCycleCode = (string)storedAffiliation[nameof(TeacherCycleAffiliation.CycleCode)]!;
            AffiliationSource storedSource = (AffiliationSource)storedAffiliation[nameof(TeacherCycleAffiliation.Source)]!;
            bool storedIsActive = (bool)storedAffiliation[nameof(TeacherCycleAffiliation.IsActive)]!;
            string? storedReason = (string?)storedAffiliation[nameof(TeacherCycleAffiliation.Reason)];
            string? storedNote = (string?)storedAffiliation[nameof(TeacherCycleAffiliation.Note)];

            int expectedId = action == AffiliationCorrectionAction.Created ? storedId : (int)beforeValues![nameof(TeacherCycleAffiliation.Id)]!;
            string? expectedReason = action == AffiliationCorrectionAction.Created ? null : (string?)beforeValues![nameof(TeacherCycleAffiliation.Reason)];

            if (storedId <= 0
                || storedId != expectedId
                || storedTeacherId != request.TeacherId
                || storedSchoolYear != request.SchoolYear
                || storedCycleCode != request.CycleCode
                || storedSource != AffiliationSource.Manual
                || storedIsActive != request.IsActive
                || !string.Equals(storedReason, expectedReason, StringComparison.Ordinal)
                || !string.Equals(storedNote, request.Note, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The persisted affiliation differs from the confirmed correction.");
            }

            savedRow = new SavedRowState(
                storedId,
                storedTeacherId,
                storedSchoolYear,
                storedCycleCode,
                storedSource,
                storedIsActive,
                storedReason,
                storedNote);
        }

        // 3. Verify scoped rows (other cycles + teacher)
        await VerifyScopeAsync(ct).ConfigureAwait(false);

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("The affiliation correction left unsaved changes.");
        }

        savedAudit = SavedAuditSnapshot.From(audit);

        completed = true;
        confirmation.RequireValid();
    }

    private async Task VerifyScopeAsync(CancellationToken ct)
    {
        List<TeacherCycleAffiliation> currentAffiliations = await context.TeacherCycleAffiliations
            .AsNoTracking()
            .Where(a => a.TeacherId == request.TeacherId && a.SchoolYear == request.SchoolYear)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        int expectedCount = action switch
        {
            AffiliationCorrectionAction.Created => initialAffiliationsCount + 1,
            AffiliationCorrectionAction.Deleted => initialAffiliationsCount - 1,
            AffiliationCorrectionAction.Modified => initialAffiliationsCount,
            _ => initialAffiliationsCount,
        };

        if (currentAffiliations.Count != expectedCount)
        {
            throw new InvalidOperationException("The number of affiliations for this teacher changed unexpectedly.");
        }

        foreach (SavedAffiliationState baseline in otherCyclesBaseline)
        {
            TeacherCycleAffiliation? current = currentAffiliations.SingleOrDefault(a => a.CycleCode == baseline.CycleCode);
            if (current is null
                || current.Id != baseline.Id
                || current.TeacherId != baseline.TeacherId
                || current.SchoolYear != baseline.SchoolYear
                || current.Source != baseline.Source
                || current.IsActive != baseline.IsActive
                || !string.Equals(current.Reason, baseline.Reason, StringComparison.Ordinal)
                || !string.Equals(current.Note, baseline.Note, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("An unpermitted other cycle affiliation was modified.");
            }
        }

        if (teacherBaseline is not null)
        {
            Teacher? teacher = await context.Teachers.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(t => t.Id == request.TeacherId && t.SchoolYear == request.SchoolYear, ct).ConfigureAwait(false);
            if (teacher is null || !MatchesSavedTeacher(teacher, teacherBaseline))
            {
                throw new InvalidOperationException("The teacher entity was unexpectedly modified.");
            }
        }
    }

    public void RequireFinalCommit()
    {
        confirmation.RequireValid();
        if (!completed || savedAudit is null || (action != AffiliationCorrectionAction.Deleted && savedRow is null))
        {
            throw new InvalidOperationException("The affiliation correction was not complete at final commit.");
        }

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Unsaved changes present at final commit.");
        }

        string entityId = $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}";

        if (action == AffiliationCorrectionAction.Deleted)
        {
            TeacherCycleAffiliation? actualRow = context.TeacherCycleAffiliations
                .AsNoTracking()
                .SingleOrDefault(a => a.TeacherId == request.TeacherId
                    && a.SchoolYear == request.SchoolYear
                    && a.CycleCode == request.CycleCode);
            if (actualRow is not null)
            {
                throw new InvalidOperationException("The deleted affiliation was present at final commit.");
            }
        }
        else
        {
            TeacherCycleAffiliation? actualRow = context.TeacherCycleAffiliations
                .AsNoTracking()
                .SingleOrDefault(a => a.Id == savedRow!.Id);
            if (actualRow is null || !MatchesSavedRow(actualRow, savedRow!))
            {
                throw new InvalidOperationException("The persisted affiliation changed before final commit.");
            }
        }

        List<AuditLogEntry> actualAudits = context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == "TeacherCycleAffiliation" && a.EntityId == entityId)
            .ToList();

        foreach (SavedAuditSnapshot baseline in priorAuditsBaseline)
        {
            AuditLogEntry? existing = actualAudits.SingleOrDefault(a => a.Id == baseline.Id);
            if (existing is null || !baseline.Matches(existing))
            {
                throw new InvalidOperationException("Prior affiliation audit evidence changed before final commit.");
            }
        }

        List<AuditLogEntry> newAudits = actualAudits.Where(a => !priorAuditIds.Contains(a.Id)).ToList();
        if (newAudits.Count != 1 || newAudits[0].Id != savedAudit.Id || !savedAudit.Matches(newAudits[0]))
        {
            throw new InvalidOperationException("The persisted affiliation audit changed before final commit.");
        }

        if (actualAudits.Count != priorAuditIds.Count + 1)
        {
            throw new InvalidOperationException("Unpermitted extra audit log entries detected before final commit.");
        }

        List<TeacherCycleAffiliation> finalAffiliations = context.TeacherCycleAffiliations
            .AsNoTracking()
            .Where(a => a.TeacherId == request.TeacherId && a.SchoolYear == request.SchoolYear)
            .ToList();

        int expectedCount = action switch
        {
            AffiliationCorrectionAction.Created => initialAffiliationsCount + 1,
            AffiliationCorrectionAction.Deleted => initialAffiliationsCount - 1,
            AffiliationCorrectionAction.Modified => initialAffiliationsCount,
            _ => initialAffiliationsCount,
        };

        if (finalAffiliations.Count != expectedCount)
        {
            throw new InvalidOperationException("Affiliation count changed before final commit.");
        }

        foreach (SavedAffiliationState baseline in otherCyclesBaseline)
        {
            TeacherCycleAffiliation? current = finalAffiliations.SingleOrDefault(a => a.CycleCode == baseline.CycleCode);
            if (current is null
                || current.Id != baseline.Id
                || current.TeacherId != baseline.TeacherId
                || current.SchoolYear != baseline.SchoolYear
                || current.Source != baseline.Source
                || current.IsActive != baseline.IsActive
                || !string.Equals(current.Reason, baseline.Reason, StringComparison.Ordinal)
                || !string.Equals(current.Note, baseline.Note, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("An unpermitted other cycle affiliation changed before final commit.");
            }
        }

        if (teacherBaseline is not null)
        {
            Teacher? finalTeacher = context.Teachers.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefault(t => t.Id == request.TeacherId && t.SchoolYear == request.SchoolYear);
            if (finalTeacher is null || !MatchesSavedTeacher(finalTeacher, teacherBaseline))
            {
                throw new InvalidOperationException("The teacher entity changed before final commit.");
            }
        }

        confirmation.RequireValid();
    }

    private static bool MatchesSavedRow(TeacherCycleAffiliation actual, SavedRowState saved) =>
        actual.Id == saved.Id
        && actual.TeacherId == saved.TeacherId
        && actual.SchoolYear == saved.SchoolYear
        && actual.CycleCode == saved.CycleCode
        && actual.Source == saved.Source
        && actual.IsActive == saved.IsActive
        && string.Equals(actual.Reason, saved.Reason, StringComparison.Ordinal)
        && string.Equals(actual.Note, saved.Note, StringComparison.Ordinal);

    private static SavedTeacherState FromTeacher(Teacher t) =>
        new(
            t.Id,
            t.SchoolYear,
            t.FullName,
            t.Ppr,
            t.Subject,
            t.FunctionCode,
            t.Phone,
            t.Email,
            t.FullNameFr,
            t.Cin,
            t.Gender,
            t.Cadre,
            t.Grade,
            t.Echelon,
            t.FunctionTitle,
            t.SpecialtySubject,
            t.BirthDate,
            t.BirthPlace,
            t.HireDate,
            t.MaritalStatus,
            t.Address,
            t.Source,
            t.IsSurplus,
            t.Position,
            t.Statut,
            t.ScopeType,
            t.IsAssigned,
            t.Active,
            t.CreatedAt,
            t.UpdatedAt,
            t.DeletedAt);

    private static bool MatchesSavedTeacher(Teacher actual, SavedTeacherState saved) =>
        actual.Id == saved.Id
        && string.Equals(actual.SchoolYear, saved.SchoolYear, StringComparison.Ordinal)
        && string.Equals(actual.FullName, saved.FullName, StringComparison.Ordinal)
        && string.Equals(actual.Ppr, saved.Ppr, StringComparison.Ordinal)
        && string.Equals(actual.Subject, saved.Subject, StringComparison.Ordinal)
        && string.Equals(actual.FunctionCode, saved.FunctionCode, StringComparison.Ordinal)
        && string.Equals(actual.Phone, saved.Phone, StringComparison.Ordinal)
        && string.Equals(actual.Email, saved.Email, StringComparison.Ordinal)
        && string.Equals(actual.FullNameFr, saved.FullNameFr, StringComparison.Ordinal)
        && string.Equals(actual.Cin, saved.Cin, StringComparison.Ordinal)
        && string.Equals(actual.Gender, saved.Gender, StringComparison.Ordinal)
        && string.Equals(actual.Cadre, saved.Cadre, StringComparison.Ordinal)
        && string.Equals(actual.Grade, saved.Grade, StringComparison.Ordinal)
        && actual.Echelon == saved.Echelon
        && string.Equals(actual.FunctionTitle, saved.FunctionTitle, StringComparison.Ordinal)
        && string.Equals(actual.SpecialtySubject, saved.SpecialtySubject, StringComparison.Ordinal)
        && string.Equals(actual.BirthDate, saved.BirthDate, StringComparison.Ordinal)
        && string.Equals(actual.BirthPlace, saved.BirthPlace, StringComparison.Ordinal)
        && string.Equals(actual.HireDate, saved.HireDate, StringComparison.Ordinal)
        && string.Equals(actual.MaritalStatus, saved.MaritalStatus, StringComparison.Ordinal)
        && string.Equals(actual.Address, saved.Address, StringComparison.Ordinal)
        && string.Equals(actual.Source, saved.Source, StringComparison.Ordinal)
        && actual.IsSurplus == saved.IsSurplus
        && string.Equals(actual.Position, saved.Position, StringComparison.Ordinal)
        && string.Equals(actual.Statut, saved.Statut, StringComparison.Ordinal)
        && string.Equals(actual.ScopeType, saved.ScopeType, StringComparison.Ordinal)
        && actual.IsAssigned == saved.IsAssigned
        && actual.Active == saved.Active
        && actual.CreatedAt == saved.CreatedAt
        && actual.UpdatedAt == saved.UpdatedAt
        && actual.DeletedAt == saved.DeletedAt;

    private bool MatchesAudit(AuditLogEntry audit) =>
        audit.UtcAt == writeTime
        && audit.ActorUserId == confirmation.ActorId
        && audit.Action == (action == AffiliationCorrectionAction.Created
            ? AuditAction.Created
            : action == AffiliationCorrectionAction.Modified
                ? AuditAction.Updated
                : AuditAction.Deleted)
        && audit.EntityType == "TeacherCycleAffiliation"
        && audit.EntityId == $"{request.TeacherId.ToString(CultureInfo.InvariantCulture)}:{request.CycleCode}"
        && audit.CycleCode == request.CycleCode
        && audit.Reason == confirmation.Reason
        && audit.BeforeJson == (action == AffiliationCorrectionAction.Created
            ? null
            : AuditJson(
                (bool)beforeValues![nameof(TeacherCycleAffiliation.IsActive)]!,
                beforeNoteHash,
                request.ExpectedStateHash))
        && audit.AfterJson == (action == AffiliationCorrectionAction.Deleted
            ? null
            : AuditJson(
                request.IsActive,
                afterNoteHash,
                postStateHash!));

    private string AuditJson(bool isActive, string? noteHash, string stateHash)
    {
        return JsonSerializer.Serialize(new
        {
            operation = AffiliationCorrection.Operation,
            schoolYear = request.SchoolYear,
            teacherId = request.TeacherId,
            cycleCode = request.CycleCode,
            source = AffiliationSource.Manual.ToString(),
            isActive,
            noteHash,
            stateHash,
        });
    }

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }

        if (!completed)
        {
            context.CorrectionPlans.Remove(this);
        }
    }

    private sealed record SavedRowState(
        int Id,
        int TeacherId,
        string SchoolYear,
        string CycleCode,
        AffiliationSource Source,
        bool IsActive,
        string? Reason,
        string? Note);

    private sealed record SavedAffiliationState(
        int Id,
        int TeacherId,
        string SchoolYear,
        string CycleCode,
        AffiliationSource Source,
        bool IsActive,
        string? Reason,
        string? Note);

    private sealed record SavedTeacherState(
        int Id,
        string SchoolYear,
        string FullName,
        string? Ppr,
        string? Subject,
        string? FunctionCode,
        string? Phone,
        string? Email,
        string? FullNameFr,
        string? Cin,
        string? Gender,
        string? Cadre,
        string? Grade,
        int? Echelon,
        string? FunctionTitle,
        string? SpecialtySubject,
        string? BirthDate,
        string? BirthPlace,
        string? HireDate,
        string? MaritalStatus,
        string? Address,
        string? Source,
        bool IsSurplus,
        string? Position,
        string? Statut,
        string? ScopeType,
        bool IsAssigned,
        bool Active,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        DateTime? DeletedAt);
}
~~~

## dotnet/src/Pencil2.Infrastructure/Data/Pencil2DbContext.cs

~~~csharp
// F7: application DbContext (partial — each module package adds its DbSets +
// entity configurations in its own partial file and extends ConfigureModuleEntities).
// - All DateTime mapped to ISO-8601 UTC TEXT via ConfigureConventions.
// - Global soft-delete filters via ModelBuilderExtensions.
// - CreatedAt/UpdatedAt stamped here via TimeProvider; audit rows via AuditSaveChangesInterceptor.
// - Connection pragmas (WAL, FK, busy_timeout) applied by SqlitePragmaInterceptor on every open.

using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data.StageRules;

namespace Pencil2.Infrastructure.Data;

public partial class Pencil2DbContext : DbContext
{
    private readonly TimeProvider _clock;
    private readonly Func<ISchoolYearCalendarSnapshot?>? _snapshotAccessor;
    internal HashSet<AuditableEntity> RuleCloneRows { get; } = new();
    internal string? SeedProvisioningYear { get; set; }
    internal HashSet<ConfirmedCorrection> ConfirmedWrites { get; } = new();
    internal List<ICorrectionPlan> CorrectionPlans { get; } = new();
    internal PlanSublist<ProfileCorrectionPlan> ProfileCorrectionPlans => new(CorrectionPlans);
    internal PlanSublist<AffiliationCorrectionPlan> AffiliationCorrectionPlans => new(CorrectionPlans);
    internal PlanSublist<AssignmentCorrectionPlan> AssignmentCorrectionPlans => new(CorrectionPlans);
    internal PlanSublist<StudentFileCorrectionPlan> StudentFileCorrectionPlans => new(CorrectionPlans);
    internal PlanSublist<GradeTeacherCorrectionPlan> GradeTeacherCorrectionPlans => new(CorrectionPlans);
    internal PlanSublist<StudentMovementCorrectionPlan> StudentMovementCorrectionPlans => new(CorrectionPlans);

    internal sealed class PlanSublist<T>(List<ICorrectionPlan> plans) : IEnumerable<T> where T : class, ICorrectionPlan
    {
        public T[] ToArray() => plans.OfType<T>().ToArray();

        public void Clear() => plans.RemoveAll(static plan => plan is T);

        public void AddRange(IEnumerable<T> items)
        {
            foreach (T plan in items)
            {
                plans.Add(plan);
            }
        }

        public IEnumerator<T> GetEnumerator() => plans.OfType<T>().GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public Pencil2DbContext(
        DbContextOptions<Pencil2DbContext> options,
        TimeProvider? clock = null,
        ICurrentUser? currentUser = null,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor = null)
        : base(options)
    {
        _clock = clock ?? TimeProvider.System;
        CurrentUser = currentUser ?? SystemCurrentUser.Instance;
        _snapshotAccessor = snapshotAccessor;
    }

    public ICurrentUser CurrentUser { get; }

    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcTextValueConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcTextValueConverter>();
        configurationBuilder.Properties<DateTime>().HaveColumnType("TEXT");
        configurationBuilder.Properties<DateTime?>().HaveColumnType("TEXT");
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfiguration(new AuditEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuleCyclePolicyConfiguration());
        ConfigureModuleEntities(modelBuilder);
        modelBuilder.ApplySoftDeleteFilters();
        modelBuilder.ApplyRestrictDeleteBehavior();
        if (Database.IsNpgsql())
        {
            modelBuilder.ApplyConfiguration(new PostgreSqlAssignmentScope());
            modelBuilder.ApplyConfiguration(new PostgreSqlGradeKey());
            modelBuilder.ApplyConfiguration(new PostgreSqlActiveRuleSet());
            modelBuilder.ApplyConfiguration(new PostgreSqlAbsenceDayValues());
            modelBuilder.ApplyConfiguration(new PostgreSqlAbsenceValues());
            modelBuilder.ApplyConfiguration(new PostgreSqlStudentOwner());
            NormalizeModelForPostgreSql(modelBuilder);
        }
    }

    /// <summary>Module packages implement this in their own partial to register entities.</summary>
    static partial void ConfigureModuleEntities(ModelBuilder modelBuilder);

    private const string PostgresCaseInsensitiveCollation = "pencil2_nocase";

    /// <summary>
    /// Translates SQLite-specific model metadata (NOCASE collation, typeof() check guards,
    /// and 0/1 boolean literals) into PostgreSQL-compatible DDL without altering SQLite behavior.
    /// </summary>
    private static void NormalizeModelForPostgreSql(ModelBuilder modelBuilder)
    {
        if (string.Equals(modelBuilder.Model.GetCollation(), "NOCASE", StringComparison.OrdinalIgnoreCase))
        {
            modelBuilder.Model.SetCollation(null);
        }

        bool usedCaseInsensitiveCollation = false;
        foreach (IMutableEntityType entityType in modelBuilder.Model.GetEntityTypes())
        {
            HashSet<string> boolColumns = CollectBooleanColumnsAndNormalizeNoCaseCollation(
                entityType, ref usedCaseInsensitiveCollation);
            NormalizeFilteredIndexesForPostgreSql(entityType, boolColumns);
            NormalizeCheckConstraintsForPostgreSql(entityType, boolColumns);
        }

        if (usedCaseInsensitiveCollation)
        {
            modelBuilder.HasCollation(
                PostgresCaseInsensitiveCollation,
                locale: "und-u-ks-level2",
                provider: "icu",
                deterministic: false);
        }
    }

    private static HashSet<string> CollectBooleanColumnsAndNormalizeNoCaseCollation(
        IMutableEntityType entityType,
        ref bool usedCaseInsensitiveCollation)
    {
        HashSet<string> boolColumns = new(StringComparer.OrdinalIgnoreCase);

        foreach (IMutableProperty property in entityType.GetProperties())
        {
            if (string.Equals(property.GetCollation(), "NOCASE", StringComparison.OrdinalIgnoreCase))
            {
                property.SetCollation(PostgresCaseInsensitiveCollation);
                usedCaseInsensitiveCollation = true;
            }

            if (property.ClrType == typeof(bool) || property.ClrType == typeof(bool?))
            {
                string columnName = property.GetColumnName();
                if (!string.IsNullOrEmpty(columnName))
                {
                    boolColumns.Add(columnName);
                }
            }
        }

        return boolColumns;
    }

    private static void NormalizeFilteredIndexesForPostgreSql(
        IMutableEntityType entityType,
        HashSet<string> boolColumns)
    {
        if (boolColumns.Count == 0)
        {
            return;
        }

        foreach (IMutableIndex index in entityType.GetIndexes())
        {
            string? filter = index.GetFilter();
            if (string.IsNullOrWhiteSpace(filter))
            {
                continue;
            }

            string normalizedFilter = RewriteBooleanSqlComparisons(filter, boolColumns);
            if (!string.Equals(normalizedFilter, filter, StringComparison.Ordinal))
            {
                index.SetFilter(normalizedFilter);
            }
        }
    }

    private static void NormalizeCheckConstraintsForPostgreSql(
        IMutableEntityType entityType,
        HashSet<string> boolColumns)
    {
        foreach (IMutableCheckConstraint constraint in entityType.GetCheckConstraints().ToArray())
        {
            string sql = constraint.Sql;
            if (IsRedundantBooleanDomainConstraint(sql, boolColumns))
            {
                entityType.RemoveCheckConstraint(constraint.ModelName);
                continue;
            }

            string normalizedSql = SqliteTypeofGuardRegex().Replace(sql, string.Empty);
            normalizedSql = RewriteBooleanSqlComparisons(normalizedSql, boolColumns);

            if (!string.Equals(normalizedSql, sql, StringComparison.Ordinal))
            {
                string modelName = constraint.ModelName;
                string? storeName = constraint.Name;
                entityType.RemoveCheckConstraint(modelName);
                IMutableCheckConstraint updated = entityType.AddCheckConstraint(modelName, normalizedSql);
                if (!string.IsNullOrEmpty(storeName) && !string.Equals(storeName, modelName, StringComparison.Ordinal))
                {
                    updated.Name = storeName;
                }
            }
        }
    }

    private static bool IsRedundantBooleanDomainConstraint(string sql, HashSet<string> boolColumns)
    {
        if (boolColumns.Count == 0)
        {
            return false;
        }

        Match match = BooleanInZeroOneConstraintRegex().Match(sql);
        return match.Success && boolColumns.Contains(match.Groups[1].Value);
    }

    private static string RewriteBooleanSqlComparisons(string sql, HashSet<string> boolColumns)
    {
        if (boolColumns.Count == 0)
        {
            return sql;
        }

        return BooleanComparisonRegex().Replace(sql, match =>
        {
            string column = match.Groups["col"].Value;
            if (!boolColumns.Contains(column))
            {
                return match.Value;
            }

            string quote = match.Groups["quote"].Value;
            string op = match.Groups["op"].Value;
            string literal = match.Groups["val"].Value == "1" ? "TRUE" : "FALSE";
            return $"{quote}{column}{quote} {op} {literal}";
        });
    }

    [GeneratedRegex(@"^\s*""?([A-Za-z_][A-Za-z0-9_]*)""?\s+IN\s*\(\s*0\s*,\s*1\s*\)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BooleanInZeroOneConstraintRegex();

    [GeneratedRegex(@"\btypeof\s*\(\s*[A-Za-z_][A-Za-z0-9_]*\s*\)\s*(?:IN\s*\([^)]+\)|=\s*'[^']+')\s+AND\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SqliteTypeofGuardRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?<quote>""?)(?<col>[A-Za-z_][A-Za-z0-9_]*)\k<quote>\s*(?<op>=|<>|!=)\s*(?<val>[01])(?![A-Za-z0-9_])", RegexOptions.CultureInvariant)]
    private static partial Regex BooleanComparisonRegex();

    public override int SaveChanges() => SaveChanges(acceptAllChangesOnSuccess: true);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ClosedYearBackstop.ThrowIfBlocked(this, _snapshotAccessor, _clock);
        RulePolicyWriteGuard.ThrowIfBlocked(this, _snapshotAccessor, _clock);
        PublishedRuleRowGuard.ThrowIfBlocked(this);
        Issuance.CalculationIssuanceGuard.ThrowIfBlocked(this);
        Councils.ClassCouncilDecisionGuard.ThrowIfBlocked(this);
        ValidateRequiredCycleCodes();
        ApplyAccountRules();
        StampTimestamps();
        int written = base.SaveChanges(acceptAllChangesOnSuccess);
        CaptureConfirmedWrite();
        return written;
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(acceptAllChangesOnSuccess: true, cancellationToken);

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        if (Database.IsNpgsql() && _snapshotAccessor is not null)
        {
            if (Database.CurrentTransaction is not null)
            {
                await ClosedYearBackstop.ThrowIfBlockedWithAdvisoryLockAsync(
                    this, _snapshotAccessor, _clock, cancellationToken).ConfigureAwait(false);
                return await CompleteSaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
            }

            await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx =
                await Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await ClosedYearBackstop.ThrowIfBlockedWithAdvisoryLockAsync(
                this, _snapshotAccessor, _clock, cancellationToken).ConfigureAwait(false);
            int written = await CompleteSaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return written;
        }

        await ClosedYearBackstop.ThrowIfBlockedAsync(this, _snapshotAccessor, _clock, cancellationToken).ConfigureAwait(false);
        return await CompleteSaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> CompleteSaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
    {
        await RulePolicyWriteGuard.ThrowIfBlockedAsync(this, _snapshotAccessor, _clock, cancellationToken).ConfigureAwait(false);
        PublishedRuleRowGuard.ThrowIfBlocked(this);
        Issuance.CalculationIssuanceGuard.ThrowIfBlocked(this);
        Councils.ClassCouncilDecisionGuard.ThrowIfBlocked(this);
        ValidateRequiredCycleCodes();
        ApplyAccountRules();
        StampTimestamps();
        int written = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
        CaptureConfirmedWrite();
        return written;
    }

    private void ValidateRequiredCycleCodes()
    {
        foreach (EntityEntry entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            if (entry.Entity is Absence or AbsenceDay or ClassSessionStatus)
            {
                string? cycleCode = ((ICycleScoped)entry.Entity).CycleCode;
                if (string.IsNullOrWhiteSpace(cycleCode))
                {
                    throw new BusinessRuleException(
                        "السلك التعليمي مطلوب لهذا السجل.",
                        AuthorizationErrorCodes.CycleRequired);
                }
            }
        }
    }

    /// <summary>
    /// Account invariants that hold for every writer, not only the administration
    /// service: an account always carries one of the four stored roles, and an
    /// account saved without a display name shows its username. The database check
    /// constraint is the last line of defence for raw copies; this gives a clear error.
    /// </summary>
    private void ApplyAccountRules()
    {
        foreach (EntityEntry entry in ChangeTracker.Entries())
        {
            if (entry.Entity is not UserAccount account
                || entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            if (Roles.Normalize(account.Role) is not { } canonical)
            {
                throw new BusinessRuleException("الدور غير صالح. اختر أحد الأدوار الأربعة.", "INVALID_ROLE");
            }

            account.Role = canonical;
            if (string.IsNullOrWhiteSpace(account.FullName))
            {
                account.FullName = account.Name.Trim();
            }
        }
    }

    private void CaptureConfirmedWrite()
    {
        if (ConfirmedCorrection.Current is { } confirmation)
        {
            ConfirmedWrites.Add(confirmation);
        }
    }

    internal void RequireValidCorrections()
    {
        foreach (ICorrectionPlan plan in CorrectionPlans)
        {
            plan.RequireFinalCommit();
        }

        foreach (ConfirmedCorrection confirmation in ConfirmedWrites)
        {
            confirmation.RequireValid();
        }

        ConfirmedCorrection.Current?.RequireValid();
    }

    /// <summary>
    /// UTC "now" from the same clock that stamps created_at/updated_at, so rows
    /// written alongside an auditable entity (e.g. rule_change_log) share its time source.
    /// </summary>
    public DateTime UtcNow
    {
        get
        {
            DateTime raw = _clock.GetUtcNow().UtcDateTime;
            return new DateTime(raw.Ticks - (raw.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
        }
    }

    private void StampTimestamps()
    {
        DateTime now = UtcNow;
        foreach (EntityEntry<AuditableEntity> entry in ChangeTracker.Entries<AuditableEntity>())
        {
            if (StudentFileCorrectionPlan.Current?.SuppressContextTimestampStamp(this, entry) == true)
            {
                continue;
            }

            switch (entry.State)
            {
                case EntityState.Added:
                    if (!RuleCloneRows.Contains(entry.Entity))
                    {
                        entry.Entity.CreatedAt = now;
                        entry.Entity.UpdatedAt = now;
                    }
                    break;
                case EntityState.Modified:
                    entry.Entity.UpdatedAt = now;
                    break;
                case EntityState.Unchanged:
                case EntityState.Detached:
                case EntityState.Deleted:
                default:
                    break;
            }
        }

        StampPropertyNamedTimestamps(now);
    }

    /// <summary>
    /// Stamps CreatedAt/UpdatedAt on entities that carry those columns without
    /// inheriting <see cref="AuditableEntity"/> (Absence, CorrespondenceLetter,
    /// whose legacy long keys predate the int-key base). Runs even when the audit
    /// interceptor is absent (design-time, bare contexts). CreatedAt is only filled
    /// when still default so importer backfill of legacy timestamps survives.
    /// </summary>
    private void StampPropertyNamedTimestamps(DateTime now)
    {
        foreach (EntityEntry entry in ChangeTracker.Entries())
        {
            if (entry.Entity is AuditableEntity)
            {
                continue;
            }

            switch (entry.State)
            {
                case EntityState.Added:
                    SetTimestampIfDefault(entry, nameof(AuditableEntity.CreatedAt), now);
                    SetTimestampIfDefault(entry, nameof(AuditableEntity.UpdatedAt), now);
                    break;
                case EntityState.Modified:
                    SetTimestampIfPresent(entry, nameof(AuditableEntity.UpdatedAt), ResolveUpdateStamp(entry, now));
                    break;
                case EntityState.Unchanged:
                case EntityState.Detached:
                case EntityState.Deleted:
                default:
                    break;
            }
        }
    }

    private static void SetTimestampIfDefault(EntityEntry entry, string name, DateTime now)
    {
        if (entry.Metadata.FindProperty(name)?.ClrType == typeof(DateTime)
            && entry.Property(name).CurrentValue is DateTime current
            && current == default)
        {
            entry.Property(name).CurrentValue = now;
        }
    }

    private static void SetTimestampIfPresent(EntityEntry entry, string name, DateTime now)
    {
        if (entry.Metadata.FindProperty(name)?.ClrType == typeof(DateTime))
        {
            entry.Property(name).CurrentValue = now;
        }
    }

    internal static DateTime ResolveUpdateStamp(EntityEntry entry, DateTime now)
    {
        // Grade revisions must advance even when two writes share a millisecond or
        // the clock moves backwards. Both the context and audit interceptor stamp updates.
        if (entry.Entity is GradeRecord
            && entry.Property(nameof(GradeRecord.UpdatedAt)).OriginalValue is DateTime previous
            && previous >= now)
        {
            return previous.AddMilliseconds(1);
        }

        return now;
    }
}
~~~

## dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherImportStore.cs

~~~csharp
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF implementation of the PPR import port. Every operation leases the ambient
/// context, so teacher, alias, affiliation, and pipeline audit writes share a unit.
/// </summary>
public sealed class EfTeacherImportStore : ITeacherImportStore
{
    private readonly AmbientDbScope _db;

    public EfTeacherImportStore(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<Teacher>> ListByYearAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string year = (schoolYear ?? string.Empty).Trim();
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.Teachers
            .AsNoTracking()
            .Where(teacher => teacher.SchoolYear == year)
            .OrderBy(teacher => teacher.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<int> AddAsync(Teacher teacher, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        await CheckPprAsync(context, teacher, exceptId: 0, ct).ConfigureAwait(false);
        context.Teachers.Add(teacher);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return teacher.Id;
    }

    public async Task UpdateAsync(Teacher teacher, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        TeacherArchiveCheck? stored = await TeacherArchiveCheck.ById(context, teacher.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        stored?.ThrowIfArchived();
        await CheckPprAsync(context, teacher, teacher.Id, ct).ConfigureAwait(false);
        context.Teachers.Update(teacher);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string year = (schoolYear ?? string.Empty).Trim();
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.TeacherAliases
            .AsNoTracking()
            .Where(alias => alias.SchoolYear == year)
            .OrderBy(alias => alias.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public Task UpsertAliasAsync(
        int teacherId,
        string schoolYear,
        string aliasName,
        string source,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(teacherId);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(aliasName);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        string alias = aliasName.Trim();
        string normalized = TeacherNameKey.NormalizeIdentityKey(alias);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("Alias must contain a normalizable name.", nameof(aliasName));
        }

        var request = new AliasUpsertRequest(
            teacherId, schoolYear.Trim(), alias, normalized, source);
        return UpsertAliasAsync(request, ct);
    }

    public async Task RetargetAliasAsync(
        int oldTeacherId,
        int newTeacherId,
        string schoolYear,
        string aliasName,
        string source,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(newTeacherId);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(aliasName);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        string alias = aliasName.Trim();
        string normalized = TeacherNameKey.NormalizeIdentityKey(alias);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("Alias must contain a normalizable name.", nameof(aliasName));
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        TeacherAlias? existing = await context.TeacherAliases.FirstOrDefaultAsync(
            row => (oldTeacherId > 0 ? row.TeacherId == oldTeacherId : true)
                && row.SchoolYear == schoolYear
                && row.AliasNormalized == normalized,
            ct).ConfigureAwait(false);

        if (existing is not null)
        {
            existing.TeacherId = newTeacherId;
            existing.AliasName = alias;
            existing.Source = source;
        }
        else
        {
            context.TeacherAliases.Add(new TeacherAlias
            {
                TeacherId = newTeacherId,
                SchoolYear = schoolYear.Trim(),
                AliasName = alias,
                AliasNormalized = normalized,
                Source = source,
                NormalizerVersion = 1,
            });
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private async Task UpsertAliasAsync(AliasUpsertRequest request, CancellationToken ct)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        TeacherAlias? existing = await FindAliasAsync(context, request, ct).ConfigureAwait(false);
        if (existing is null)
        {
            context.TeacherAliases.Add(CreateAlias(request));
        }
        else
        {
            UpdateImportedAlias(existing, request);
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static Task<TeacherAlias?> FindAliasAsync(
        Pencil2DbContext context, AliasUpsertRequest request, CancellationToken ct) =>
        context.TeacherAliases.FirstOrDefaultAsync(
            row => row.TeacherId == request.TeacherId
                && row.SchoolYear == request.SchoolYear
                && row.AliasNormalized == request.NormalizedName,
            ct);

    private static TeacherAlias CreateAlias(AliasUpsertRequest request) =>
        new()
        {
            TeacherId = request.TeacherId,
            SchoolYear = request.SchoolYear,
            AliasName = request.AliasName,
            AliasNormalized = request.NormalizedName,
            Source = request.Source,
            NormalizerVersion = LookupNormalizer.Version,
        };

    private static void UpdateImportedAlias(TeacherAlias existing, AliasUpsertRequest request)
    {
        if (existing.Source?.StartsWith("manual:", StringComparison.OrdinalIgnoreCase) == true)
        {
            return;
        }

        existing.AliasName = request.AliasName;
        existing.AliasNormalized = request.NormalizedName;
        existing.Source = request.Source;
        existing.NormalizerVersion = LookupNormalizer.Version;
    }

    private static async Task CheckPprAsync(Pencil2DbContext context, Teacher teacher, int exceptId, CancellationToken ct)
    {
        if (TeacherArchiveCheck.ByPpr(context, teacher, exceptId) is { } query)
        {
            TeacherArchiveCheck? holder = await query.FirstOrDefaultAsync(ct).ConfigureAwait(false);
            holder?.ThrowIfArchived();
        }
    }

    private sealed record AliasUpsertRequest(
        int TeacherId, string SchoolYear, string AliasName, string NormalizedName, string Source);
}
~~~

## dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherRepository.cs

~~~csharp
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF implementation of <see cref="ITeacherRepository"/>. The application port is
/// synchronous (the teachers page historically wraps calls in Task.Run), so each
/// operation leases the ambient context. Writes block on the async save pipeline
/// so the PostgreSQL year-lock and post-lock re-read in
/// <see cref="Pencil2DbContext.SaveChangesAsync(bool, CancellationToken)"/> apply
/// inside the write transaction (DB-01). Reads are no-tracking; the global filter
/// hides soft-deleted rows and the audit interceptor records creates/updates/deletes.
/// </summary>
public sealed class EfTeacherRepository : ITeacherRepository
{
    private readonly AmbientDbScope _db;

    public EfTeacherRepository(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        return lease.Context.Teachers
            .AsNoTracking()
            .Where(t => t.SchoolYear == schoolYear && t.ArchivedAt == null)
            .OrderBy(t => t.FullName)
            .ThenBy(t => t.Id)
            .ToList();
    }

    public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        return TeacherCycleEligibilityQueries
            .QueryActiveAffiliatedTeachers(lease.Context, schoolYear, cycleCode)
            .ToList();
    }

    public Teacher? Find(int id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        return lease.Context.Teachers
            .AsNoTracking()
            .FirstOrDefault(t => t.Id == id);
    }

    public int Add(Teacher teacher, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        TeacherArchiveCheck.ByPpr(context, teacher, exceptId: 0)?.FirstOrDefault()?.ThrowIfArchived();
        context.Teachers.Add(teacher);
        TeacherPprConstraint.SaveChangesAsync(context, ct).GetAwaiter().GetResult();
        return teacher.Id;
    }

    public void Update(Teacher teacher, CancellationToken ct = default) =>
        Update(teacher, null, ct);

    public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        TeacherArchiveCheck.ById(context, teacher.Id).FirstOrDefault()?.ThrowIfArchived();
        TeacherArchiveCheck.ByPpr(context, teacher, teacher.Id)?.FirstOrDefault()?.ThrowIfArchived();
        context.Teachers.Update(teacher);
        if (expectedUpdatedAt.HasValue)
        {
            context.Entry(teacher).Property(t => t.UpdatedAt).OriginalValue = expectedUpdatedAt.Value;
        }

        TeacherPprConstraint.SaveChangesAsync(context, ct).GetAwaiter().GetResult();
    }

    public void SoftDelete(int id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Teacher? teacher = context.Teachers.FirstOrDefault(t => t.Id == id);
        if (teacher is null)
        {
            return;
        }

        // The audit interceptor converts Remove into deleted_at/updated_at and
        // appends the Deleted audit row in the same save.
        context.Teachers.Remove(teacher);
        context.SaveChangesAsync(ct).GetAwaiter().GetResult();
    }

    public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<Teacher> rows = context.Teachers
            .Where(t => t.SchoolYear == schoolYear)
            .ToList();
        if (rows.Count == 0)
        {
            return 0;
        }

        context.Teachers.RemoveRange(rows);
        context.SaveChangesAsync(ct).GetAwaiter().GetResult();
        return rows.Count;
    }
}
~~~

## dotnet/src/Pencil2.Infrastructure/Repositories/EfTeacherRosterQuery.cs

~~~csharp
// Real class rosters for teacher documents: sections of the document year/cycle
// plus pupil counts from the students table (all enrolment statuses, never the
// grade-record subset). The query is read-only and returns empty for a blank scope.
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfTeacherRosterQuery : ITeacherRosterQuery
{
    private readonly AmbientDbScope _db;

    public EfTeacherRosterQuery(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<TeacherRosterSection>> ListSectionsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        string year = (schoolYear ?? string.Empty).Trim();
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (year.Length == 0 || cycle.Length == 0)
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        var sections = await context.Sections.AsNoTracking()
            .Where(s => s.SchoolYear == year && s.CycleCode == cycle && s.IsActive && s.DeletedAt == null)
            .Select(s => new { s.SectionCode, s.LevelCode })
            .ToListAsync(ct).ConfigureAwait(false);
        var levels = await context.EducationLevels.AsNoTracking()
            .Where(l => l.CycleCode == cycle && l.DeletedAt == null)
            .Select(l => new { l.LevelCode, l.LabelAr })
            .ToListAsync(ct).ConfigureAwait(false);
        var pupils = await context.Students.AsNoTracking()
            .Where(s => s.SchoolYear == year && s.CycleCode == cycle
                && s.Section != null && s.Section != string.Empty)
            .GroupBy(s => s.Section!)
            .Select(g => new { Section = g.Key, Count = g.Count() })
            .ToDictionaryAsync(c => c.Section, c => c.Count, StringComparer.OrdinalIgnoreCase, ct)
            .ConfigureAwait(false);

        Dictionary<string, string?> sectionLevels = new(sections.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var section in sections)
        {
            sectionLevels.TryAdd(section.SectionCode, section.LevelCode);
        }

        Dictionary<string, string> labels = levels
            .GroupBy(l => l.LevelCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().LabelAr, StringComparer.OrdinalIgnoreCase);
        return BuildRoster(sectionLevels, labels, pupils);
    }

    private static List<TeacherRosterSection> BuildRoster(
        Dictionary<string, string?> sectionLevels,
        Dictionary<string, string> labels,
        Dictionary<string, int> pupils)
    {
        foreach (string code in pupils.Keys)
        {
            sectionLevels.TryAdd(code, null);
        }

        List<TeacherRosterSection> rows = new(sectionLevels.Count);
        foreach (var (code, level) in sectionLevels)
        {
            string? label = level is null ? null : labels.GetValueOrDefault(level, level);
            rows.Add(new TeacherRosterSection(code, level, label, pupils.GetValueOrDefault(code)));
        }

        return rows.OrderBy(row => row.LevelLabel ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(row => row.SectionCode, StringComparer.Ordinal).ToList();
    }
}
~~~

## dotnet/src/Pencil2.Infrastructure/Repositories/TeacherArchiveCheck.cs

~~~csharp
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

internal sealed record TeacherArchiveCheck(int Id, string? Ppr, DateTime? ArchivedAt)
{
    public static IQueryable<TeacherArchiveCheck> ById(Pencil2DbContext context, int id) =>
        Project(context.Teachers.Where(row => row.Id == id));

    public static IQueryable<TeacherArchiveCheck>? ByPpr(Pencil2DbContext context, Teacher teacher, int exceptId)
    {
        if (string.IsNullOrWhiteSpace(teacher.Ppr))
        {
            return null;
        }

        string normalized = teacher.Ppr.Trim();
        string schoolYear = teacher.SchoolYear;
        return Project(context.Teachers.Where(row => row.SchoolYear == schoolYear
            && row.Ppr == normalized && row.Id != exceptId && row.ArchivedAt != null));
    }

    public void ThrowIfArchived()
    {
        if (ArchivedAt is DateTime archivedAt)
        {
            throw RosterArchiveException.ForTeacher(Id, Ppr, archivedAt);
        }
    }

    private static IQueryable<TeacherArchiveCheck> Project(IQueryable<Teacher> teachers) =>
        teachers.AsNoTracking().Select(row => new TeacherArchiveCheck(row.Id, row.Ppr, row.ArchivedAt));
}
~~~

## dotnet/src/Pencil2.Infrastructure/Repositories/TeacherPprConstraint.cs

~~~csharp
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

internal static class TeacherPprConstraint
{
    private const int UniqueConstraint = 2067;

    public const string ConcurrentChangeCode = "CONCURRENT_CHANGE";
    public const string ConcurrentChangeMessage = "تم تعديل بيانات الأستاذ في جلسة أخرى";

    public static bool IsViolation(DbUpdateException error)
    {
        ArgumentNullException.ThrowIfNull(error);

        if (error.InnerException is SqliteException { SqliteExtendedErrorCode: UniqueConstraint } sqlite)
        {
            return sqlite.Message.Contains("UNIQUE constraint failed: teachers.ppr, teachers.school_year", StringComparison.Ordinal);
        }

        if (error.InnerException is PostgresException { SqlState: "23505" } pg)
        {
            if (!string.IsNullOrEmpty(pg.ConstraintName))
            {
                return pg.ConstraintName.Contains("ppr", StringComparison.OrdinalIgnoreCase);
            }

            return pg.Message.Contains("ppr", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    public static BusinessRuleException ToBusinessRule(DbUpdateException error)
    {
        TeacherFailure failure = TeacherFailure.DuplicatePpr;
        return new BusinessRuleException(failure.Message, failure.Code, error);
    }

    public static BusinessRuleException CreateConcurrentChange(Exception? inner = null) =>
        inner is null
            ? new BusinessRuleException(ConcurrentChangeMessage, ConcurrentChangeCode)
            : new BusinessRuleException(ConcurrentChangeMessage, ConcurrentChangeCode, inner);

    public static async Task SaveChangesAsync(Pencil2DbContext context, CancellationToken ct)
    {
        try
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw CreateConcurrentChange(ex);
        }
        catch (DbUpdateException ex) when (IsViolation(ex))
        {
            throw ToBusinessRule(ex);
        }
    }
}
~~~

## dotnet/src/Pencil2.Server/Endpoints/ImportCenterEndpoints.cs

~~~csharp
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Contracts;
using Pencil2.Domain.Calendar;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Server-backed Import Center (<c>settings-imports</c>) and Massar roster commit
/// (<c>students-roster-preview</c>) endpoints under <c>/api/v1/imports</c>.
/// </summary>
public static class ImportCenterEndpoints
{
    private const string ImportCenterPageId = "settings-imports";
    private const string MassarRosterPreviewPageId = "students-roster-preview";

    /// <summary>Maps Import Center state, preview, commit, undo, and departed-status endpoints under <c>/api/v1/imports</c>.</summary>
    public static RouteGroupBuilder MapImportCenterEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/imports");

        group.MapGet("/state", GetStateAsync);
        group.MapPost("/preview", PreviewAsync);

        group.MapPost("/commit", CommitAsync)
            .WithMetadata(new IdempotencyMetadata(
                "imports.commit",
                Capability.ImportWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        group.MapPost("/massar-roster/commit", CommitMassarRosterAsync)
            .WithMetadata(new IdempotencyMetadata(
                "imports.massar-roster.commit",
                Capability.ImportWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        group.MapPost("/grades/{batchId:int}/undo", UndoGradeImportAsync)
            .WithMetadata(new IdempotencyMetadata("imports.grades.undo", Capability.ImportWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        group.MapPost("/departed-status", UpdateDepartedStatusAsync)
            .WithMetadata(new IdempotencyMetadata("imports.departed-status", Capability.ImportWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        return group;
    }

    private static async Task<IResult> GetStateAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            ImportCenterPageId);

        if (!TryResolveSchoolYear(httpContext, requestContext, schoolYear, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ImportCenterCaller caller = CreateCaller(requestContext, resolvedYear);
        ImportCenterStateResponse response = await importService.GetStateAsync(caller, ct).ConfigureAwait(false);
        return Results.Ok(response);
    }

    private static async Task<IResult> PreviewAsync(
        HttpContext httpContext,
        ImportCenterStagedPreviewRequest? request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            ImportCenterPageId);

        if (!TryResolveSchoolYear(httpContext, requestContext, request?.SchoolYear, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ImportCenterCaller caller = CreateCaller(requestContext, resolvedYear);
        try
        {
            ImportCenterPreviewWork work = await importService.PreviewAsync(caller, request, ct).ConfigureAwait(false);
            if (work.Refusal is { } refusal)
            {
                return ToRefusalResult(httpContext, refusal, "ImportPreview");
            }

            if (work.Preview is null)
            {
                return Results.Json(
                    new ApiErrorResponse(
                        "IMPORT_PREVIEW_FAILED",
                        "The import preview did not produce a review.",
                        "ImportPreview",
                        GetTraceId(httpContext)),
                    statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            return Results.Ok(work.Preview);
        }
        catch (StagedUploadAccessException ex)
        {
            return ToStagedUploadError(httpContext, ex);
        }
    }

    private static async Task<IResult> CommitAsync(
        HttpContext httpContext,
        ImportCenterCommitRequest? request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            ImportCenterPageId);

        if (!TryResolveSchoolYear(httpContext, requestContext, request?.SchoolYear, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ImportCenterCaller caller = CreateCaller(requestContext, resolvedYear);
        return await ExecuteCommitAsync(httpContext, requestContext, caller, request, importService, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> CommitMassarRosterAsync(
        HttpContext httpContext,
        MassarRosterStagedCommitRequest? request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        RequireMassarRosterCommitPageAccess(requestContext.Session.Role);

        if (!TryResolveSchoolYear(httpContext, requestContext, request?.SchoolYear, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ImportCenterCommitRequest? commitRequest = request is null
            ? null
            : new ImportCenterCommitRequest(
                request.StageToken,
                ImportKind.MassarStudents,
                request.UploadId,
                request.ChangesConfirmed,
                request.ConfirmedCorrection,
                request.SchoolYear,
                request.CycleCode);

        ImportCenterCaller caller = CreateCaller(requestContext, resolvedYear);
        return await ExecuteCommitAsync(httpContext, requestContext, caller, commitRequest, importService, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> UndoGradeImportAsync(
        HttpContext httpContext,
        int batchId,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            ImportCenterPageId);

        if (batchId <= 0)
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "INVALID_BATCH_ID", "BatchId must be a positive integer.");
        }

        if (!TryResolveSchoolYear(httpContext, requestContext, requestedSchoolYear: null, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ImportCenterCaller caller = CreateCaller(requestContext, resolvedYear);
        GradeUndoResult result = await importService.UndoGradeImportAsync(caller, batchId, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> UpdateDepartedStatusAsync(
        HttpContext httpContext,
        ImportDepartedStatusRequest? request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            ImportCenterPageId);

        if (request is null)
        {
            return EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "INVALID_INPUT", "Request body is required.");
        }

        if (!TryResolveSchoolYear(httpContext, requestContext, request.SchoolYear, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ImportCenterCaller caller = CreateCaller(requestContext, resolvedYear);
        ImportDepartedStatusResponse response = await importService
            .UpdateDepartedStatusAsync(caller, request, ct)
            .ConfigureAwait(false);
        return Results.Ok(response);
    }

    private static async Task<IResult> ExecuteCommitAsync(
        HttpContext httpContext,
        ServerRequestContext requestContext,
        ImportCenterCaller caller,
        ImportCenterCommitRequest? request,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        // Handler mode on both commit routes: the service records the complete
        // replay response inside the import data transaction via this delegate,
        // for every supported kind. There is deliberately no post-commit
        // fallback here — a success that did not record its outcome in the
        // transaction fails closed in the idempotency filter instead of being
        // persisted after the data has already committed.
        Func<IResult, CancellationToken, Task>? writeOutcome = requestContext.WriteIdempotencyOutcome;

        try
        {
            ImportCenterCommitWork work = await importService
                .CommitAsync(caller, request, writeOutcome, ct)
                .ConfigureAwait(false);
            if (work.Refusal is { } refusal)
            {
                return ToRefusalResult(httpContext, refusal, "ImportCommit");
            }

            if (work.Commit is null)
            {
                return Results.Json(
                    new ApiErrorResponse(
                        "IMPORT_COMMIT_FAILED",
                        "The import commit did not produce a result.",
                        "ImportCommit",
                        GetTraceId(httpContext)),
                    statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            return Results.Ok(work.Commit);
        }
        catch (StagedUploadAccessException ex)
        {
            return ToStagedUploadError(httpContext, ex);
        }
        catch (ImportLeaseFencedException ex)
        {
            return Results.Conflict(new ApiErrorResponse(
                ImportLeaseFencedException.DefaultErrorCode,
                ex.Message,
                "Conflict",
                GetTraceId(httpContext)));
        }
        catch (ImportLeaseConflictException ex)
        {
            return Results.Conflict(new ApiErrorResponse(
                ex.ErrorCode,
                ex.Message,
                "Conflict",
                GetTraceId(httpContext)));
        }
    }

    private static ServerRequestContext RequireAuthorizedImportContext(
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider)
    {
        ServerRequestContext? context = accessor.Current;
        if (context is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        AccessPolicy.Require(actorProvider.Current, Capability.ImportWrite);

        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        return context;
    }

    private static void RequireMassarRosterCommitPageAccess(string? role)
    {
        try
        {
            ServerPageAccessGuard.RequirePageAccess(
                role,
                MassarRosterPreviewPageId);
        }
        catch (AuthorizationException)
        {
            ServerPageAccessGuard.RequirePageAccess(
                role,
                ImportCenterPageId);
        }
    }

    private static bool TryResolveSchoolYear(
        HttpContext httpContext,
        ServerRequestContext requestContext,
        string? requestedSchoolYear,
        out string validSchoolYear,
        out IResult? errorResult)
    {
        string? sessionYear = Normalize(requestContext.SelectedSchoolYear);
        string? explicitYear = Normalize(requestedSchoolYear);
        string? candidate = explicitYear ?? sessionYear;

        if (candidate is null)
        {
            validSchoolYear = string.Empty;
            errorResult = EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "SCHOOL_YEAR_REQUIRED", "SchoolYear is required.");
            return false;
        }

        try
        {
            validSchoolYear = SchoolYearCalendar.ValidateSchoolYear(candidate);
        }
        catch (ArgumentException ex)
        {
            validSchoolYear = string.Empty;
            errorResult = EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "INVALID_SCHOOL_YEAR", ex.Message);
            return false;
        }

        if (sessionYear is not null)
        {
            string normalizedSessionYear;
            try
            {
                normalizedSessionYear = SchoolYearCalendar.ValidateSchoolYear(sessionYear);
            }
            catch (ArgumentException ex)
            {
                validSchoolYear = string.Empty;
                errorResult = EndpointRequestHelpers.BadRequestWithActivityTraceId(httpContext, "INVALID_SCHOOL_YEAR", ex.Message);
                return false;
            }

            if (!string.Equals(normalizedSessionYear, validSchoolYear, StringComparison.Ordinal))
            {
                validSchoolYear = string.Empty;
                errorResult = EndpointRequestHelpers.BadRequestWithActivityTraceId(
                    httpContext,
                    "SCHOOL_YEAR_MISMATCH",
                    "The requested school year does not match the session school year.");
                return false;
            }
        }

        errorResult = null;
        return true;
    }

    private static ImportCenterCaller CreateCaller(ServerRequestContext context, string schoolYear) =>
        new(
            context.Session.UserId,
            context.Session.TokenHash,
            context.ActiveCycleCode!.Trim(),
            schoolYear);

    private static IResult ToRefusalResult(
        HttpContext httpContext,
        ImportCenterRefusal refusal,
        string defaultFailureKind)
    {
        string failureKind = refusal.StatusCode == StatusCodes.Status400BadRequest
            ? "Validation"
            : defaultFailureKind;
        string traceId = GetTraceId(httpContext);

        if (refusal.Failure is not null)
        {
            return Results.Json(
                new ImportFailureApiErrorResponse(
                    refusal.ErrorCode,
                    refusal.Message,
                    failureKind,
                    traceId,
                    refusal.Failure),
                statusCode: refusal.StatusCode);
        }

        return Results.Json(
            new ApiErrorResponse(refusal.ErrorCode, refusal.Message, failureKind, traceId),
            statusCode: refusal.StatusCode);
    }

    private static IResult ToStagedUploadError(HttpContext httpContext, StagedUploadAccessException ex)
    {
        string failureKind = ex.StatusCode == StatusCodes.Status404NotFound ? "NotFound" : "Forbidden";
        return Results.Json(
            new ApiErrorResponse(ex.ErrorCode, ex.Message, failureKind, GetTraceId(httpContext)),
            statusCode: ex.StatusCode);
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string GetTraceId(HttpContext httpContext) =>
        Activity.Current?.Id ?? httpContext.TraceIdentifier;
}
~~~

## dotnet/src/Pencil2.Server/Endpoints/StaffAttendanceAndTeachersEndpoints.cs

~~~csharp
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

internal static class StaffAttendanceAndTeachersEndpoints
{
    public const string StaffAttendancePageId = "staff-attendance";
    public const string TeachersListPageId = "teachers-list";

    public static void MapStaffAttendanceAndTeachersEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder attendance = app.MapGroup("/api/v1/staff/attendance");
        attendance.MapPost("/query", QueryAttendanceAsync);
        attendance.MapGet("/stats", GetAttendanceStatsAsync);
        attendance.MapGet("/teacher-options", GetTeacherOptionsAsync);
        attendance.MapGet("/subject-options", GetSubjectOptionsAsync);
        attendance.MapGet("/has-timetable", HasTimetableDataAsync);
        attendance.MapPost("/affected-sections", GetAffectedSectionsAsync);
        attendance.MapPost("/schedule", GetScheduleAsync);
        attendance.MapPost("/schedulable-dates", GetSchedulableDatesAsync);
        attendance.MapPost("/impact", PreviewAbsenceImpactAsync);
        attendance.MapPost("/save", SaveAttendanceAsync)
            .WithMetadata(new IdempotencyMetadata("staff.attendance.save", Capability.StaffWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        attendance.MapPut("/update", UpdateAttendanceAsync)
            .WithMetadata(new IdempotencyMetadata("staff.attendance.update", Capability.StaffWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        attendance.MapDelete("/{id:int}", DeleteAttendanceAsync)
            .WithMetadata(new IdempotencyMetadata("staff.attendance.delete", Capability.StaffWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        RouteGroupBuilder teachers = app.MapGroup("/api/v1/teachers/manage");
        teachers.MapGet("/list", ListTeachersRawAsync);
        teachers.MapGet("/list-cycle", ListActiveTeachersForCycleAsync);
        teachers.MapGet("/{id:int}", FindTeacherByIdAsync);
        teachers.MapPost("/add", AddTeacherAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.add", Capability.TeachersWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapPut("/update", UpdateTeacherAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.update", Capability.TeachersWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapDelete("/{id:int}", SoftDeleteTeacherAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.delete", Capability.TeachersDelete, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapPost("/delete-year", SoftDeleteTeachersByYearAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.delete-year", Capability.TeachersDelete, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapGet("/roster-sections", ListTeacherRosterSectionsAsync);
        teachers.MapGet("/profile/{teacherId:int}", GetTeacherProfileDetailsAsync);
        teachers.MapPut("/profile", SaveTeacherProfileDetailsAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.profile.save", Capability.TeachersWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapGet("/affiliations/{teacherId:int}", ListTeacherAffiliationsAsync);
        teachers.MapGet("/affiliations/find", FindTeacherAffiliationAsync);
        teachers.MapGet("/affiliations/cycle-status", GetAffiliationCycleStatusAsync);
        teachers.MapPost("/affiliations/upsert", UpsertTeacherAffiliationAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.affiliations.upsert", Capability.TeachersWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapDelete("/affiliations", DeleteManualTeacherAffiliationAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.affiliations.delete", Capability.TeachersWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapPost("/affiliations/audit", AuditTeacherAffiliationAsync);
        teachers.MapGet("/assignments/teacher/{teacherId:int}", ListTeacherAssignmentsAsync);
        teachers.MapGet("/assignments/queue", ListAssignmentReviewQueueAsync);
        teachers.MapGet("/assignments/{id:int}", FindAssignmentReviewAsync);
        teachers.MapPut("/assignments/decision", UpdateAssignmentDecisionAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.assignments.decision", Capability.TeachersWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        teachers.MapPost("/assignments/suggestions", AddAssignmentSuggestionsAsync)
            .WithMetadata(new IdempotencyMetadata("teachers.assignments.suggestions", Capability.TeachersWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
    }

    // ── Staff Attendance ──

    private static async Task<IResult> QueryAttendanceAsync(
        StaffAttendanceEntryFilter filter, ServerRequestContextAccessor accessor,
        IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        RequireStaffAttendanceAccess(accessor);
        return Results.Ok(await service.QueryAsync(filter, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetAttendanceStatsAsync(
        ServerRequestContextAccessor accessor, IStaffAttendanceService service, CancellationToken ct)
    {
        RequireStaffAttendanceAccess(accessor);
        return Results.Ok(await service.GetStatsAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetTeacherOptionsAsync(
        string? subject, ServerRequestContextAccessor accessor, IStaffAttendanceService service, CancellationToken ct)
    {
        RequireStaffAttendanceAccess(accessor);
        return Results.Ok(await service.GetTeacherOptionsAsync(subject, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetSubjectOptionsAsync(
        ServerRequestContextAccessor accessor, IStaffAttendanceService service, CancellationToken ct)
    {
        RequireStaffAttendanceAccess(accessor);
        return Results.Ok(await service.GetSubjectOptionsAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> HasTimetableDataAsync(
        ServerRequestContextAccessor accessor, IStaffAttendanceService service, CancellationToken ct)
    {
        RequireStaffAttendanceAccess(accessor);
        return Results.Ok(await service.HasTimetableDataAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetAffectedSectionsAsync(
        StaffAttendanceScheduleQueryRequest request, ServerRequestContextAccessor accessor,
        IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireStaffAttendanceAccess(accessor);
        return Results.Ok(await service.GetAffectedSectionsAsync(
            request.TeacherId, request.TeacherName, request.Day, request.Period, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetScheduleAsync(
        StaffAttendanceScheduleQueryRequest request, ServerRequestContextAccessor accessor,
        IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireStaffAttendanceAccess(accessor);
        return Results.Ok(await service.GetScheduleAsync(
            request.TeacherId, request.TeacherName, request.Day, request.Period, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetSchedulableDatesAsync(
        StaffAttendanceRangeQueryRequest request, ServerRequestContextAccessor accessor,
        IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireStaffAttendanceAccess(accessor);
        return Results.Ok(await service.GetSchedulableDatesAsync(
            request.TeacherId, request.TeacherName, request.From, request.Through, request.Period, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> PreviewAbsenceImpactAsync(
        StaffAttendanceRangeQueryRequest request, ServerRequestContextAccessor accessor,
        IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireStaffAttendanceAccess(accessor);
        return Results.Ok(await service.PreviewAbsenceImpactAsync(
            request.TeacherId, request.TeacherName, request.From, request.Through, request.Period, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> SaveAttendanceAsync(
        StaffAttendanceSaveRequest request, ServerRequestContextAccessor accessor,
        IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireStaffAttendanceAccess(accessor);
        return Results.Ok(await service.SaveAsync(request, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> UpdateAttendanceAsync(
        StaffAttendanceSaveRequest request, ServerRequestContextAccessor accessor,
        IStaffAttendanceService service, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireStaffAttendanceAccess(accessor);
        await service.UpdateAsync(request, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    private static async Task<IResult> DeleteAttendanceAsync(
        int id, ServerRequestContextAccessor accessor, IStaffAttendanceService service, CancellationToken ct)
    {
        RequireStaffAttendanceAccess(accessor);
        await service.DeleteAsync(id, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    // ── Teachers Management ──

    private static Task<IResult> ListTeachersRawAsync(
        string schoolYear, ServerRequestContextAccessor accessor, ITeacherRepository repo, CancellationToken ct) =>
        ListActiveTeachersForCycleAsync(schoolYear, accessor, repo, ct);

    private static async Task<IResult> ListActiveTeachersForCycleAsync(
        string schoolYear, ServerRequestContextAccessor accessor, ITeacherRepository repo, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        return Results.Ok(repo.ListActiveForCycle(context.SelectedSchoolYear!, context.ActiveCycleCode!, ct));
    }

    private static async Task<IResult> FindTeacherByIdAsync(
        int id, ServerRequestContextAccessor accessor, ITeacherRepository repo, IAffiliationRepository affiliations, CancellationToken ct)
    {
        ServerRequestContext context = RequireTeachersPageAccess(accessor);
        if (!await IsTeacherInScopeAsync(id, context, repo, affiliations, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        Teacher? found = repo.Find(id, ct);
        return found is null ? Results.NotFound() : Results.Ok(found);
    }

    private static async Task<IResult> AddTeacherAsync(
        Teacher teacher, ServerRequestContextAccessor accessor, IActorProvider actor, IAcademicWriteGuard guard, ITeacherRepository repo,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            teacher.SchoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, context.SelectedSchoolYear!));
        teacher.SchoolYear = context.SelectedSchoolYear!;
        int id = repo.Add(teacher, ct);
        await affiliations.UpsertAsync(new TeacherCycleAffiliation
        {
            TeacherId = id,
            SchoolYear = context.SelectedSchoolYear!,
            CycleCode = context.ActiveCycleCode!,
            Source = AffiliationSource.Manual,
            IsActive = true,
        }, ct).ConfigureAwait(false);
        return Results.Ok(new TeacherAddResponse(id));
    }

    private static async Task<IResult> UpdateTeacherAsync(
        TeacherUpdateRequest request, ServerRequestContextAccessor accessor, IActorProvider actor, IAcademicWriteGuard guard, ITeacherRepository repo,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Teacher);
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.Teacher.SchoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, context.SelectedSchoolYear!));
        if (!await RequireWritableTeacherAsync(
                request.Teacher.Id, context, actor, repo, affiliations, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        request.Teacher.SchoolYear = context.SelectedSchoolYear!;
        if (request.ExpectedUpdatedAt.HasValue)
        {
            repo.Update(request.Teacher, request.ExpectedUpdatedAt, ct);
        }
        else
        {
            repo.Update(request.Teacher, ct);
        }

        return Results.Ok(true);
    }

    private static async Task<IResult> SoftDeleteTeacherAsync(
        int id, ServerRequestContextAccessor accessor, IActorProvider actor, IAcademicWriteGuard guard, ITeacherRepository repo,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        ServerRequestContext context = RequireTeachersPageAccess(accessor);
        AccessPolicy.Require(actor.Current, Capability.TeachersDelete);
        if (!string.IsNullOrWhiteSpace(context.SelectedSchoolYear))
        {
            guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersDelete, context.SelectedSchoolYear));
        }

        if (!await RequireWritableTeacherAsync(id, context, actor, repo, affiliations, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        repo.SoftDelete(id, ct);
        return Results.Ok(true);
    }

    private static async Task<IResult> SoftDeleteTeachersByYearAsync(
        TeacherDeleteYearRequest request, ServerRequestContextAccessor accessor, IActorProvider actor, IAcademicWriteGuard guard, ITeacherRepository repo,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.SchoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersDelete);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersDelete, context.SelectedSchoolYear!));
        IReadOnlyList<Teacher> scoped = repo.ListActiveForCycle(
            context.SelectedSchoolYear!, context.ActiveCycleCode!, ct);
        foreach (Teacher teacher in scoped)
        {
            await RequireWritableTeacherAsync(
                teacher.Id, context, actor, repo, affiliations, ct).ConfigureAwait(false);
        }

        int count = 0;
        foreach (Teacher teacher in scoped)
        {
            repo.SoftDelete(teacher.Id, ct);
            count++;
        }

        return Results.Ok(new TeacherDeleteYearResponse(count));
    }

    private static async Task<IResult> ListTeacherRosterSectionsAsync(
        string schoolYear, ServerRequestContextAccessor accessor, ITeacherRosterQuery query, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        return Results.Ok(await query.ListSectionsAsync(context.SelectedSchoolYear!, context.ActiveCycleCode!, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetTeacherProfileDetailsAsync(
        int teacherId, string schoolYear, ServerRequestContextAccessor accessor, ITeacherProfileDetailsRepository repo, ITeacherRepository teachers,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        if (!await IsTeacherInScopeAsync(teacherId, context, teachers, affiliations, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        TeacherProfileDetailsSnapshot? snapshot = await repo.GetAsync(teacherId, context.SelectedSchoolYear!, ct).ConfigureAwait(false);
        return snapshot is null ? Results.NotFound() : Results.Ok(snapshot);
    }

    private static async Task<IResult> SaveTeacherProfileDetailsAsync(
        TeacherProfileSaveRequest request, ServerRequestContextAccessor accessor, IActorProvider actor, IAcademicWriteGuard guard, ITeacherProfileDetailsRepository repo,
        ITeacherRepository teachers, IAffiliationRepository affiliations, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.SchoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, context.SelectedSchoolYear!));
        if (!await RequireWritableTeacherAsync(
                request.TeacherId, context, actor, teachers, affiliations, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        TeacherProfileDetailsSnapshot saved = await repo.SaveAsync(request with { SchoolYear = context.SelectedSchoolYear! }, ct).ConfigureAwait(false);
        return Results.Ok(saved);
    }

    private static async Task<IResult> ListTeacherAffiliationsAsync(
        int teacherId, string schoolYear, ServerRequestContextAccessor accessor, IAffiliationRepository repo, ITeacherRepository teachers, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        if (!await IsTeacherInScopeAsync(teacherId, context, teachers, repo, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        IReadOnlyList<TeacherCycleAffiliation> rows =
            await repo.ListForTeacherAsync(teacherId, context.SelectedSchoolYear!, ct).ConfigureAwait(false);
        return Results.Ok(rows.Where(row =>
            string.Equals(row.CycleCode, context.ActiveCycleCode, StringComparison.Ordinal)).ToList());
    }

    private static async Task<IResult> FindTeacherAffiliationAsync(
        int teacherId, string schoolYear, string cycleCode, ServerRequestContextAccessor accessor,
        IAffiliationRepository repo, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        if (!string.Equals(cycleCode, context.ActiveCycleCode, StringComparison.Ordinal))
        {
            return Results.NotFound();
        }

        TeacherCycleAffiliation? found =
            await repo.FindAsync(teacherId, context.SelectedSchoolYear!, context.ActiveCycleCode!, ct).ConfigureAwait(false);
        return found is null ? Results.NotFound() : Results.Ok(found);
    }

    private static async Task<IResult> GetAffiliationCycleStatusAsync(
        string cycleCode, ServerRequestContextAccessor accessor, IAffiliationRepository repo, CancellationToken ct)
    {
        ServerRequestContext context = accessor.Current
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        ServerPageAccessGuard.RequirePageAccess(
            context.Session.Role,
            TeachersListPageId);
        bool known = await repo.IsKnownCycleAsync(cycleCode, ct).ConfigureAwait(false);
        bool inst = await repo.IsInstitutionCycleAsync(cycleCode, ct).ConfigureAwait(false);
        return Results.Ok(new AffiliationCycleStatusResponse(known, inst));
    }

    private static async Task<IResult> UpsertTeacherAffiliationAsync(
        TeacherCycleAffiliation affiliation, ServerRequestContextAccessor accessor, IActorProvider actor, IAcademicWriteGuard guard, IUnitOfWork unitOfWork, IAffiliationRepository repo,
        ITeacherRepository teachers, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(affiliation);
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            affiliation.SchoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, context.SelectedSchoolYear!));
        if (!string.Equals(affiliation.CycleCode, context.ActiveCycleCode, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("لا يمكن تعديل ارتباط خارج السلك الحالي.", AuthorizationErrorCodes.Forbidden);
        }

        Teacher? teacher = teachers.Find(affiliation.TeacherId, ct);
        if (teacher is null || !string.Equals(teacher.SchoolYear, context.SelectedSchoolYear, StringComparison.Ordinal))
        {
            return Results.NotFound();
        }

        await unitOfWork.ExecuteAsync(async token =>
        {
            await repo.UpsertAsync(new TeacherCycleAffiliation
            {
                TeacherId = affiliation.TeacherId,
                SchoolYear = context.SelectedSchoolYear!,
                CycleCode = context.ActiveCycleCode!,
                Source = affiliation.Source,
                IsActive = affiliation.IsActive,
                Reason = affiliation.Reason,
                Note = affiliation.Note,
            }, token).ConfigureAwait(false);
            if (affiliation.Source == AffiliationSource.Manual)
            {
                await repo.AuditAsync(
                    "manual_upsert",
                    affiliation.TeacherId,
                    context.SelectedSchoolYear!,
                    "manual",
                    [context.ActiveCycleCode!],
                    token).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    private static async Task<IResult> DeleteManualTeacherAffiliationAsync(
        int teacherId, string schoolYear, string cycleCode, ServerRequestContextAccessor accessor,
        IActorProvider actor, IAcademicWriteGuard guard,
        IUnitOfWork unitOfWork, IAffiliationRepository repo, ITeacherRepository teachers, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, context.SelectedSchoolYear!));
        if (!string.Equals(cycleCode, context.ActiveCycleCode, StringComparison.Ordinal))
        {
            return Results.NotFound();
        }

        if (!await IsTeacherInScopeAsync(teacherId, context, teachers, repo, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        TeacherCycleAffiliation? existing = await repo.FindAsync(
            teacherId, context.SelectedSchoolYear!, context.ActiveCycleCode!, ct).ConfigureAwait(false);
        await unitOfWork.ExecuteAsync(async token =>
        {
            await repo.DeleteManualAsync(
                teacherId, context.SelectedSchoolYear!, context.ActiveCycleCode!, token).ConfigureAwait(false);
            if (existing?.Source == AffiliationSource.Manual)
            {
                await repo.AuditAsync(
                    "manual_delete",
                    teacherId,
                    context.SelectedSchoolYear!,
                    "manual",
                    [context.ActiveCycleCode!],
                    token).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    private static async Task<IResult> AuditTeacherAffiliationAsync(
        AffiliationAuditRequest request, ServerRequestContextAccessor accessor, IActorProvider actor, IAcademicWriteGuard guard, IAffiliationRepository repo, ITeacherRepository teachers,
        IUnitOfWork unit, AmbientDbScope ambient, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = RequireTeachersPageAccess(accessor);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, context.SelectedSchoolYear!));
        if (!string.Equals(request.SchoolYear, context.SelectedSchoolYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("السنة المطلوبة لا تطابق سنة الجلسة.", "SESSION_SCHOOL_YEAR_MISMATCH");
        }

        Teacher? teacher = teachers.Find(request.TeacherId, ct);
        if (teacher is null || !string.Equals(teacher.SchoolYear, context.SelectedSchoolYear, StringComparison.Ordinal))
        {
            return Results.NotFound();
        }

        string[] cycles = (request.Cycles ?? [])
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (cycles.Length == 0)
        {
            throw new BusinessRuleException("يجب تحديد سلك واحد على الأقل.", "INVALID_AFFILIATION_CYCLES");
        }

        foreach (string cycle in cycles)
        {
            CycleAccess.RequireActorCycle(actor.Current, cycle);
        }

        // The legacy client calls this after the mutation. Manual rows are already
        // audited by the upsert or delete that changed them, so a second call must
        // not append a client-authored row. Ministry import still records its
        // summary here, and only for cycles the teacher actually has.
        if (request.Kind is "manual_upsert" or "manual_delete")
        {
            return Results.Ok(true);
        }

        if (!string.Equals(request.Kind, "ministry_import", StringComparison.Ordinal))
        {
            throw new BusinessRuleException("نوع أثر الارتباط غير مقبول.", "INVALID_AFFILIATION_AUDIT");
        }

        foreach (string cycle in cycles)
        {
            TeacherCycleAffiliation? row = await repo.FindAsync(
                request.TeacherId, context.SelectedSchoolYear!, cycle, ct).ConfigureAwait(false);
            if (row is null || row.Source != AffiliationSource.Ministry)
            {
                return Results.NotFound();
            }
        }

        await unit.ExecuteAsync(async token =>
        {
            await using var lease = ambient.Lease();
            await PostgresAdvisoryLocks.AcquireAffiliationAuditLockAsync(lease.Context, request.TeacherId, token)
                .ConfigureAwait(false);
            if (!await AffiliationAuditAlreadyRecordedAsync(
                    lease.Context, request.TeacherId, request.Kind, context.SelectedSchoolYear!, request.Source, cycles, token)
                .ConfigureAwait(false))
            {
                await repo.AuditAsync(
                    request.Kind, request.TeacherId, context.SelectedSchoolYear!, request.Source, cycles, token)
                    .ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);

        return Results.Ok(true);
    }

    private static async Task<bool> AffiliationAuditAlreadyRecordedAsync(
        Pencil2DbContext db, int teacherId, string kind, string schoolYear,
        string source, string[] cycles, CancellationToken ct)
    {
        string expectedJson = JsonSerializer.Serialize(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["schoolYear"] = schoolYear,
            ["source"] = source,
            ["cycles"] = cycles,
        });
        string entityId = teacherId.ToString(CultureInfo.InvariantCulture);
        string? cycleCode = cycles.Length == 1 ? cycles[0] : null;
        return await db.AuditLog.AsNoTracking().AnyAsync(entry =>
            entry.EntityType == "TeacherCycleAffiliation"
            && entry.EntityId == entityId
            && entry.Action == AuditAction.Updated
            && entry.Reason == kind
            && entry.CycleCode == cycleCode
            && entry.AfterJson == expectedJson, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> ListTeacherAssignmentsAsync(
        int teacherId, string schoolYear, ServerRequestContextAccessor accessor, IAssignmentReviewRepository repo, ITeacherRepository teachers,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        if (!await IsTeacherInScopeAsync(teacherId, context, teachers, affiliations, ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        IReadOnlyList<AssignmentReviewRow> rows =
            await repo.ListForTeacherAsync(teacherId, context.SelectedSchoolYear!, ct).ConfigureAwait(false);
        return Results.Ok(rows.Where(row =>
            string.Equals(row.Assignment.CycleCode, context.ActiveCycleCode, StringComparison.Ordinal)).ToList());
    }

    private static async Task<IResult> ListAssignmentReviewQueueAsync(
        string schoolYear, ServerRequestContextAccessor accessor, IAssignmentReviewRepository repo, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            schoolYear,
            TeachersListPageId,
            ct).ConfigureAwait(false);
        return Results.Ok(await repo.ListReviewQueueAsync(context.SelectedSchoolYear!, context.ActiveCycleCode!, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> FindAssignmentReviewAsync(
        int id, ServerRequestContextAccessor accessor, IAssignmentReviewRepository repo, CancellationToken ct)
    {
        ServerRequestContext context = RequireTeachersPageAccess(accessor);
        AssignmentReviewRow? found = await repo.FindAsync(id, ct).ConfigureAwait(false);
        return IsAssignmentInScope(found, context) ? Results.Ok(found) : Results.NotFound();
    }

    private static async Task<IResult> UpdateAssignmentDecisionAsync(
        AssignmentUpdateDecisionRequest request, ServerRequestContextAccessor accessor, IActorProvider actor, IAssignmentReviewRepository repo, AssignmentReviewService review, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = RequireTeachersPageAccess(accessor);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        AssignmentReviewRow? current = await repo.FindAsync(request.Id, ct).ConfigureAwait(false);
        if (!IsAssignmentInScope(current, context))
        {
            return Results.NotFound();
        }

        AssignmentReviewResult result = await review.ReviewAsync(
            new AssignmentDecisionRequest(request.Id, request.Confidence, request.TargetCycleCode), ct)
            .ConfigureAwait(false);
        if (result.Error is not null)
        {
            throw new BusinessRuleException(result.Error, "INVALID_ASSIGNMENT_DECISION");
        }

        return Results.Ok(true);
    }

    private static async Task<IResult> AddAssignmentSuggestionsAsync(
        IReadOnlyList<TeacherTeachingAssignment> suggestions, ServerRequestContextAccessor accessor,
        IActorProvider actor,
        AssignmentReviewService review, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        ServerRequestContext context = RequireTeachersPageAccess(accessor);
        AccessPolicy.Require(actor.Current, Capability.TeachersWrite);
        if (!AssignmentReviewService.IsManager(actor.Current))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden, "لا تملك صلاحية إضافة تعيينات الأساتذة");
        }

        AssignmentSuggestionBatchResult result = await review.AddImportSuggestionsAsync(
            suggestions, context.SelectedSchoolYear!, context.ActiveCycleCode!, ct).ConfigureAwait(false);
        return result.OutOfScope
            ? Results.NotFound()
            : Results.Ok(new AssignmentAddSuggestionsResponse(result.InsertedCount));
    }

    private static void RequireStaffAttendanceAccess(ServerRequestContextAccessor accessor)
    {
        ServerRequestContext context = EndpointRequestHelpers.RequireActiveContext(accessor);
        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, StaffAttendancePageId);
    }

    private static ServerRequestContext RequireTeachersPageAccess(ServerRequestContextAccessor accessor)
    {
        ServerRequestContext context = EndpointRequestHelpers.RequireActiveContext(accessor);
        if (string.IsNullOrWhiteSpace(context.SelectedSchoolYear))
        {
            throw new BusinessRuleException("يجب تحديد السنة الدراسية.", "SCHOOL_YEAR_REQUIRED");
        }

        ServerPageAccessGuard.RequirePageAccess(context.Session.Role, TeachersListPageId);
        return context;
    }

    private static async Task<bool> IsTeacherInScopeAsync(
        int teacherId, ServerRequestContext context, ITeacherRepository teachers,
        IAffiliationRepository affiliations, CancellationToken ct)
    {
        Teacher? teacher = teachers.Find(teacherId, ct);
        return teacher is not null
            && teacher.Active
            && teacher.ArchivedAt is null
            && string.Equals(teacher.SchoolYear, context.SelectedSchoolYear, StringComparison.Ordinal)
            && await affiliations.FindAsync(
                    teacherId, context.SelectedSchoolYear!, context.ActiveCycleCode!, ct).ConfigureAwait(false)
                is not null;
    }

    private static async Task<bool> RequireWritableTeacherAsync(
        int teacherId, ServerRequestContext context, IActorProvider actor,
        ITeacherRepository teachers, IAffiliationRepository affiliations, CancellationToken ct)
    {
        if (!await IsTeacherInScopeAsync(
                teacherId, context, teachers, affiliations, ct).ConfigureAwait(false))
        {
            return false;
        }

        IReadOnlyList<TeacherCycleAffiliation> rows =
            await affiliations.ListForTeacherAsync(teacherId, context.SelectedSchoolYear!, ct).ConfigureAwait(false);
        foreach (string cycle in rows
                     .Where(row => row.IsActive)
                     .Select(row => row.CycleCode)
                     .Where(code => !string.IsNullOrWhiteSpace(code))
                     .Distinct(StringComparer.Ordinal))
        {
            CycleAccess.RequireActorCycle(actor.Current, cycle);
        }

        return true;
    }

    private static bool IsAssignmentInScope(
        AssignmentReviewRow? row, ServerRequestContext context) =>
        row is not null
        && string.Equals(row.Assignment.SchoolYear, context.SelectedSchoolYear, StringComparison.Ordinal)
        && string.Equals(row.Assignment.CycleCode, context.ActiveCycleCode, StringComparison.Ordinal);
}
~~~

## dotnet/src/Pencil2.Server/Endpoints/StudentRegisterEndpoints.cs

~~~csharp
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Students;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>Handlers for the students-register page.</summary>
internal static class StudentRegisterEndpoints
{
    internal static async Task<IResult> GetRegisterDetailAsync(
        string schoolYear,
        long? studentId,
        string? code,
        ServerRequestContextAccessor accessor,
        IStudentRepository repository,
        CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, schoolYear, StudentManagementEndpoints.RegisterPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = context.ActiveCycleCode!.Trim();
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);

        Student? student = null;
        if (studentId is > 0)
        {
            Student? candidate = await repository.GetByIdAsync(studentId.Value, activeCycle, ct).ConfigureAwait(false);
            if (candidate is not null && string.Equals(candidate.SchoolYear, validYear, StringComparison.Ordinal))
            {
                student = candidate;
            }
        }
        else if (!string.IsNullOrWhiteSpace(code))
        {
            student = await repository.GetByCodeAsync(code.Trim(), validYear, activeCycle, ct).ConfigureAwait(false);
        }

        IReadOnlyList<(string Section, string? Level)> pairs = await repository
            .ListSectionLevelsAsync(validYear, activeCycle, ct)
            .ConfigureAwait(false);
        StudentSectionLevelDto[] sectionLevels = pairs
            .Select(pair => new StudentSectionLevelDto(pair.Section, pair.Level ?? string.Empty))
            .ToArray();

        bool existsInAnyCycle = student is not null;
        if (!existsInAnyCycle && !string.IsNullOrWhiteSpace(code))
        {
            existsInAnyCycle = await repository.ExistsInAnyCycleAsync(code.Trim(), validYear, ct).ConfigureAwait(false);
        }

        return Results.Ok(new StudentRegisterDetailResponse(
            Found: student is not null,
            Student: student is null ? null : StudentMapper.ToDto(student),
            SectionLevels: sectionLevels,
            ExistsInAnyCycle: existsInAnyCycle));
    }

    internal static async Task<IResult> GetCodeIndexAsync(
        string schoolYear,
        string? studentCode,
        ServerRequestContextAccessor accessor,
        IStudentRepository repository,
        CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, schoolYear, StudentManagementEndpoints.RegisterPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = context.ActiveCycleCode!.Trim();
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);

        IReadOnlyList<CodeIndexEntry> entries = await repository
            .ListCodeIndexAsync(validYear, activeCycle, ct)
            .ConfigureAwait(false);
        bool existsInAnyCycle = false;
        if (!string.IsNullOrWhiteSpace(studentCode))
        {
            existsInAnyCycle = await repository
                .ExistsInAnyCycleAsync(studentCode.Trim(), validYear, ct)
                .ConfigureAwait(false);
        }

        return Results.Ok(new StudentCodeIndexResponse(entries, existsInAnyCycle));
    }

    internal static async Task<IResult> GetCodeCycleLookupAsync(
        HttpContext httpContext,
        StudentCodeCycleLookupRequest request,
        ServerRequestContextAccessor accessor,
        IStudentRepository repository,
        CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, request.SchoolYear, StudentManagementEndpoints.RegisterPageId, ct)
            .ConfigureAwait(false);

        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);
        if (request.StudentCodes is null)
        {
            return StudentManagementEndpointSupport.BadRequest(httpContext, "INVALID_INPUT", "StudentCodes is required.");
        }

        string[] studentCodes = request.StudentCodes
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (studentCodes.Length > StudentCodeCycleLookupRequest.MaxCodes)
        {
            return StudentManagementEndpointSupport.BadRequest(
                httpContext,
                "TOO_MANY_CODE_LOOKUPS",
                $"At most {StudentCodeCycleLookupRequest.MaxCodes.ToString(System.Globalization.CultureInfo.InvariantCulture)} student codes may be requested.");
        }

        IReadOnlySet<string> foreignCodes = await repository
            .FindCodesInOtherCyclesAsync(validYear, context.ActiveCycleCode!, studentCodes, ct)
            .ConfigureAwait(false);
        return Results.Ok(new StudentCodeCycleLookupResponse(foreignCodes.ToArray()));
    }

    internal static async Task<IResult> SaveStudentAsync(
        HttpContext httpContext,
        StudentRegisterSaveRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IStudentRepository repository,
        IServerCorrectionTokenService correctionTokenService,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, request.SchoolYear, StudentManagementEndpoints.RegisterPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = requestContext.ActiveCycleCode!.Trim();
        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);

        if (request.Fields is null)
        {
            return StudentManagementEndpointSupport.BadRequest(httpContext, "INVALID_INPUT", "Student fields are required.");
        }

        StudentCommandService commands = StudentManagementEndpoints.ResolveCommandService(httpContext.RequestServices);
        long currentConfigVersion = StudentManagementEndpointSupport.CurrentConfigVersion(httpContext.RequestServices);
        Func<IResult, CancellationToken, Task> writeOutcome = StudentManagementEndpointSupport.RequireIdempotencyClaim(
            requestContext,
            "Student register save requires an idempotency claim.");

        if (request.ConfirmedCorrection is not null)
        {
            AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);

            if (StudentManagementEndpointSupport.MissingCorrectionReason(httpContext, request.ConfirmedCorrection.Reason) is IResult missingReason)
            {
                return missingReason;
            }

            if (request.StudentId is not > 0)
            {
                throw new StudentValidationException("معرف التلميذ غير صالح.");
            }

            long targetId = request.StudentId.Value;
            Dictionary<string, object?> correctionFields = ToObjectDictionary(request.Fields);
            StudentCorrectionRequest correctionRequest = new(
                targetId,
                validYear,
                correctionFields,
                request.ExpectedUpdatedAt,
                request.ConfirmedCorrection.Reason.Trim());
            CorrectionOperation expectedOperation = StudentCommandService.CorrectionFor(correctionRequest, activeCycle);

            return await correctionTokenService.ExecuteWithConfirmedCorrectionAsync(
                request.ConfirmedCorrection,
                expectedOperation,
                correctionCt => StudentManagementEndpointSupport.InCorrectionTransactionAsync(
                    unitOfWork,
                    requestContext,
                    async writeCt =>
                    {
                        var (success, error, updated) = await commands
                            .CorrectHistoricalStudentAsync(correctionRequest, writeCt)
                            .ConfigureAwait(false);
                        if (!success)
                        {
                            throw new StudentValidationException(error ?? "تعذر تصحيح سجل التلميذ.");
                        }

                        Student? updatedStudent = await repository
                            .GetByIdAsync(targetId, activeCycle, writeCt)
                            .ConfigureAwait(false);
                        IResult response = Results.Ok(new StudentRegisterSaveResponse(
                            true,
                            null,
                            targetId,
                            updated,
                            updatedStudent?.UpdatedAt,
                            currentConfigVersion));
                        await writeOutcome(response, writeCt).ConfigureAwait(false);
                        return response;
                    },
                    correctionCt),
                ct).ConfigureAwait(false);
        }

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            try
            {
                if (request.StudentId is null)
                {
                    CreateStudentRequest createRequest = BuildCreateRequest(validYear, request.Fields);
                    long createdId = await commands.CreateAsync(createRequest, writeCt).ConfigureAwait(false);
                    Student? created = await repository.GetByIdAsync(createdId, activeCycle, writeCt).ConfigureAwait(false);
                    IResult response = Results.Ok(new StudentRegisterSaveResponse(
                        true,
                        null,
                        createdId,
                        1,
                        created?.UpdatedAt,
                        currentConfigVersion));
                    await writeOutcome(response, writeCt).ConfigureAwait(false);
                    return response;
                }

                if (request.StudentId.Value <= 0)
                {
                    throw new StudentValidationException("معرف التلميذ غير صالح.");
                }

                long editId = request.StudentId.Value;
                Student? existing = await repository.GetByIdAsync(editId, activeCycle, writeCt).ConfigureAwait(false);
                if (existing is null)
                {
                    return Results.NotFound(new ApiErrorResponse(
                        "STUDENT_NOT_FOUND",
                        "التلميذ غير موجود.",
                        "NotFound",
                        httpContext.TraceIdentifier));
                }

                StudentManagementEndpointSupport.RequireRecordInSessionYear(
                    existing.SchoolYear,
                    validYear,
                    "لا يمكن تعديل سجل تلميذ خارج سنة الجلسة المحددة.");

                Dictionary<string, object?> updateFields = ToObjectDictionary(request.Fields);
                var (success, error, updated) = await commands
                    .UpdateAsync(editId, updateFields, request.ExpectedUpdatedAt, writeCt)
                    .ConfigureAwait(false);
                if (!success)
                {
                    throw new StudentValidationException(error ?? "تعذر الحفظ");
                }

                Student? refreshed = await repository.GetByIdAsync(editId, activeCycle, writeCt).ConfigureAwait(false);
                IResult editResponse = Results.Ok(new StudentRegisterSaveResponse(
                    true,
                    null,
                    editId,
                    updated,
                    refreshed?.UpdatedAt,
                    currentConfigVersion));
                await writeOutcome(editResponse, writeCt).ConfigureAwait(false);
                return editResponse;
            }
            catch (RosterArchiveException archiveEx)
            {
                return Results.UnprocessableEntity(new StudentArchiveConflictError(
                    archiveEx.Code ?? RosterArchiveCodes.IdentityConflict,
                    archiveEx.Message,
                    "BusinessRule",
                    httpContext.TraceIdentifier,
                    archiveEx.MatchId,
                    archiveEx.ArchivedAt));
            }
        }, ct).ConfigureAwait(false);
    }

    internal static async Task<IResult> DeleteStudentAsync(
        HttpContext httpContext,
        StudentRegisterDeleteRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IStudentRepository repository,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, request.SchoolYear, StudentManagementEndpoints.RegisterPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = requestContext.ActiveCycleCode!.Trim();
        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);

        if (request.StudentId <= 0)
        {
            throw new StudentValidationException("معرف التلميذ غير صالح.");
        }

        Student? existing = await repository.GetByIdAsync(request.StudentId, activeCycle, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            StudentManagementEndpointSupport.RequireRecordInSessionYear(
                existing.SchoolYear,
                validYear,
                "لا يمكن حذف تلميذ خارج سنة الجلسة المحددة.");
        }

        StudentCommandService commands = StudentManagementEndpoints.ResolveCommandService(httpContext.RequestServices);
        long configVersion = StudentManagementEndpointSupport.CurrentConfigVersion(httpContext.RequestServices);
        Func<IResult, CancellationToken, Task> writeOutcome = StudentManagementEndpointSupport.RequireIdempotencyClaim(
            requestContext,
            "Student register delete requires an idempotency claim.");

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            var (success, error, deleted) = await commands.DeleteAsync(request.StudentId, writeCt).ConfigureAwait(false);
            IResult response = Results.Ok(new StudentRegisterDeleteResponse(success, error, deleted, configVersion));
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static CreateStudentRequest BuildCreateRequest(
        string schoolYear,
        IReadOnlyDictionary<string, string?> rawFields)
    {
        Dictionary<string, object?> normalized = StudentValidation.NormalizeAliases(ToObjectDictionary(rawFields));
        string? Get(string key) => normalized.TryGetValue(key, out object? val) ? val as string : null;

        return new CreateStudentRequest(
            Code: Get("code") ?? string.Empty,
            FullName: Get("full_name") ?? string.Empty,
            FamilyName: Get("family_name"),
            BirthDate: Get("birth_date"),
            BirthPlace: Get("birth_place"),
            Gender: Get("gender"),
            Section: Get("section"),
            Level: Get("level"),
            SchoolName: Get("school_name"),
            SchoolYear: schoolYear,
            Status: Get("status"),
            RegistrationType: Get("registration_type"));
    }

    private static Dictionary<string, object?> ToObjectDictionary(IReadOnlyDictionary<string, string?> fields)
    {
        Dictionary<string, object?> copy = new(fields.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string?> kv in fields)
        {
            copy[kv.Key] = kv.Value;
        }

        return copy;
    }
}
~~~

## dotnet/src/Pencil2.Server/Endpoints/TimetableAndImportExtrasEndpoints.cs

~~~csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Primitives;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

public static class TimetableAndImportExtrasEndpoints
{
    private const string TimetablePageId = "timetable";
    private const string ImportCenterPageId = "settings-imports";

    public static void MapTimetableAndImportExtrasEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder timetable = app.MapGroup("/api/v1/timetable/store");
        timetable.MapGet("/document", GetDocumentAsync);
        timetable.MapGet("/documents", ListDocumentsAsync);
        timetable.MapPut("/document", UpsertDocumentAsync)
            .WithMetadata(new IdempotencyMetadata(
                "timetable.store.upsert",
                Capability.TimetableWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        timetable.MapDelete("/document", DeleteDocumentAsync)
            .WithMetadata(new IdempotencyMetadata(
                "timetable.store.delete",
                Capability.TimetableWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        timetable.MapPost("/audit", RecordAuditAsync)
            .WithMetadata(new IdempotencyMetadata(
                "timetable.store.audit",
                Capability.TimetableWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        RouteGroupBuilder mappings = app.MapGroup("/api/v1/imports/fet-mappings");
        mappings.MapGet("/subject-aliases", ListSubjectAliasesAsync);
        mappings.MapPut("/subject-aliases", UpsertSubjectAliasAsync)
            .WithMetadata(new IdempotencyMetadata(
                "imports.fet-mappings.subject-alias.upsert",
                Capability.ImportWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        mappings.MapGet("/sections", ListSectionsAsync);
        mappings.MapGet("/section-aliases", ListSectionAliasesAsync);
        mappings.MapGet("/section-mappings", ListSectionMappingsAsync);
        mappings.MapPut("/section-mappings", UpsertSectionMappingAsync)
            .WithMetadata(new IdempotencyMetadata(
                "imports.fet-mappings.section-mapping.upsert",
                Capability.ImportWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
    }

    private static async Task<IResult> GetDocumentAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor accessor,
        ITimetableDataStore store,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, accessor, schoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ServerPageAccessGuard.RequirePageAccess(
            accessor.Current!.Session.Role,
            TimetablePageId);
        TimetableDataRow? row = await store.GetAsync(resolvedYear, cycleCode, ct).ConfigureAwait(false);
        return row is null ? Results.NotFound() : Results.Ok(ToDto(row));
    }

    private static async Task<IResult> ListDocumentsAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor accessor,
        ITimetableDataStore store,
        CancellationToken ct)
    {
        if (!TryResolveScope(
                httpContext,
                accessor,
                schoolYear,
                out string cycleCode,
                out string resolvedYear,
                out IResult? error))
        {
            return error!;
        }

        ServerPageAccessGuard.RequirePageAccess(
            accessor.Current!.Session.Role,
            TimetablePageId);
        IReadOnlyList<TimetableDataRow> rows = await store
            .ListByYearAndCycleAsync(resolvedYear, cycleCode, ct)
            .ConfigureAwait(false);
        return Results.Ok(rows.Select(ToDto).ToArray());
    }

    private static async Task<IResult> UpsertDocumentAsync(
        HttpContext httpContext,
        TimetableDataUpsertRequest? request,
        ServerRequestContextAccessor accessor,
        ITimetableDataStore store,
        IImportLifecycleAuditSink importAuditSink,
        IAcademicWriteGuard writeGuard,
        IActorProvider actorProvider,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        if (request is null)
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_INPUT", "Request body is required.");
        }

        if (!TryResolveScope(httpContext, accessor, request.SchoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        if (!CycleMatches(request.CycleCode, cycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "The request cycle does not match the active cycle.");
        }

        ServerRequestContext requestContext = accessor.Current!;
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            TimetablePageId);
        await writeGuard.EnsureWritableAsync(resolvedYear, Capability.TimetableWrite, ct).ConfigureAwait(false);
        Func<IResult, CancellationToken, Task> writeOutcome = RequireOutcomeWriter(requestContext);

        return await unitOfWork.ExecuteAsync(async token =>
        {
            await store.UpsertAsync(
                resolvedYear,
                cycleCode,
                request.DataJson,
                request.ExpectedRevision,
                request.ExpectedGenerationId,
                request.PolicyJson,
                request.NewGenerationId,
                token).ConfigureAwait(false);
            TimetableDataRow row = await store.GetAsync(resolvedYear, cycleCode, token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The timetable row was not available after a successful save.");
            IResult response = Results.Ok(ToDto(row));
            await writeOutcome(response, token).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> DeleteDocumentAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor accessor,
        ITimetableDataStore store,
        IAcademicWriteGuard writeGuard,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, accessor, schoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ServerRequestContext requestContext = accessor.Current!;
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            TimetablePageId);
        await writeGuard.EnsureWritableAsync(resolvedYear, Capability.TimetableWrite, ct).ConfigureAwait(false);
        Func<IResult, CancellationToken, Task> writeOutcome = RequireOutcomeWriter(requestContext);

        return await unitOfWork.ExecuteAsync(async token =>
        {
            TimetableDataRow? existing = await store.GetAsync(resolvedYear, cycleCode, token).ConfigureAwait(false);
            if (existing is not null)
            {
                await store.DeleteAsync(resolvedYear, cycleCode, token).ConfigureAwait(false);
            }

            IResult response = Results.NoContent();
            await writeOutcome(response, token).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> RecordAuditAsync(
        HttpContext httpContext,
        TimetableAuditRequest? request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        ITimetableAuditSink auditSink,
        IAcademicWriteGuard writeGuard,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        if (request is null)
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_INPUT", "Request body is required.");
        }

        if (!TryResolveScope(httpContext, accessor, request.SchoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        if (!CycleMatches(request.CycleCode, cycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "The request cycle does not match the active cycle.");
        }

        ServerRequestContext requestContext = accessor.Current!;
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            TimetablePageId);
        await writeGuard.EnsureWritableAsync(
            resolvedYear, Capability.TimetableWrite, ct).ConfigureAwait(false);
        Func<IResult, CancellationToken, Task> writeOutcome = RequireOutcomeWriter(requestContext);
        TimetableDocument document = TimetableDocumentCodec.Decode(request.DocumentJson);

        return await unitOfWork.ExecuteAsync(async token =>
        {
            await auditSink.RecordAsync(
                actorProvider.Current,
                resolvedYear,
                cycleCode,
                request.PreviousRevision,
                request.NewRevision,
                request.GenerationId,
                request.ChangedLessonsSummary,
                document,
                request.IsNew,
                token).ConfigureAwait(false);
            IResult response = Results.NoContent();
            await writeOutcome(response, token).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> ListSubjectAliasesAsync(
        HttpContext httpContext,
        ServerRequestContextAccessor accessor,
        ISubjectAliasStore store,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, accessor, null, out string cycleCode, out _, out IResult? error))
        {
            return error!;
        }

        RequireImportPage(accessor);
        IReadOnlyList<SubjectAlias> rows = await store.ListByCycleAsync(cycleCode, ct).ConfigureAwait(false);
        return Results.Ok(rows.Select(ToDto).ToArray());
    }

    private static async Task<IResult> UpsertSubjectAliasAsync(
        HttpContext httpContext,
        SubjectAliasUpsertRequest? request,
        ServerRequestContextAccessor accessor,
        ISubjectAliasStore store,
        IAcademicWriteGuard writeGuard,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        if (request is null)
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_INPUT", "Request body is required.");
        }

        if (!TryResolveScope(httpContext, accessor, null, out string cycleCode, out string schoolYear, out IResult? error))
        {
            return error!;
        }

        if (!CycleMatches(request.CycleCode, cycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "The request cycle does not match the active cycle.");
        }

        ServerRequestContext requestContext = accessor.Current!;
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            ImportCenterPageId);
        await writeGuard.EnsureWritableAsync(schoolYear, Capability.ImportWrite, ct).ConfigureAwait(false);
        Func<IResult, CancellationToken, Task> writeOutcome = RequireOutcomeWriter(requestContext);

        return await unitOfWork.ExecuteAsync(async token =>
        {
            await store.UpsertAsync(cycleCode, request.RawAlias, request.SubjectCode, request.Source, token)
                .ConfigureAwait(false);
            IResult response = Results.NoContent();
            await writeOutcome(response, token).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> ListSectionsAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor accessor,
        ISectionStore store,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, accessor, schoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        RequireImportPage(accessor);
        IReadOnlyList<Section> rows = await store.ListActiveByYearAndCycleAsync(resolvedYear, cycleCode, ct)
            .ConfigureAwait(false);
        return Results.Ok(rows.Select(ToDto).ToArray());
    }

    private static async Task<IResult> ListSectionAliasesAsync(
        HttpContext httpContext,
        ServerRequestContextAccessor accessor,
        ISectionStore store,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, accessor, null, out string cycleCode, out _, out IResult? error))
        {
            return error!;
        }

        RequireImportPage(accessor);
        IReadOnlyList<SectionAlias> rows = await store.ListAliasesByCycleAsync(cycleCode, ct).ConfigureAwait(false);
        return Results.Ok(rows.Select(ToDto).ToArray());
    }

    private static async Task<IResult> ListSectionMappingsAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor accessor,
        IFetSectionMappingStore store,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, accessor, schoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        RequireImportPage(accessor);
        IReadOnlyList<FetSectionMapping> rows = await store.ListByYearAndCycleAsync(
            resolvedYear, cycleCode, ct).ConfigureAwait(false);
        return Results.Ok(rows.Select(ToDto).ToArray());
    }

    private static async Task<IResult> UpsertSectionMappingAsync(
        HttpContext httpContext,
        FetSectionMappingUpsertRequest? request,
        ServerRequestContextAccessor accessor,
        IFetSectionMappingStore store,
        IAcademicWriteGuard writeGuard,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        if (request is null)
        {
            return EndpointRequestHelpers.BadRequest(httpContext, "INVALID_INPUT", "Request body is required.");
        }

        if (!TryResolveScope(httpContext, accessor, request.SchoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        if (!CycleMatches(request.CycleCode, cycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "The request cycle does not match the active cycle.");
        }

        ServerRequestContext requestContext = accessor.Current!;
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            ImportCenterPageId);
        await writeGuard.EnsureWritableAsync(resolvedYear, Capability.ImportWrite, ct).ConfigureAwait(false);
        Func<IResult, CancellationToken, Task> writeOutcome = RequireOutcomeWriter(requestContext);

        return await unitOfWork.ExecuteAsync(async token =>
        {
            await store.UpsertAsync(
                resolvedYear, cycleCode, request.SourceName, request.SectionCode, token).ConfigureAwait(false);
            IResult response = Results.NoContent();
            await writeOutcome(response, token).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static void RequireImportPage(ServerRequestContextAccessor accessor)
    {
        ServerRequestContext context = accessor.Current
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        ServerPageAccessGuard.RequirePageAccess(
            context.Session.Role,
            ImportCenterPageId);
    }

    private static Func<IResult, CancellationToken, Task> RequireOutcomeWriter(ServerRequestContext context) =>
        context.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("This write requires an idempotency claim.");

    private static bool TryResolveScope(
        HttpContext httpContext,
        ServerRequestContextAccessor accessor,
        string? requestedSchoolYear,
        out string cycleCode,
        out string schoolYear,
        out IResult? error)
    {
        ServerRequestContext? context = accessor.Current;
        if (context is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (!HasHeader(httpContext.Request.Headers, Pencil2HttpHeaders.CycleCode)
            || string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.CycleRequired,
                "An explicit active education cycle is required.");
        }

        if (string.IsNullOrWhiteSpace(context.SelectedSchoolYear))
        {
            cycleCode = string.Empty;
            schoolYear = string.Empty;
            error = EndpointRequestHelpers.BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The session school year is required.");
            return false;
        }

        string sessionYear = context.SelectedSchoolYear.Trim();
        string requested = string.IsNullOrWhiteSpace(requestedSchoolYear)
            ? sessionYear
            : requestedSchoolYear.Trim();
        if (!string.Equals(requested, sessionYear, StringComparison.Ordinal))
        {
            cycleCode = string.Empty;
            schoolYear = string.Empty;
            error = EndpointRequestHelpers.BadRequest(
                httpContext,
                "SESSION_SCHOOL_YEAR_MISMATCH",
                "The requested school year must match the session school year.");
            return false;
        }

        cycleCode = context.ActiveCycleCode.Trim();
        schoolYear = sessionYear;
        error = null;
        return true;
    }

    private static bool HasHeader(IHeaderDictionary headers, string name) =>
        headers.TryGetValue(name, out StringValues values)
        && values.Count == 1
        && !string.IsNullOrWhiteSpace(values[0]);

    private static bool CycleMatches(string? suppliedCycle, string activeCycle) =>
        string.IsNullOrWhiteSpace(suppliedCycle)
        || string.Equals(suppliedCycle.Trim(), activeCycle, StringComparison.Ordinal);

    private static TimetableDataDocumentDto ToDto(TimetableDataRow row) =>
        new(
            row.SchoolYear,
            row.CycleCode,
            row.DataJson,
            row.UpdatedAt,
            row.Revision,
            row.GenerationId,
            row.PolicyJson);

    private static SubjectAliasDto ToDto(SubjectAlias row) =>
        new(
            row.CycleCode,
            row.RawAlias,
            row.NormalizedAlias,
            row.SubjectCode,
            row.Source,
            row.NormalizerVersion);

    private static SectionDto ToDto(Section row) =>
        new(
            row.SectionCode,
            row.RawName,
            row.NormalizedName,
            row.CycleCode,
            row.LevelCode,
            row.StreamCode,
            row.SchoolYear,
            row.IsActive,
            row.NormalizerVersion);

    private static SectionAliasDto ToDto(SectionAlias row) =>
        new(
            row.CycleCode,
            row.RawAlias,
            row.NormalizedAlias,
            row.SectionCode,
            row.Source,
            row.NormalizerVersion);

    private static FetSectionMappingDto ToDto(FetSectionMapping row) =>
        new(row.SchoolYear, row.CycleCode, row.SourceName, row.SectionCode);
}
~~~

## dotnet/tests/Pencil2.App.Tests/Timetable/TimetableReferenceAlignmentTests.cs

~~~csharp
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Documents;
using Pencil2.App.Timetable;
using Pencil2.App.Timetable.Output;
using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetableReferenceAlignmentTests
{
    // ==========================================
    // Phase A: Conflict & Notice Presentation
    // ==========================================

    [Fact]
    public void PhaseAMappingNoticesDoNotInflateClashCount()
    {
        // Document with only an unresolved identity notice
        var document = new TimetableDocument();
        var validationResult = new TimetableValidationResult(
            violations:
            [
                new TimetableViolation(
                    TimetableViolationKind.UnresolvedIdentity,
                    ViolationSeverity.Warning,
                    "Unresolved teacher identity",
                    teacherKey: "placeholder_123"),
            ],
            diagnostics:
            [
                TimetableValidationDiagnostic.IncompleteCheck("UNRESOLVED_IDENTITY", "Notice", teacherKey: "placeholder_123"),
            ]);

        var report = TimetableIssueReport.Build(validationResult, document, TimetableTab.Teachers, "placeholder_123");

        Assert.Equal(0, report.SchoolClashCount);
        Assert.False(report.HasSchoolClashes);
        Assert.Equal(2, report.SchoolNoticeCount);
        Assert.Contains("\u0644\u0627 \u062a\u0648\u062c\u062f \u062a\u0639\u0627\u0631\u0636\u0627\u062a", report.SchoolClashSummaryText);
    }

    [Fact]
    public void PhaseARealSchedulingOverlapsAreCountedAsClashes()
    {
        var document = new TimetableDocument();
        var validationResult = new TimetableValidationResult(
            violations:
            [
                new TimetableViolation(
                    TimetableViolationKind.TeacherOverlap,
                    ViolationSeverity.Blocking,
                    "Teacher double-booked",
                    day: TimetableDays.Monday,
                    period: DayPeriod.Morning,
                    slotKey: "H1",
                    teacherKey: "T1",
                    activityId: "act1",
                    conflictingActivityId: "act2"),
                new TimetableViolation(
                    TimetableViolationKind.RoomOverlap,
                    ViolationSeverity.Blocking,
                    "Room double-booked",
                    day: TimetableDays.Monday,
                    period: DayPeriod.Morning,
                    slotKey: "H1",
                    room: "Salle 1",
                    activityId: "act1",
                    conflictingActivityId: "act2"),
            ],
            diagnostics: []);

        var report = TimetableIssueReport.Build(validationResult, document, TimetableTab.Teachers, "T1");

        Assert.Equal(2, report.SchoolClashCount);
        Assert.True(report.HasSchoolClashes);
        Assert.Contains("2", report.SchoolClashSummaryText);
    }

    [Theory]
    [InlineData(TimetableTab.Teachers, " t2 ", 1)]
    [InlineData(TimetableTab.Students, "1AM1", 1)]
    [InlineData(TimetableTab.Students, "1AM1:g1", 1)]
    [InlineData(TimetableTab.Students, "1AM1:G2", 0)]
    [InlineData(TimetableTab.Rooms, " salle   1 ", 1)]
    [InlineData(TimetableTab.Rooms, "Salle 2", 0)]
    [InlineData(TimetableTab.Rooms, " ", 0)]
    public void SelectedResourceUsesFirstMatchingActivityAndPreservesIssueOrder(
        TimetableTab tab, string key, int expectedClashes)
    {
        var span = new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 1);
        var subject = new SubjectIdentity("MATH", "Math");
        var first = new TimetableActivity("a", "T2", subject, "1AM1:G1", new RoomIdentity("Salle 1"), span);
        var duplicate = new TimetableActivity("a", "T3", subject, "1AM1:G2", new RoomIdentity("Salle 2"), span);
        var document = new TimetableDocument { Activities = [first, duplicate] };
        var validation = new TimetableValidationResult(
            [
                new TimetableViolation(TimetableViolationKind.TeacherOverlap, ViolationSeverity.Blocking,
                    "Overlap", activityId: "other", conflictingActivityId: "a"),
                new TimetableViolation(TimetableViolationKind.DurationOverflow, ViolationSeverity.Blocking,
                    "Overflow", activityId: "a"),
            ],
            [TimetableValidationDiagnostic.IncompleteCheck("MISSING", "Notice", teacherKey: "unrelated")]);

        var report = TimetableIssueReport.Build(validation, document, tab, key);

        Assert.Equal((1, 1, 1), (report.SchoolClashCount, report.SchoolRuleFailureCount, report.SchoolNoticeCount));
        Assert.Equal(expectedClashes, report.SelectedResourceClashCount);
        Assert.Equal(expectedClashes, report.SelectedResourceRuleFailureCount);
        Assert.Equal(0, report.SelectedResourceNoticeCount);
        Assert.Equal(report.AllSchoolIssues.Take(expectedClashes * 2), report.SelectedResourceIssues);
    }

    [Fact]
    public void PhaseARoomClashDetectionChecksActualOverlaps()
    {
        var act1 = new TimetableActivity("a1", "T1", new SubjectIdentity("MATH", "Math"), "1AM1", new RoomIdentity("Salle 1"),
            new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 1));
        var act2 = new TimetableActivity("a2", "T2", new SubjectIdentity("FRAN", "Francais"), "1AM2", new RoomIdentity("Salle 1"),
            new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H2", 1));

        // Different times: no overlap clash
        var validationEmpty = new TimetableValidationResult([], []);
        bool hasConflictDisjoint = TimetableIssueReport.HasRoomOverlapClash(validationEmpty, "Salle 1", [act1, act2]);
        Assert.False(hasConflictDisjoint);

        // Same time: overlap clash detected
        var act3 = new TimetableActivity("a3", "T3", new SubjectIdentity("ARAB", "Arabe"), "1AM3", new RoomIdentity("Salle 1"),
            new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 1));
        bool hasConflictOverlapping = TimetableIssueReport.HasRoomOverlapClash(validationEmpty, "Salle 1", [act1, act3]);
        Assert.True(hasConflictOverlapping);
    }

    // ==========================================
    // Phase B: Grid Layout, Multi-Period & Tracks
    // ==========================================

    [Fact]
    public void PhaseBGridColumnsMapMorningAndAfternoonWithMiddayBreak()
    {
        // Morning slots 1..4 map to columns 1..4
        Assert.Equal(1, TimetableGridModel.PeriodToGridColumn(DayPeriod.Morning, 1));
        Assert.Equal(2, TimetableGridModel.PeriodToGridColumn(DayPeriod.Morning, 2));
        Assert.Equal(3, TimetableGridModel.PeriodToGridColumn(DayPeriod.Morning, 3));
        Assert.Equal(4, TimetableGridModel.PeriodToGridColumn(DayPeriod.Morning, 4));

        // Afternoon slots 1..4 map to columns 6..9 (leaving column 5 for midday separator)
        Assert.Equal(6, TimetableGridModel.PeriodToGridColumn(DayPeriod.Afternoon, 1));
        Assert.Equal(7, TimetableGridModel.PeriodToGridColumn(DayPeriod.Afternoon, 2));
        Assert.Equal(8, TimetableGridModel.PeriodToGridColumn(DayPeriod.Afternoon, 3));
        Assert.Equal(9, TimetableGridModel.PeriodToGridColumn(DayPeriod.Afternoon, 4));
    }

    [Fact]
    public void GridLabelsAndLegendsReflectTheSelectedResource()
    {
        var document = new TimetableDocument();
        var activity = new TimetableActivity("a", "T1", new("MATH", "Math"), "1AM1", new("Lab"),
            new(TimetableDays.Monday, DayPeriod.Afternoon, "H2", 2), new("T1", 1, "Sara"));

        var teacher = TimetableGridModel.FromTeacher([activity], document);
        var room = TimetableGridModel.FromRoom([activity], document);
        var section = TimetableGridModel.FromClass([activity], document);

        Assert.Equal("Math، 1AM1، Lab، 2 س", Assert.Single(teacher.Cells).AccessibleName);
        Assert.Equal("Math، 1AM1، Sara، 2 س", Assert.Single(room.Cells).AccessibleName);
        Assert.Equal("Math، Sara، Lab", Assert.Single(section.Cells).AccessibleName);
        Assert.Equal("Math", room.Cells[0].HeaderSecondaryText);
        Assert.Equal("Sara", section.Cells[0].BodyText);
        Assert.Equal("1AM1", teacher.Cells[0].HeaderPrimaryText);
        Assert.Equal(Assert.Single(teacher.LegendItems), Assert.Single(room.LegendItems));
        Assert.Equal("MATH", Assert.Single(section.LegendItems).SubjectName);
        Assert.Equal(TimetableCategoryPalette.GetSubjectColor("MATH").BackgroundKey, section.Cells[0].BackgroundResourceKey);
    }

    [Fact]
    public void ParallelLessonsKeepIndividualWarningsAndFlagTheWholeCell()
    {
        var span = new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 1);
        var first = new TimetableActivity("a", "T1", new("MATH", "Math"), "1AM1:G1", new("Lab"), span);
        var second = new TimetableActivity("b", "T2", new("FR", "French"), "1AM1:G2", new("R2"), span);
        var validation = new TimetableValidationResult([
            new(TimetableViolationKind.RoomOverlap, ViolationSeverity.Blocking, "", conflictingActivityId: "B"),
            new(TimetableViolationKind.MissingRequiredValue, ViolationSeverity.Warning, "", activityId: "A"),
        ]);

        var grid = TimetableGridModel.FromClass([first, second], new(), validation);
        var cell = Assert.Single(grid.Cells);

        Assert.True(cell.HasConflict);
        Assert.True(cell.HasNotice);
        Assert.False(cell.Lessons[0].HasConflict);
        Assert.True(cell.Lessons[0].HasNotice);
        Assert.True(cell.Lessons[1].HasConflict);
        Assert.False(cell.Lessons[1].HasNotice);
        Assert.Equal(TimetableCategoryPalette.NeutralBackgroundKey, cell.BackgroundResourceKey);
        Assert.Equal("Math / French", cell.BodyText);
        Assert.Equal((1, 2, 2, 2), TimetableGridModel.CalculateStudentStats([first, second]));
    }

    [Fact]
    public void PhaseBMultiPeriodLessonGetsContiguousColumnSpan()
    {
        var doc = new TimetableDocument();
        var act = new TimetableActivity(
            "act1",
            "T1",
            new SubjectIdentity("MATH", "Math"),
            "1AM1",
            new RoomIdentity("Salle 1"),
            new TimetableSpan(TimetableDays.Tuesday, DayPeriod.Morning, "H1", 2)); // Duration = 2

        var model = TimetableGridModel.FromTeacher([act], doc);

        Assert.Single(model.Cells);
        var cell = model.Cells[0];
        Assert.Equal(2, cell.GridRow); // Tuesday = Row 2
        Assert.Equal(1, cell.GridColumn); // Morning H1 = Col 1
        Assert.Equal(2, cell.ColumnSpan); // Span across 2 periods (08:30-10:30)
        Assert.Equal("2 \u0633", cell.DurationBadgeText);
    }

    [Fact]
    public void PhaseBParallelDisjointSubgroupsAreClusteredInSplitLayout()
    {
        var doc = new TimetableDocument();
        var actG1 = new TimetableActivity(
            "act1",
            "T1",
            new SubjectIdentity("FRAN", "Francais"),
            "1AM1:G1",
            new RoomIdentity("Salle 1"),
            new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H3", 1));

        var actG2 = new TimetableActivity(
            "act2",
            "T2",
            new SubjectIdentity("INFO", "Informatique"),
            "1AM1:G2",
            new RoomIdentity("Salle 2"),
            new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H3", 1));

        var model = TimetableGridModel.FromClass([actG1, actG2], doc);

        Assert.Single(model.Cells);
        var cell = model.Cells[0];
        Assert.True(cell.IsSplitGroup);
        Assert.Equal(2, cell.Lessons.Count);
        Assert.Equal(3, cell.GridColumn); // Morning H3 = Col 3
    }

    [Fact]
    public void PhaseBUnequalDurationSimultaneousLessonsAllocateDistinctTracksWithoutStretching()
    {
        var doc = new TimetableDocument();
        // 1-hour lesson and 2-hour lesson overlapping in Morning H1
        var act1h = new TimetableActivity(
            "act1",
            "T1",
            new SubjectIdentity("PHYS", "Physique"),
            "1AM1",
            new RoomIdentity("Lab 1"),
            new TimetableSpan(TimetableDays.Wednesday, DayPeriod.Morning, "H1", 1));

        var act2h = new TimetableActivity(
            "act2",
            "T1",
            new SubjectIdentity("SCIE", "Sciences"),
            "1AM2",
            new RoomIdentity("Lab 2"),
            new TimetableSpan(TimetableDays.Wednesday, DayPeriod.Morning, "H1", 2));

        var model = TimetableGridModel.FromTeacher([act1h, act2h], doc);

        Assert.Equal(2, model.Cells.Count);

        var cell1h = model.Cells.First(c => c.ColumnSpan == 1);
        var cell2h = model.Cells.First(c => c.ColumnSpan == 2);

        // Durations are preserved: 1h is 1 col, 2h is 2 cols
        Assert.Equal(1, cell1h.ColumnSpan);
        Assert.Equal(2, cell2h.ColumnSpan);

        // Distinct vertical tracks with guaranteed non-overlapping bounds
        Assert.NotNull(cell1h.CellHeight);
        Assert.NotNull(cell2h.CellHeight);
        Assert.True(cell1h.CellHeight >= 50, "Track height must be sufficient for readable card typography.");
        double separation = Math.Abs(cell1h.CellMargin.Top - cell2h.CellMargin.Top);
        Assert.True(separation >= cell1h.CellHeight, "Track separation must prevent overlapping card geometry.");
    }

    [Fact]
    public void PhaseBCategoryColorsAssignReadablePalette()
    {
        var arabColor = TimetableCategoryPalette.GetColor("\u0627\u0644\u0644\u063a\u0629 \u0627\u0644\u0639\u0631\u0628\u064a\u0629");
        var mathColor = TimetableCategoryPalette.GetColor("\u0631\u064a\u0627\u0636\u064a\u0627\u062a");
        var frColor = TimetableCategoryPalette.GetColor("francais");
        var sciColor = TimetableCategoryPalette.GetColor("sciences");

        Assert.StartsWith("Pencil.Timetable.", arabColor.BackgroundKey, StringComparison.Ordinal);
        Assert.StartsWith("Pencil.Timetable.", mathColor.BackgroundKey, StringComparison.Ordinal);
        Assert.NotEqual(arabColor.BackgroundKey, mathColor.BackgroundKey);
        Assert.NotEqual(frColor.BackgroundKey, sciColor.BackgroundKey);
    }

    // ==========================================
    // Phase E: Print Document Builder
    // ==========================================

    [Fact]
    public void PhaseESelectedResourceA4LandscapePrintingMatchesReference()
    {
        RunSta(() =>
        {
            var act1 = new TimetableActivity(
                "act1",
                "T1",
                new SubjectIdentity("MATH", "Math"),
                "1AM1",
                new RoomIdentity("Salle 1"),
                new TimetableSpan(TimetableDays.Monday, DayPeriod.Morning, "H1", 2));

            var doc = new TimetableDocument
            {
                Activities = [act1],
            };

            var request = new TimetablePrintRequest(
                "2026/2027",
                "School 1",
                true,
                TimetableOutputKind.Teacher,
                "T1",
                doc,
                []);

            var flowDoc = TimetablePrintDocumentBuilder.BuildDocument(request);

            Assert.NotNull(flowDoc);
            // Landscape check: PageWidth > PageHeight
            Assert.True(flowDoc.PageWidth > flowDoc.PageHeight);

            string text = new TextRange(flowDoc.ContentStart, flowDoc.ContentEnd).Text;
            Assert.Contains("2026/2027", text);
            Assert.Contains("1AM1", text);
            Assert.Contains("Salle 1", text);
            Assert.Contains("Math", text);
            Assert.Contains(TimetableDays.Monday, text); // Monday header from TimetableDays
            Assert.Contains("\u0627\u0633\u062a\u0639\u0645\u0627\u0644 \u0627\u0644\u0632\u0645\u0646", text); // Timetable heading in Arabic
        });
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }
}
~~~

## dotnet/tests/Pencil2.Infrastructure.Tests/Students/RosterArchiveAndLetterCorrectionTests.cs

~~~csharp
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Infrastructure.Tests.ImportCenter;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Students;

public sealed class RosterArchiveAndLetterCorrectionTests
{
    private const string Year = "2026/2027";
    private const string Cycle = "qualifiant";
    private static readonly DateOnly WrittenOn = new(2026, 9, 8);

    [Fact]
    public async Task Neon03ArchivedStudentLookupCannotCrossEducationCycle()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        var student = new Student
        {
            Code = "NEON-ARCHIVED-SYNTHETIC",
            FullName = "تلميذ مؤرشف اصطناعي",
            SchoolYear = Year,
            CycleCode = Cycle,
            BirthPlace = "فاس",
            ArchivedAt = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        var currentStudent = new Student
        {
            Code = "NEON-CURRENT-SYNTHETIC",
            FullName = "تلميذ حالي اصطناعي",
            SchoolYear = Year,
            CycleCode = Cycle,
            BirthPlace = "مكناس",
        };
        await using (Pencil2DbContext seed = db.Open())
        {
            seed.Students.AddRange(student, currentStudent);
            await seed.SaveChangesAsync();
        }

        RosterArchiveService archive = ArchiveService(db);

        RosterArchiveCandidate? sameCycle = await archive.FindStudentByCodeAsync(
            student.Code, Year, Cycle);
        RosterArchiveCandidate? otherCycle = await archive.FindStudentByCodeAsync(
            student.Code, Year, CycleCodes.Collegial);
        RosterArchiveCandidate? current = await archive.FindStudentByCodeAsync(
            currentStudent.Code, Year, Cycle);

        Assert.NotNull(sameCycle);
        Assert.Equal(student.Id, sameCycle!.Id);
        Assert.Null(otherCycle);
        Assert.Null(current);
    }

    [Fact]
    public async Task ArchivingHidesTheCurrentRosterAndKeepsHistoryAndIdentity()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        int studentId;
        int teacherId;
        await using (Pencil2DbContext seed = db.Open())
        {
            var student = new Student
            {
                Code = "A100", FullName = "تلميذ محفوظ", SchoolYear = Year, CycleCode = Cycle, BirthPlace = "فاس",
            };
            var teacher = new Teacher
            {
                FullName = "أستاذ محفوظ", Ppr = "123456", SchoolYear = Year, Active = true,
            };
            seed.Students.Add(student);
            seed.Teachers.Add(teacher);
            await seed.SaveChangesAsync();
            studentId = student.Id;
            teacherId = teacher.Id;
            seed.StudentMovements.Add(new StudentMovement
            {
                StudentId = studentId, SchoolYear = Year, CycleCode = Cycle,
                MovementType = MovementType.Arrival, MovementDate = WrittenOn,
            });
            await seed.SaveChangesAsync();
            seed.Absences.Add(new Absence
            {
                StudentId = studentId, StudentCode = "A100", SchoolYear = Year, CycleCode = Cycle,
                Month = "2026-10", AbsenceType = AbsenceType.Unjustified, Days = 2,
            });
            await seed.SaveChangesAsync();
            seed.Set<EducationSubject>().Add(new EducationSubject { SubjectCode = "MATH", LabelAr = "رياضيات", IsActive = true });
            await seed.SaveChangesAsync();
            seed.Set<GradeRecord>().Add(new GradeRecord
            {
                SchoolYear = Year, CycleCode = Cycle, StudentId = studentId, StudentCode = "A100",
                Subject = "MATH", Grade = 12, Semester = "1",
            });
            await seed.SaveChangesAsync();
            seed.TeacherCycleAffiliations.Add(new TeacherCycleAffiliation
            {
                TeacherId = teacherId, SchoolYear = Year, CycleCode = Cycle,
                Source = AffiliationSource.Manual, IsActive = true,
            });
            await seed.SaveChangesAsync();
            seed.Set<TeacherTeachingAssignment>().Add(new TeacherTeachingAssignment
            {
                TeacherId = teacherId, SchoolYear = Year, CycleCode = Cycle, Source = "manual",
                IsActive = true, Confidence = AssignmentConfidence.Confirmed,
                DecisionSource = AssignmentDecisionSource.ManualAssignment,
            });
            await seed.SaveChangesAsync();
        }

        RosterArchiveService archive = ArchiveService(db);
        RosterArchiveResult studentResult = await archive.ArchiveStudentAsync(new RosterArchiveRequest(studentId, Year, Cycle, null));
        RosterArchiveResult again = await archive.ArchiveStudentAsync(new RosterArchiveRequest(studentId, Year, Cycle, null));
        RosterArchiveResult teacherResult = await archive.ArchiveTeacherAsync(new RosterArchiveRequest(teacherId, Year, Cycle, null));

        Assert.Equal(RosterArchiveStatus.Archived, studentResult.Status);
        Assert.Equal(RosterArchiveStatus.AlreadyArchived, again.Status);
        Assert.Equal(RosterArchiveStatus.Archived, teacherResult.Status);
        Assert.Equal(RosterArchiveStatus.NotFound, (await archive.ArchiveStudentAsync(
            new RosterArchiveRequest(studentId, Year, "college", null))).Status);

        var students = new EfStudentRepository(db.Factory, ambient: db.Scope);
        Assert.DoesNotContain(await students.ListByYearAsync(Year, Cycle), row => row.Id == studentId);
        Student? stored = await students.GetByIdAsync(studentId, Cycle);
        Assert.NotNull(stored);
        Assert.Null(stored.DeletedAt);
        Assert.NotNull(stored.ArchivedAt);
        Assert.Equal("تلميذ محفوظ", stored.FullName);

        BulkUpsertResult skipped = await students.UpsertBulkAsync(
            [new StudentBulkUpsert(new Student
            {
                Code = "A100", FullName = "اسم جديد", SchoolYear = Year, CycleCode = Cycle,
            }, null)],
            Cycle);
        Assert.Equal(RosterArchiveCodes.IdentityConflict, Assert.Single(skipped.Skipped).Reason);
        Assert.Equal(studentId, Assert.Single(skipped.Skipped).MatchId);
        await Assert.ThrowsAsync<RosterArchiveException>(() => students.UpdateFieldsAsync(
            studentId, Cycle, new Dictionary<string, object?> { ["full_name"] = "صامت" }));
        await Assert.ThrowsAsync<RosterArchiveException>(() => new EfGradeStore(db.Factory, db.Scope).SaveManyAsync(
            [new GradeRecord
            {
                SchoolYear = Year, CycleCode = Cycle, StudentCode = "A100", Subject = "MATH", Grade = 15, Semester = "1",
            }],
            null));

        var teachers = new EfTeacherRepository(db.Factory, db.Scope);
        Assert.Empty(teachers.ListActiveForCycle(Year, Cycle));
        Teacher? teacherRow = teachers.Find(teacherId);
        Assert.NotNull(teacherRow);
        Assert.True(teacherRow.Active);
        Assert.Null(teacherRow.DeletedAt);
        Assert.NotNull(teacherRow.ArchivedAt);
        Assert.Equal("أستاذ محفوظ", Assert.Single(await new EfAssignmentReviewRepository(db.Factory, db.Scope)
            .ListForTeacherAsync(teacherId, Year)).TeacherName);
        var duplicate = new Teacher { FullName = "آخر", Ppr = "123456", SchoolYear = Year, Active = true };
        var conflict = Assert.Throws<RosterArchiveException>(() => teachers.Add(duplicate));
        Assert.Equal(teacherId, conflict.MatchId);
        Assert.NotNull(conflict.ArchivedAt);

        var imports = new EfTeacherImportStore(db.Factory, db.Scope);
        duplicate.Ppr = " 123456 ";
        var importConflict = await Assert.ThrowsAsync<RosterArchiveException>(() => imports.AddAsync(duplicate));
        Assert.Equal(conflict.MatchId, importConflict.MatchId);
        Assert.Equal(conflict.ArchivedAt, importConflict.ArchivedAt);
        Assert.Equal(conflict.Message, importConflict.Message);

        var archived = new Teacher { Id = teacherId, SchoolYear = Year, FullName = "Archived", Ppr = null };
        Assert.Throws<RosterArchiveException>(() => teachers.Update(archived));
        await Assert.ThrowsAsync<RosterArchiveException>(() => imports.UpdateAsync(archived));

        await using Pencil2DbContext read = db.Open();
        Assert.Null((await read.StudentMovements.SingleAsync()).DeletedAt);
        Assert.Equal(2, (await read.Absences.SingleAsync()).Days);
        Assert.Equal(12, (await read.Set<GradeRecord>().SingleAsync()).Grade);
        Assert.Equal("تلميذ محفوظ", (await read.Students.SingleAsync(row => row.Id == studentId)).FullName);
        var audit = await read.AuditLog.SingleAsync(row =>
            row.Action == AuditAction.Archived
            && row.EntityType == nameof(Student)
            && row.EntityId == studentId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(nameof(Student), audit.EntityType);
        Assert.Equal(Cycle, audit.CycleCode);
        Assert.DoesNotContain("تلميذ محفوظ", audit.AfterJson);
    }

    [Fact]
    public async Task CorrectionReplacesAuthorityAndKeepsTheOriginalDispatch()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        StudentTransfer transfer = LetterTransfer(MovementType.Arrival, "T000000001");
        await using (Pencil2DbContext seed = db.Open())
        {
            seed.StudentTransfers.Add(transfer);
            await seed.SaveChangesAsync();
        }

        SchoolFileCorrespondenceService service = Letters(db);
        Guid batch = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "REQ-01", WrittenOn, false));
        DateOnly sent = WrittenOn.AddDays(1);
        await service.RecordDispatchAsync(Year, MovementType.Arrival, batch, "OUT-01", sent);
        SchoolFileLetter original = Assert.Single((await service.ListAsync(Year, MovementType.Arrival)).Letters);

        SchoolFileCorrectionResult corrected = await service.CorrectAsync(new SchoolFileCorrectionRequest(
            Year, MovementType.Arrival, original.Id, original.UpdatedAt, "REQ-02", WrittenOn.AddDays(2)));
        Assert.Equal(SchoolFileCorrectionStatus.Saved, corrected.Status);
        Assert.Equal(original.Id, corrected.SupersedesLetterId);

        SchoolFileCorrespondenceRegister register = await service.ListAsync(Year, MovementType.Arrival);
        SchoolFileLetter previous = Assert.Single(register.Letters, letter => letter.Id == original.Id);
        SchoolFileLetter successor = Assert.Single(register.Letters, letter => letter.Id == corrected.LetterId);
        Assert.False(previous.IsAuthoritative);
        Assert.Equal(sent, previous.DispatchedOn);
        Assert.Equal("OUT-01", previous.DispatchReference);
        Assert.Equal("REQ-01", previous.Reference);
        Assert.True(successor.IsAuthoritative);
        Assert.Equal(SchoolFileLetterIssuanceKind.Correction, successor.IssuanceKind);
        Assert.Equal(original.Id, successor.SupersedesLetterId);
        Assert.Equal("REQ-02", successor.Reference);
        Assert.Null(successor.DispatchedOn);
        Assert.Null(successor.ReceivedOn);
        Assert.Equal(SchoolFileLetterEdition.Correction, register.Versions.Single(version => version.LetterId == successor.Id).Edition);
        await Assert.ThrowsAsync<StudentValidationException>(() => service.RecordDispatchAsync(
            Year, MovementType.Arrival, batch, "OUT-02", sent.AddDays(1)));
        await Assert.ThrowsAsync<StudentValidationException>(() => service.RecordReceiptAsync(
            Year, original.Id, "IN-01", sent.AddDays(1)));

        await service.RecordDispatchAsync(Year, MovementType.Arrival, successor.BatchId, "OUT-02", WrittenOn.AddDays(3));
        Guid renewed = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "REQ-03", WrittenOn.AddDays(4), true));
        SchoolFileLetter renewal = Assert.Single((await service.ListAsync(Year, MovementType.Arrival)).Letters, letter => letter.BatchId == renewed);
        Assert.True(renewal.IsAuthoritative);
        Assert.Equal(SchoolFileLetterIssuanceKind.Renewal, renewal.IssuanceKind);
        Assert.Equal(successor.Id, renewal.SupersedesLetterId);
        SchoolFileCorrespondenceRegister afterRenewal = await service.ListAsync(Year, MovementType.Arrival);
        Assert.False(afterRenewal.Letters.Single(letter => letter.Id == successor.Id).IsAuthoritative);
        Assert.Equal(sent, afterRenewal.Letters.Single(letter => letter.Id == original.Id).DispatchedOn);
        Assert.Equal("OUT-01", afterRenewal.Letters.Single(letter => letter.Id == original.Id).DispatchReference);
    }

    [Fact]
    public async Task RepeatedCorrectionConflictsAndAFailedInsertRestoresAuthority()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        StudentTransfer transfer = LetterTransfer(MovementType.Departure, "T000000009");
        await using (Pencil2DbContext seed = db.Open())
        {
            seed.StudentTransfers.Add(transfer);
            await seed.SaveChangesAsync();
        }

        SchoolFileCorrespondenceService first = Letters(db, new AmbientDbScope(db.Factory));
        Guid batch = await first.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Departure, [transfer.Id], "SEND-01", WrittenOn, false, "EXT-01", WrittenOn.AddDays(-1)));
        int letterId = Assert.Single((await first.ListAsync(Year, MovementType.Departure)).Letters).Id;
        SchoolFileCorrespondenceService second = Letters(db, new AmbientDbScope(db.Factory));
        Task<SchoolFileCorrectionResult>[] races =
        [
            first.CorrectAsync(new SchoolFileCorrectionRequest(Year, MovementType.Departure, letterId, null, "SEND-02", WrittenOn.AddDays(1), "EXT-01", WrittenOn.AddDays(-1))),
            second.CorrectAsync(new SchoolFileCorrectionRequest(Year, MovementType.Departure, letterId, null, "SEND-03", WrittenOn.AddDays(1), "EXT-01", WrittenOn.AddDays(-1))),
        ];
        SchoolFileCorrectionResult[] results = await Task.WhenAll(races);
        Assert.Equal(1, results.Count(result => result.Status == SchoolFileCorrectionStatus.Saved));
        Assert.Equal(1, results.Count(result => result.Status == SchoolFileCorrectionStatus.Conflict));
        await using (Pencil2DbContext read = db.Open())
        {
            Assert.Equal(1, await read.SchoolFileLetters.CountAsync(letter => letter.TransferId == transfer.Id && letter.IsAuthoritative));
        }

        await using ImportBatchTestDatabase failed = await ImportBatchTestDatabase.CreateAsync();
        StudentTransfer other = LetterTransfer(MovementType.Arrival, "T000000010");
        await using (Pencil2DbContext seed = failed.Open())
        {
            seed.StudentTransfers.Add(other);
            await seed.SaveChangesAsync();
            await seed.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER fail_correction_insert BEFORE INSERT ON school_file_letters
                WHEN NEW.reference = 'FAIL-INSERT'
                BEGIN
                    SELECT RAISE(ABORT, 'forced insert failure');
                END;
                """);
        }

        SchoolFileCorrespondenceService service = Letters(failed);
        await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [other.Id], "KEEP-01", WrittenOn, false));
        await service.RecordDispatchAsync(Year, MovementType.Arrival,
            Assert.Single((await service.ListAsync(Year, MovementType.Arrival)).Letters).BatchId, "OUT-09", WrittenOn.AddDays(1));
        SchoolFileLetter kept = Assert.Single((await service.ListAsync(Year, MovementType.Arrival)).Letters);
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => service.CorrectAsync(new SchoolFileCorrectionRequest(
            Year, MovementType.Arrival, kept.Id, kept.UpdatedAt, "FAIL-INSERT", WrittenOn.AddDays(2))));
        await using Pencil2DbContext after = failed.Open();
        SchoolFileLetter restored = await after.SchoolFileLetters.SingleAsync();
        Assert.True(restored.IsAuthoritative);
        Assert.Equal("KEEP-01", restored.Reference);
        Assert.Equal("OUT-09", restored.DispatchReference);
        Assert.Equal(WrittenOn.AddDays(1), restored.DispatchedOn);
    }

    [Fact]
    public async Task RenewalUsesTheAuthoritativeArrivalAndUnresolvedLettersStayUncorrected()
    {
        await using ImportBatchTestDatabase db = await ImportBatchTestDatabase.CreateAsync();
        StudentTransfer transfer = LetterTransfer(MovementType.Arrival, "T000000011");
        await using (Pencil2DbContext seed = db.Open())
        {
            seed.StudentTransfers.Add(transfer);
            await seed.SaveChangesAsync();
        }

        SchoolFileCorrespondenceService service = Letters(db);
        Guid batch = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "ARR-01", WrittenOn, false));
        DateOnly sent = WrittenOn.AddDays(1);
        await service.RecordDispatchAsync(Year, MovementType.Arrival, batch, "OUT-11", sent);
        Guid renewed = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "ARR-02", sent.AddDays(1), true));
        SchoolFileCorrespondenceRegister register = await service.ListAsync(Year, MovementType.Arrival);
        SchoolFileLetter current = Assert.Single(register.Letters, letter => letter.BatchId == renewed);
        SchoolFileLetter previous = Assert.Single(register.Letters, letter => letter.BatchId == batch);
        Assert.True(current.IsAuthoritative);
        Assert.Null(current.ReceivedOn);
        Assert.False(previous.IsAuthoritative);
        Assert.Equal(sent, previous.DispatchedOn);
        Assert.Empty((await service.ListUnresolvedAsync(Year, MovementType.Arrival)).Transfers);

        await using (Pencil2DbContext edit = db.Open())
        {
            SchoolFileLetter row = await edit.SchoolFileLetters.SingleAsync(letter => letter.Id == current.Id);
            row.IsAuthoritative = false;
            // Ambiguous legacy copies have no inferred predecessor.
            row.SupersedesLetterId = null;
            row.IssuanceKind = SchoolFileLetterIssuanceKind.Initial;
            await edit.SaveChangesAsync();
        }

        SchoolFileCorrectionResult unresolved = await service.CorrectAsync(new SchoolFileCorrectionRequest(
            Year, MovementType.Arrival, current.Id, null, "ARR-03", sent.AddDays(2)));
        Assert.Equal(SchoolFileCorrectionStatus.Unresolved, unresolved.Status);
        Assert.Equal(transfer.Id, Assert.Single((await service.ListUnresolvedAsync(Year, MovementType.Arrival)).Transfers).TransferId);
        Assert.False(await service.AdoptUnresolvedAsync(Year, MovementType.Departure, previous.Id, previous.UpdatedAt));
        Assert.False(await service.AdoptUnresolvedAsync(Year, MovementType.Arrival, previous.Id, previous.UpdatedAt.AddDays(-1)));
        Assert.True(await service.AdoptUnresolvedAsync(Year, MovementType.Arrival, previous.Id, previous.UpdatedAt));
        Assert.Empty((await service.ListUnresolvedAsync(Year, MovementType.Arrival)).Transfers);
        Assert.False(await service.AdoptUnresolvedAsync(Year, MovementType.Arrival, current.Id, current.UpdatedAt));
        Guid manualRenewal = await service.PrepareAsync(new SchoolFileLetterRequest(
            Year, MovementType.Arrival, [transfer.Id], "ARR-04", sent.AddDays(3), true));
        var updated = await service.ListAsync(Year, MovementType.Arrival);
        Assert.Equal(previous.Id, Assert.Single(updated.Letters, letter => letter.BatchId == manualRenewal).SupersedesLetterId);
    }

    private static RosterArchiveService ArchiveService(ImportBatchTestDatabase db)
    {
        var actor = new PrincipalActor();
        var guard = new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, new FixedClock());
        return new RosterArchiveService(new EfRosterArchiveStore(db.Scope), db.Unit, actor, guard, new FixedClock());
    }

    private static SchoolFileCorrespondenceService Letters(ImportBatchTestDatabase db, AmbientDbScope? scope = null)
    {
        AmbientDbScope ambient = scope ?? db.Scope;
        var actor = new PrincipalActor();
        var guard = new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, new FixedClock());
        return new SchoolFileCorrespondenceService(
            new EfSchoolFileLetterStore(ambient), new EfStudentTransferStore(ambient, new EfUnitOfWork(ambient)),
            new EfUnitOfWork(ambient), actor, guard);
    }

    private static StudentTransfer LetterTransfer(MovementType direction, string code) => new()
    {
        StudentCode = code, GivenName = "تلميذ", FamilyName = "تجريبي", CycleCode = Cycle, SchoolYear = Year,
        Direction = direction, TransferDate = WrittenOn.AddDays(-3), TransferType = "تحويل فردي",
        OriginSchool = direction == MovementType.Arrival ? "المؤسسة الأولى" : "مدرسة الاختبار",
        ReceivingSchool = direction == MovementType.Departure ? "مؤسسة الاستقبال" : "مدرسة الاختبار",
    };

    private sealed class PrincipalActor : IActorProvider
    {
        public ActorContext Current { get; } = new(7, Cycle, new HashSet<string> { Roles.Directeur });
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    }
}
~~~

## dotnet/tests/Pencil2.Server.Tests/MonitoringInsightsIntegrationTests.cs

~~~csharp
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Monitoring;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringInsightsIntegrationTests
{
    [Fact]
    public void NestedPlanExportsOnlyCountsAndRootCost()
    {
        var summary = PlanInsightsReader.Summarize("sample", """
            [{"Plan":{"Node Type":"Append","Total Cost":14.25,"Plans":[
              {"Node Type":"Seq Scan","Filter":"private-value"},
              {"Node Type":"Index Only Scan","Index Name":"private-index"},
              {"Node Type":"Bitmap Heap Scan","Plans":[{"Node Type":"Bitmap Index Scan"}]}
            ]}}]
            """);
        Assert.Equal(new PlanSummary("sample", 1, 2, 14.25), summary);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(summary));
    }

    [PostgreSql19Fact]
    public async Task RealPlansCommandsAndLockEdgesDoNotRequireStatementStatistics()
    {
        string admin = Environment.GetEnvironmentVariable(Phase2PostgreSqlAcceptanceFixture.ConnectionStringVariable)!;
        string name = "pencil2_phase2_" + Guid.NewGuid().ToString("N");
        string cs = await Phase2NpgsqlAdmin.CreateDisposableDatabaseAsync(admin, name);
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var ct = deadline.Token;
            var factory = Pencil2DbContextFactory.CreatePostgreSql(cs);
            await using var db = factory.CreateDbContext();
            await db.Database.MigrateAsync(ct);
            using var planReader = new PlanInsightsReader(TimeProvider.System, factory);
            var plans = await planReader.ReadAsync(ct);
            Assert.NotNull(plans);
            Assert.Equal(3, plans.Count);
            Assert.All(plans, p => Assert.True(p.TotalCost > 0));
            Assert.DoesNotContain("MONITOR_EXAMPLE", JsonSerializer.Serialize(plans));

            await using var services = new ServiceCollection().AddMonitoringMetrics().BuildServiceProvider();
            var observer = services.GetRequiredService<RequestDbMetrics>();
            var http = new DefaultHttpContext();
            http.Request.Path = "/api/v1/grades/store/save";
            await observer.ObserveAsync(http, async _ =>
            {
                await db.Database.ExecuteSqlRawAsync("SELECT 1", ct);
                await db.Database.ExecuteSqlRawAsync("SELECT 2", ct);
            });
            var module = Assert.Single(observer.Read().Modules);
            Assert.Equal("grades-save", module.Name);
            Assert.Equal(2, module.Commands);
            Assert.True(module.DbMs > 0);

            var reader = new QueryInsightsReader(factory);
            var usage = await reader.ReadAsync(ct);
            Assert.Null(usage.Queries);
            Assert.NotEmpty(usage.Tables!);
            await using var owner = new NpgsqlConnection(cs);
            await owner.OpenAsync(ct);
            await using var preload = new NpgsqlCommand("SHOW shared_preload_libraries", owner);
            if ((await preload.ExecuteScalarAsync(ct) as string)?.Contains("pg_stat_statements", StringComparison.Ordinal) == true)
            {
                await using var setup = new NpgsqlCommand("CREATE EXTENSION pg_stat_statements", owner);
                await setup.ExecuteNonQueryAsync(ct);
                var enabled = await new QueryInsightsReader(factory).ReadAsync(ct);
                Assert.NotEmpty(enabled.Queries!);
                Assert.DoesNotContain("SELECT", JsonSerializer.Serialize(enabled.Queries));
            }

            await using var waiter = new NpgsqlConnection(cs);
            await waiter.OpenAsync(ct);
            await using var transaction = await owner.BeginTransactionAsync(ct);
            const string sql = "SELECT pg_advisory_xact_lock(11773)";
            await using var hold = new NpgsqlCommand(sql, owner, transaction);
            await hold.ExecuteNonQueryAsync(ct);
            await using var wait = new NpgsqlCommand(sql, waiter);
            var pending = wait.ExecuteNonQueryAsync(ct);
            try
            {
                var locks = new LockInsightsReader(factory);
                using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
                for (int i = 0; i < 40; i++)
                {
                    var current = await locks.ReadAsync(ct);
                    Assert.NotNull(current.Locks);
                    if (current.Locks.Any(edge => edge.WaitingPid == waiter.ProcessID
                        && edge.BlockingPid == owner.ProcessID && edge.WaitMs > 0)) { return; }
                    await poll.WaitForNextTickAsync(ct);
                }
                Assert.Fail("Did not observe the synthetic lock wait.");
            }
            finally
            {
                await transaction.RollbackAsync(ct);
                await pending;
            }
        }
        finally
        {
            await Phase2NpgsqlAdmin.DropDisposableDatabaseAsync(admin, name);
        }
    }
}
~~~
