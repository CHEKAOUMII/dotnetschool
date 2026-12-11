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
        new(1, "collegial", new HashSet<string> { "principal" });
    private static readonly ActorContext OtherActor =
        new(99, "collegial", new HashSet<string> { "principal" });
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

        (long batchId, ImportBatchCompletion completion) = Assert.Single(store.Completed);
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
