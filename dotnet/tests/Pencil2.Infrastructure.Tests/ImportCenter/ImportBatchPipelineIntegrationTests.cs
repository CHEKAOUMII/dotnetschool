// Real-SQLCipher integration coverage for the general import-attempt ledger.
// The pipeline, unit of work, batch store and audit sink are the production
// implementations; only the committer and the deliberate I/O failure decorators
// are test doubles. Every successful committer writes a real Student row so the
// test observes actual academic persistence rather than a counter.

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Common;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

public sealed class ImportBatchPipelineIntegrationTests
{
    private const string Year = "2026/2027";
    private const string Cycle = "qualifiant";
    private const long ActorId = 7;
    private const string FileName = "import.xlsx";

    private static readonly ActorContext Principal =
        new(ActorId, Cycle, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Principal });

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class MutableValidator(ImportKind kind) : IImportValidator
    {
        public ImportKind Kind => kind;

        public bool CanCommit { get; set; } = true;

        public IReadOnlyList<RowReject> Rejects { get; set; } = Array.Empty<RowReject>();

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows,
            string fileName,
            ImportContext context,
            CancellationToken ct = default) =>
            Task.FromResult(new ImportReviewReport(
                Kind,
                fileName,
                rows.Count,
                CanCommit ? rows.Count : 0,
                Rejects,
                Array.Empty<string>(),
                CanCommit));
    }

    private sealed class StudentCommitter(
        ImportBatchTestDatabase database,
        ImportKind kind) : IImportCommitter
    {
        private int _attempts;

        public ImportKind Kind => kind;

        public string Code { get; set; } = "STUDENT-1";

        public ImportSaveState SaveState { get; set; } = ImportSaveState.FullySaved;

        public int? GradeBatchId { get; set; }

        public AbsenceImportSummary? AbsenceSummary { get; set; }

        public bool FailFirstCommit { get; set; }

        public Action? AfterWrite { get; set; }

        public async Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows,
            ImportReviewReport review,
            ImportContext context,
            CancellationToken ct = default)
        {
            _attempts++;

            await using DbContextLease lease = database.Scope.Lease();
            lease.Context.Students.Add(new Student
            {
                Code = Code,
                FullName = "Import batch integration student",
                SchoolYear = context.SchoolYear,
                CycleCode = context.CycleCode,
            });
            await lease.Context.SaveChangesAsync(ct);

            AfterWrite?.Invoke();
            ct.ThrowIfCancellationRequested();

            if (FailFirstCommit && _attempts == 1)
            {
                throw new ImportCommitException(ImportErrorCodes.GradeChangesUnconfirmed);
            }

            return new ImportCommitResult(
                Kind: Kind,
                FileName: review.FileName,
                CommittedRows: 1,
                SkippedRows: 0,
                Rejects: Array.Empty<RowReject>(),
                SaveState: SaveState)
            {
                BatchId = GradeBatchId,
                AbsenceSummary = AbsenceSummary,
            };
        }
    }

    private sealed class RefusingCompletionStore(
        IImportBatchStore inner,
        Func<bool> shouldRefuse) : IImportBatchStore
    {
        public Task<long> CreateStartedAsync(ImportBatch batch, CancellationToken ct = default) =>
            inner.CreateStartedAsync(batch, ct);

        public Task<bool> CompleteAsync(
            long batchId,
            ImportBatchCompletion completion,
            CancellationToken ct = default) =>
            shouldRefuse()
                ? Task.FromResult(false)
                : inner.CompleteAsync(batchId, completion, ct);

        public Task<ImportBatch?> FindAsync(long batchId, CancellationToken ct = default) =>
            inner.FindAsync(batchId, ct);
    }

    private sealed class ThrowingAfterCompletionStore(IImportBatchStore inner) : IImportBatchStore
    {
        public Task<long> CreateStartedAsync(ImportBatch batch, CancellationToken ct = default) =>
            inner.CreateStartedAsync(batch, ct);

        public async Task<bool> CompleteAsync(
            long batchId,
            ImportBatchCompletion completion,
            CancellationToken ct = default)
        {
            await inner.CompleteAsync(batchId, completion, ct);
            throw new InvalidOperationException("completion observer failed");
        }

        public Task<ImportBatch?> FindAsync(long batchId, CancellationToken ct = default) =>
            inner.FindAsync(batchId, ct);
    }

    private sealed class ThrowingAfterAuditSink(IImportAuditSink inner) : IImportAuditSink
    {
        public async Task RecordCommittedAsync(
            ImportCommitResult result,
            ImportContext context,
            CancellationToken ct = default)
        {
            await inner.RecordCommittedAsync(result, context, ct);
            throw new InvalidOperationException("audit observer failed after insert");
        }
    }

    private sealed class ToggleGuard : IAcademicWriteGuard
    {
        public bool Refuse { get; set; }

        public AcademicWriteDecision Evaluate(AcademicWriteIntent intent) =>
            Refuse
                ? AcademicWriteDecision.Refused(
                    AcademicWriteGuardErrorCodes.YearClosed, "closed for integration test")
                : AcademicWriteDecision.Allowed;

        public string Require(AcademicWriteIntent intent)
        {
            AcademicWriteDecision decision = Evaluate(intent);
            if (decision.IsRefused)
            {
                throw new BusinessRuleException(
                    decision.Reason ?? AcademicWriteGuard.DefaultYearClosedReason,
                    decision.Code);
            }

            return Cycle;
        }
    }

    private static ImportContext Context() =>
        new(Year, "INST1", Cycle, ActorId);

    private static ImportReviewReport Review(ImportKind kind) =>
        new(kind, FileName, 1, 1, Array.Empty<RowReject>(), Array.Empty<string>(), CanCommit: true);

    private static ImportRow[] Rows() =>
    [
        new ImportRow(
            1,
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["code"] = "STUDENT-1",
            }),
    ];

    private static ImportStageToken Stage(
        ImportPipeline pipeline,
        ImportKind kind = ImportKind.MassarStudents) =>
        pipeline.RegisterStageForTesting(
            kind,
            FileName,
            Rows(),
            Review(kind),
            Context());

    private sealed record PipelineSetup(
        ImportBatchTestDatabase Database,
        MutableValidator Validator,
        StudentCommitter Committer,
        IImportAuditSink? AuditSink = null,
        IImportBatchStore? BatchStore = null,
        IAcademicWriteGuard? Guard = null);

    private static ImportPipeline CreatePipeline(PipelineSetup setup) =>
        new(
            Array.Empty<IImportReader>(),
            [setup.Validator],
            [setup.Committer],
            new StubActorProvider(Principal),
            auditSink: setup.AuditSink ?? setup.Database.AuditSink,
            unitOfWork: setup.Database.Unit,
            guard: setup.Guard,
            batchStore: setup.BatchStore ?? setup.Database.BatchStore);

    private static async Task AssertRejectedAttemptAsync(
        ImportBatchTestDatabase database,
        long batchId,
        string errorCode,
        int rejectedCount)
    {
        await using Pencil2DbContext verify = database.Open();
        ImportBatch batch = await verify.ImportBatches.SingleAsync(row => row.Id == batchId);
        Assert.Equal(ImportBatchStatus.Rejected, batch.Status);
        Assert.Equal(errorCode, batch.ErrorCode);
        Assert.Equal(rejectedCount, batch.RejectedCount);
        Assert.Equal(0, batch.CommittedCount);
        Assert.NotNull(batch.FinishedAtUtc);
        Assert.Equal(0, await verify.Students.CountAsync());
        Assert.Equal(0, await verify.AuditLog.CountAsync());
    }

    private static async Task AssertSucceededAttemptAsync(
        ImportBatchTestDatabase database,
        long batchId)
    {
        await using Pencil2DbContext verify = database.Open();
        ImportBatch batch = await verify.ImportBatches.SingleAsync(row => row.Id == batchId);
        Assert.Equal(ImportBatchStatus.Succeeded, batch.Status);
        Assert.Equal("student", batch.CountUnit);
        Assert.Null(batch.GradeBatchId);
        Assert.Equal(1, await verify.Students.CountAsync());
        Assert.Equal(1, await verify.AuditLog.CountAsync(row => row.Action == AuditAction.Imported));
    }

    [Fact]
    public async Task SuccessfulCommitPersistsStudentAuditAndSucceededBatchTogether()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var validator = new MutableValidator(ImportKind.MassarStudents);
        var committer = new StudentCommitter(database, ImportKind.MassarStudents) { Code = "SUCCESS-1" };
        ImportPipeline pipeline = CreatePipeline(new PipelineSetup(database, validator, committer));
        ImportStageToken stage = Stage(pipeline);

        (ImportCommitResult? result, ImportFailure? failure) = await pipeline.CommitAsync(stage);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.Equal(1, result.CommittedRows);
        Assert.NotNull(result.ImportBatchId);
        Assert.Null(result.BatchId);

        await using Pencil2DbContext verify = database.Open();
        Student student = await verify.Students.SingleAsync(row => row.Code == "SUCCESS-1");
        Assert.Equal(Year, student.SchoolYear);
        Assert.Equal(Cycle, student.CycleCode);

        ImportBatch batch = await verify.ImportBatches.SingleAsync(
            row => row.Id == result.ImportBatchId!.Value);
        Assert.Equal(ImportBatchStatus.Succeeded, batch.Status);
        Assert.Equal(1, batch.CommittedCount);
        Assert.Equal(0, batch.SkippedCount);
        Assert.Equal(0, batch.RejectedCount);
        Assert.Equal("student", batch.CountUnit);
        Assert.Null(batch.GradeBatchId);
        Assert.Null(batch.ErrorCode);
        Assert.NotNull(batch.FinishedAtUtc);
        Assert.Equal(ActorId, batch.ActorUserId);
        Assert.Equal("MassarStudents", batch.Kind);
        Assert.Equal(Year, batch.SchoolYear);
        Assert.Equal(Cycle, batch.CycleCode);
        Assert.Equal(FileName, batch.SourceFileName);
        Assert.False(string.IsNullOrWhiteSpace(batch.ExecutorInstanceId));
        Assert.Equal("not_captured", batch.RawCoverage);

        List<AuditLogEntry> imported = await verify.AuditLog
            .AsNoTracking()
            .Where(row => row.Action == AuditAction.Imported)
            .ToListAsync();
        AuditLogEntry audit = Assert.Single(imported);
        Assert.Equal("ImportRun", audit.EntityType);
        Assert.Equal("MassarStudents", audit.EntityId);
        Assert.Equal(ActorId, audit.ActorUserId!.Value);
        Assert.Equal(Cycle, audit.CycleCode);

        using JsonDocument json = JsonDocument.Parse(audit.AfterJson!);
        Assert.Equal(result.ImportBatchId!.Value, json.RootElement.GetProperty("importBatchId").GetInt64());
        Assert.Equal(1, json.RootElement.GetProperty("committedRows").GetInt32());
        Assert.Equal("FullySaved", json.RootElement.GetProperty("saveState").GetString());
    }

    [Fact]
    public async Task AuditFailureAfterRealInsertRollsBackStudentAndAuditAndFinalizesFailed()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var validator = new MutableValidator(ImportKind.MassarStudents);
        var committer = new StudentCommitter(database, ImportKind.MassarStudents) { Code = "AUDIT-FAIL" };
        ImportPipeline pipeline = CreatePipeline(new PipelineSetup(
            database,
            validator,
            committer,
            AuditSink: new ThrowingAfterAuditSink(database.AuditSink)));
        ImportStageToken stage = Stage(pipeline);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => pipeline.CommitAsync(stage));
        Assert.Contains("audit observer failed after insert", error.Message);

        await using Pencil2DbContext verify = database.Open();
        Assert.Equal(0, await verify.Students.CountAsync());
        Assert.Equal(0, await verify.AuditLog.CountAsync());

        ImportBatch batch = await verify.ImportBatches.SingleAsync();
        Assert.Equal(ImportBatchStatus.Failed, batch.Status);
        Assert.Equal(ImportErrorCodes.ImportRollback, batch.ErrorCode);
        Assert.NotNull(batch.FinishedAtUtc);
        Assert.Equal(0, batch.CommittedCount);
    }

    [Fact]
    public async Task CompletionRefusalLeavesTheStartedBatchInPlaceAfterRollback()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var validator = new MutableValidator(ImportKind.MassarStudents);
        var committer = new StudentCommitter(database, ImportKind.MassarStudents) { Code = "REFUSED-STARTED" };
        var store = new RefusingCompletionStore(database.BatchStore, () => true);
        ImportPipeline pipeline = CreatePipeline(new PipelineSetup(database, validator, committer, BatchStore: store));
        ImportStageToken stage = Stage(pipeline);

        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.CommitAsync(stage));

        await using Pencil2DbContext verify = database.Open();
        Assert.Equal(0, await verify.Students.CountAsync());
        Assert.Equal(0, await verify.AuditLog.CountAsync());

        ImportBatch batch = await verify.ImportBatches.SingleAsync();
        Assert.Equal(ImportBatchStatus.Started, batch.Status);
        Assert.Null(batch.FinishedAtUtc);
        Assert.Equal(0, batch.CommittedCount);
        Assert.Null(batch.ErrorCode);
    }

    [Fact]
    public async Task CompletionRefusalInsideTheUnitFinalizesFailedOutsideIt()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var validator = new MutableValidator(ImportKind.MassarStudents);
        var committer = new StudentCommitter(database, ImportKind.MassarStudents) { Code = "REFUSED-FAILED" };
        var store = new RefusingCompletionStore(database.BatchStore, () => database.Scope.HasActiveUnit);
        ImportPipeline pipeline = CreatePipeline(new PipelineSetup(database, validator, committer, BatchStore: store));
        ImportStageToken stage = Stage(pipeline);

        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.CommitAsync(stage));

        await using Pencil2DbContext verify = database.Open();
        Assert.Equal(0, await verify.Students.CountAsync());
        Assert.Equal(0, await verify.AuditLog.CountAsync());

        ImportBatch batch = await verify.ImportBatches.SingleAsync();
        Assert.Equal(ImportBatchStatus.Failed, batch.Status);
        Assert.Equal(ImportErrorCodes.ImportRollback, batch.ErrorCode);
        Assert.Equal(0, batch.CommittedCount);
        Assert.NotNull(batch.FinishedAtUtc);
    }

    [Fact]
    public async Task ThrowAfterRealCompletionRollsBackDataAndFinalizesFailed()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var validator = new MutableValidator(ImportKind.MassarStudents);
        var committer = new StudentCommitter(database, ImportKind.MassarStudents) { Code = "COMPLETION-THROW" };
        var store = new ThrowingAfterCompletionStore(database.BatchStore);
        ImportPipeline pipeline = CreatePipeline(new PipelineSetup(database, validator, committer, BatchStore: store));
        ImportStageToken stage = Stage(pipeline);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => pipeline.CommitAsync(stage));
        Assert.Contains("completion observer failed", error.Message);

        await using Pencil2DbContext verify = database.Open();
        Assert.Equal(0, await verify.Students.CountAsync());
        Assert.Equal(0, await verify.AuditLog.CountAsync());

        ImportBatch batch = await verify.ImportBatches.SingleAsync();
        Assert.Equal(ImportBatchStatus.Failed, batch.Status);
        Assert.Equal(ImportErrorCodes.ImportRollback, batch.ErrorCode);
        Assert.Equal(0, batch.CommittedCount);
        Assert.NotNull(batch.FinishedAtUtc);
    }

    [Fact]
    public async Task CancellationAfterDataWriteRollsBackAndFinalizesCancelled()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var validator = new MutableValidator(ImportKind.MassarStudents);
        using var cancellation = new CancellationTokenSource();
        var committer = new StudentCommitter(database, ImportKind.MassarStudents)
        {
            Code = "CANCELLED",
            AfterWrite = cancellation.Cancel,
        };
        ImportPipeline pipeline = CreatePipeline(new PipelineSetup(database, validator, committer));
        ImportStageToken stage = Stage(pipeline);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => pipeline.CommitAsync(stage, cancellation.Token));

        await using Pencil2DbContext verify = database.Open();
        Assert.Equal(0, await verify.Students.CountAsync());
        Assert.Equal(0, await verify.AuditLog.CountAsync());

        ImportBatch batch = await verify.ImportBatches.SingleAsync();
        Assert.Equal(ImportBatchStatus.Cancelled, batch.Status);
        Assert.Null(batch.ErrorCode);
        Assert.Equal(0, batch.CommittedCount);
        Assert.NotNull(batch.FinishedAtUtc);
    }

    [Fact]
    public async Task CommittedWorkReportedAsNoneSavedRollsBackInsteadOfLosingItsAudit()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var validator = new MutableValidator(ImportKind.MassarStudents);
        var committer = new StudentCommitter(database, ImportKind.MassarStudents)
        {
            SaveState = ImportSaveState.NoneSaved,
        };
        ImportPipeline pipeline = CreatePipeline(new PipelineSetup(database, validator, committer));

        await Assert.ThrowsAsync<ArgumentException>(() => pipeline.CommitAsync(Stage(pipeline)));

        await using Pencil2DbContext verify = database.Open();
        Assert.Equal(0, await verify.Students.CountAsync());
        Assert.Equal(0, await verify.AuditLog.CountAsync());
        ImportBatch batch = await verify.ImportBatches.SingleAsync();
        Assert.Equal(ImportBatchStatus.Failed, batch.Status);
        Assert.Equal(ImportErrorCodes.ImportRollback, batch.ErrorCode);
        Assert.Equal(0, batch.CommittedCount);
    }

    [Fact]
    public async Task FreshValidationRefusalRejectsWithoutCommitting()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var validator = new MutableValidator(ImportKind.MassarStudents)
        {
            CanCommit = false,
            Rejects = [new RowReject(1, "FRESH_REFUSAL", null)],
        };
        var committer = new StudentCommitter(database, ImportKind.MassarStudents) { Code = "FRESH-REFUSAL" };
        ImportPipeline pipeline = CreatePipeline(new PipelineSetup(database, validator, committer));
        ImportStageToken stage = Stage(pipeline);

        (ImportCommitResult? result, ImportFailure? failure) = await pipeline.CommitAsync(stage);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal("FRESH_REFUSAL", failure.Code);
        Assert.NotNull(failure.ImportBatchId);

        await AssertRejectedAttemptAsync(
            database, failure.ImportBatchId!.Value, "FRESH_REFUSAL", rejectedCount: 1);
    }

    [Fact]
    public async Task GuardRefusalRejectsAndRetrySucceedsWithFreshBatch()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var validator = new MutableValidator(ImportKind.MassarStudents);
        var committer = new StudentCommitter(database, ImportKind.MassarStudents) { Code = "GUARD-RETRY" };
        var guard = new ToggleGuard { Refuse = true };
        ImportPipeline pipeline = CreatePipeline(new PipelineSetup(database, validator, committer, Guard: guard));
        ImportStageToken stage = Stage(pipeline);

        (ImportCommitResult? firstResult, ImportFailure? firstFailure) = await pipeline.CommitAsync(stage);

        Assert.Null(firstResult);
        Assert.NotNull(firstFailure);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, firstFailure.Code);
        long firstBatchId = firstFailure.ImportBatchId!.Value;

        await AssertRejectedAttemptAsync(
            database, firstBatchId, AcademicWriteGuardErrorCodes.YearClosed, rejectedCount: 0);

        guard.Refuse = false;
        (ImportCommitResult? secondResult, ImportFailure? secondFailure) = await pipeline.CommitAsync(stage);

        Assert.Null(secondFailure);
        Assert.NotNull(secondResult);
        long secondBatchId = secondResult.ImportBatchId!.Value;
        Assert.NotEqual(firstBatchId, secondBatchId);

        await AssertSucceededAttemptAsync(database, secondBatchId);
    }

    [Fact]
    public async Task CommitterFailureAfterWriteRejectsAndRetrySucceeds()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var validator = new MutableValidator(ImportKind.MassarStudents);
        var committer = new StudentCommitter(database, ImportKind.MassarStudents)
        {
            Code = "COMMITTER-RETRY",
            FailFirstCommit = true,
        };
        ImportPipeline pipeline = CreatePipeline(new PipelineSetup(database, validator, committer));
        ImportStageToken stage = Stage(pipeline);

        (ImportCommitResult? firstResult, ImportFailure? firstFailure) = await pipeline.CommitAsync(stage);

        Assert.Null(firstResult);
        Assert.NotNull(firstFailure);
        Assert.Equal(ImportErrorCodes.GradeChangesUnconfirmed, firstFailure.Code);
        long firstBatchId = firstFailure.ImportBatchId!.Value;

        await AssertRejectedAttemptAsync(
            database, firstBatchId, ImportErrorCodes.GradeChangesUnconfirmed, rejectedCount: 0);

        (ImportCommitResult? secondResult, ImportFailure? secondFailure) = await pipeline.CommitAsync(stage);

        Assert.Null(secondFailure);
        Assert.NotNull(secondResult);
        long secondBatchId = secondResult.ImportBatchId!.Value;
        Assert.NotEqual(firstBatchId, secondBatchId);

        await AssertSucceededAttemptAsync(database, secondBatchId);
    }

    [Fact]
    public async Task GradeAndGeneralIdsStaySeparateInAuditAndBatch()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await using (Pencil2DbContext seed = database.Open())
        {
            seed.EducationSubjects.Add(new Pencil2.Domain.Lookups.EducationSubject
            {
                SubjectCode = "MATH", LabelAr = "الرياضيات", IsActive = true,
            });
            seed.GradeImportBatches.Add(new Pencil2.Domain.Grading.GradeImportBatch
            {
                Id = 77,
                SchoolYear = Year,
                CycleCode = Cycle,
                Section = "1/1",
                SubjectCode = "MATH",
                Semester = "1",
                FileName = "grades.xlsx",
                SourceSha256 = "hash",
            });
            await seed.SaveChangesAsync();
        }
        var validator = new MutableValidator(ImportKind.Grades);
        var committer = new StudentCommitter(database, ImportKind.Grades)
        {
            Code = "GRADE-SEPARATION",
            GradeBatchId = 77,
        };
        ImportPipeline pipeline = CreatePipeline(new PipelineSetup(database, validator, committer));
        ImportStageToken stage = Stage(pipeline, ImportKind.Grades);

        (ImportCommitResult? result, ImportFailure? failure) = await pipeline.CommitAsync(stage);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.Equal(77, result.BatchId);
        Assert.NotNull(result.ImportBatchId);
        Assert.NotEqual(77L, result.ImportBatchId!.Value);

        await using Pencil2DbContext verify = database.Open();
        ImportBatch batch = await verify.ImportBatches.SingleAsync(
            row => row.Id == result.ImportBatchId!.Value);
        Assert.Equal(ImportBatchStatus.Succeeded, batch.Status);
        Assert.Equal(77, batch.GradeBatchId);
        Assert.Equal("grade_cell", batch.CountUnit);
        Assert.Equal(1, await verify.Students.CountAsync());

        List<AuditLogEntry> imported = await verify.AuditLog
            .AsNoTracking()
            .Where(row => row.Action == AuditAction.Imported)
            .ToListAsync();
        AuditLogEntry audit = Assert.Single(imported);
        Assert.Equal("Grade", audit.EntityType);
        Assert.Equal("77", audit.EntityId);

        using JsonDocument json = JsonDocument.Parse(audit.AfterJson!);
        Assert.Equal(77, json.RootElement.GetProperty("batchId").GetInt32());
        Assert.Equal(result.ImportBatchId!.Value, json.RootElement.GetProperty("importBatchId").GetInt64());
    }

    [Fact]
    public async Task AbsenceCommitWritesOneTypedSummaryAuditEvent()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        var validator = new MutableValidator(ImportKind.Absences);
        var committer = new StudentCommitter(database, ImportKind.Absences)
        {
            Code = "ABSENCE-SUMMARY",
            AbsenceSummary = new AbsenceImportSummary(1, 0, 0, ["10"], "1APIC-1", "L2"),
        };
        ImportPipeline pipeline = CreatePipeline(new PipelineSetup(database, validator, committer));
        ImportStageToken stage = Stage(pipeline, ImportKind.Absences);

        (ImportCommitResult? result, ImportFailure? failure) = await pipeline.CommitAsync(stage);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.NotNull(result.AbsenceSummary);
        Assert.Null(result.BatchId);

        await using Pencil2DbContext verify = database.Open();
        ImportBatch batch = await verify.ImportBatches.SingleAsync(
            row => row.Id == result.ImportBatchId!.Value);
        Assert.Equal(ImportBatchStatus.Succeeded, batch.Status);
        Assert.Equal("absence_record", batch.CountUnit);
        Assert.Null(batch.GradeBatchId);

        List<AuditLogEntry> imported = await verify.AuditLog
            .AsNoTracking()
            .Where(row => row.Action == AuditAction.Imported)
            .ToListAsync();
        AuditLogEntry audit = Assert.Single(imported);
        Assert.Equal("Absence", audit.EntityType);
        Assert.Equal("Absences", audit.EntityId);

        using JsonDocument json = JsonDocument.Parse(audit.AfterJson!);
        Assert.Equal("Absences", json.RootElement.GetProperty("kind").GetString());
        Assert.Equal("L2", json.RootElement.GetProperty("layout").GetString());
        Assert.Equal("1APIC-1", json.RootElement.GetProperty("section").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("applied").GetInt32());
        Assert.Equal(0, json.RootElement.GetProperty("cleared").GetInt32());
        Assert.Equal(0, json.RootElement.GetProperty("skipped").GetInt32());
        Assert.Equal(1, json.RootElement.GetProperty("committedRows").GetInt32());
        Assert.Equal(result.ImportBatchId!.Value, json.RootElement.GetProperty("importBatchId").GetInt64());
    }
}
