// Independent acceptance tests for Pencil2 unified plan item 4:
// - Real child-process termination around a real SQLCipher/WAL Grades import
//   before commit (no partial writes, Started survives, verified Interrupted
//   transition, clean explicit retry after fresh preview, no duplicate import)
//   and after commit (committed Succeeded and Partial outcomes survive lost
//   response, cannot be overwritten, and fresh preview blocks duplicate writes).
// - Primary education cycle (0-10) scale boundaries and cross-cycle / cross-year
//   isolation verified independently on SQLCipher/WAL.

using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

[Collection(ImportBatchCrashCollectionDefinition.Name)]
public sealed class GradesImportCrashAndRecoveryAcceptanceTests
{
    private const int CrashExitCode = 17;
    private const string Year = "2026/2027";
    private const string PriorYear = "2025/2026";
    private const string CollegialCycle = CycleCodes.Collegial;
    private const string PrimaryCycle = CycleCodes.Primary;
    private const string CollegialSection = "1AC-1";
    private const string PrimarySection = "1AP-1";
    private const string StudentCode = "G202600001";
    private const string StudentName = "أحمد بنعلي";
    private const string FileName = "notescc-crash-probe.xlsx";
    private const long ActorId = 7;

    [Fact]
    public async Task GradesCrashBeforeDataCommitLeavesNoPartialWritesAndAllowsVerifiedInterruptedAndCleanRetry()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedCollegialGradeBaselineAsync(database);

        ProbeResult probe = await RunProbeAsync(database, "grades-before-data-commit");
        Assert.Equal(CrashExitCode, probe.ExitCode);
        Assert.True(probe.HasExited);

        ProbeMarker marker = ProbeMarker.Parse(probe.Marker);
        Assert.Equal("grades-before-data-commit", marker.Scenario);
        Assert.Equal("status-written", marker.Detail);
        Assert.True(marker.BatchId > 0);

        await AssertDatabaseIntegrityAsync(database);

        await using (Pencil2DbContext verify = database.Open())
        {
            ImportBatch batch = await verify.ImportBatches.SingleAsync(row => row.Id == marker.BatchId);
            Assert.Equal(ImportBatchStatus.Started, batch.Status);
            Assert.Null(batch.FinishedAtUtc);
            Assert.Equal(0, batch.CommittedCount);
            Assert.Equal(0, batch.SkippedCount);
            Assert.Equal(0, batch.RejectedCount);
            Assert.Null(batch.GradeBatchId);
            Assert.Null(batch.ErrorCode);
            Assert.False(string.IsNullOrWhiteSpace(batch.ExecutorInstanceId));

            // No partial writes: existing marks stay intact (12 and 14), no EXAM_3, no grade batch/changes, no import audit.
            List<GradeRecord> grades = await verify.Grades.AsNoTracking()
                .Where(g => g.SchoolYear == Year && g.CycleCode == CollegialCycle && g.StudentCode == StudentCode)
                .OrderBy(g => g.Assessment)
                .ToListAsync();
            Assert.Equal(2, grades.Count);
            Assert.Equal(12.0, Assert.Single(grades, g => g.Assessment == "EXAM_1").Grade);
            Assert.Equal(14.0, Assert.Single(grades, g => g.Assessment == "EXAM_2").Grade);
            Assert.Equal(0, await verify.GradeImportBatches.CountAsync());
            Assert.Equal(0, await verify.GradeImportChanges.CountAsync());
            Assert.Equal(0, await verify.AuditLog.CountAsync(a => a.Action == AuditAction.Imported));
        }

        // 1. Without proven exclusion of previous executors, ImportAttemptRecovery leaves the row Started
        // and reports it as unconfirmed (never auto-replaying or guessing Interrupted).
        var recovery = new ImportAttemptRecovery(database.BatchStore);
        IReadOnlyList<ImportAttemptResolution> unproven =
            await recovery.ReconcileAsync(ImportExecutorExclusion.Unproven);
        ImportAttemptResolution unconfirmed = Assert.Single(unproven);
        Assert.Equal(marker.BatchId, unconfirmed.AttemptId);
        Assert.Equal(ImportBatchStatus.Started, unconfirmed.Status);
        Assert.Equal(ImportErrorCodes.AttemptOutcomeUnconfirmed, unconfirmed.ReasonCode);
        Assert.False(unconfirmed.OutcomeConfirmed);

        ImportBatch? stillStarted = await database.BatchStore.FindAsync(marker.BatchId);
        Assert.NotNull(stillStarted);
        Assert.Equal(ImportBatchStatus.Started, stillStarted.Status);

        // 2. Once exclusion is proven (child process genuinely exited, distinct ExecutorInstanceId,
        // and no committed write exists), ImportAttemptRecovery transitions Started -> Interrupted once.
        IReadOnlyList<ImportAttemptResolution> proven =
            await recovery.ReconcileAsync(ImportExecutorExclusion.Proven);
        ImportAttemptResolution interruptedResolution = Assert.Single(proven);
        Assert.Equal(marker.BatchId, interruptedResolution.AttemptId);
        Assert.Equal(ImportBatchStatus.Interrupted, interruptedResolution.Status);
        Assert.Equal(ImportErrorCodes.ExecutorInterrupted, interruptedResolution.ReasonCode);
        Assert.True(interruptedResolution.OutcomeConfirmed);

        // Re-running reconciliation finds no remaining Started rows, and late completion cannot overwrite Interrupted.
        Assert.Empty(await recovery.ReconcileAsync(ImportExecutorExclusion.Proven));
        bool secondTransition = await database.BatchStore.CompleteAsync(
            marker.BatchId,
            new ImportBatchCompletion(ImportBatchStatus.Failed, DateTime.UtcNow.AddSeconds(2), ErrorCode: "LATE_FAIL"));
        Assert.False(secondTransition);

        ImportBatch? interrupted = await database.BatchStore.FindAsync(marker.BatchId);
        Assert.NotNull(interrupted);
        Assert.Equal(ImportBatchStatus.Interrupted, interrupted.Status);
        Assert.Equal(ImportErrorCodes.ExecutorInterrupted, interrupted.ErrorCode);
        Assert.NotNull(interrupted.FinishedAtUtc);
        Assert.Null(interrupted.GradeBatchId);

        // Explicit retry starts with a fresh preview against persisted state and creates a brand-new attempt id.
        (ImportPipeline pipeline, GradesValidator validator) = CreateGradesPipeline(database, CollegialCycle);
        IReadOnlyDictionary<string, string?> metadata = BuildCollegialMetadata(partialScenario: false);
        ImportRow[] rows = BuildCollegialRows(partialScenario: false);
        ImportContext context = new(Year, "PROBE", CollegialCycle, ActorId);

        ImportReviewReport retryReview = await validator.ValidateAsync(rows, FileName, context, metadata);
        Assert.True(retryReview.CanCommit);
        Assert.NotNull(retryReview.Diff);
        Assert.Equal(1, retryReview.Diff.Changed);   // EXAM_1: 12 -> 15
        Assert.Equal(1, retryReview.Diff.New);       // EXAM_3: 16
        Assert.Equal(1, retryReview.Diff.Kept);      // EXAM_2: blank preserves 14
        Assert.Equal(0, retryReview.Diff.Unchanged);

        ImportStageToken retryStage = pipeline.RegisterStageForTesting(
            ImportKind.Grades, FileName, rows, retryReview, context, metadata);
        (ImportCommitResult? retryResult, ImportFailure? retryFailure) =
            await pipeline.CommitAsync(retryStage, changesConfirmed: true);

        Assert.Null(retryFailure);
        Assert.NotNull(retryResult);
        Assert.NotNull(retryResult.ImportBatchId);
        Assert.NotEqual(marker.BatchId, retryResult.ImportBatchId.Value);
        Assert.NotNull(retryResult.BatchId);
        Assert.Equal(2, retryResult.CommittedRows);

        await using (Pencil2DbContext afterRetry = database.Open())
        {
            List<GradeRecord> grades = await afterRetry.Grades.AsNoTracking()
                .Where(g => g.SchoolYear == Year && g.CycleCode == CollegialCycle && g.StudentCode == StudentCode)
                .OrderBy(g => g.Assessment)
                .ToListAsync();
            Assert.Equal(3, grades.Count);
            Assert.Equal(15.0, Assert.Single(grades, g => g.Assessment == "EXAM_1").Grade);
            Assert.Equal(14.0, Assert.Single(grades, g => g.Assessment == "EXAM_2").Grade);
            Assert.Equal(16.0, Assert.Single(grades, g => g.Assessment == "EXAM_3").Grade);

            GradeImportBatch gradeBatch = await afterRetry.GradeImportBatches.SingleAsync();
            Assert.Equal(retryResult.BatchId.Value, gradeBatch.Id);
            Assert.Equal(1, gradeBatch.Inserted);
            Assert.Equal(1, gradeBatch.Updated);

            ImportBatch succeededAttempt = await afterRetry.ImportBatches
                .SingleAsync(b => b.Id == retryResult.ImportBatchId.Value);
            Assert.Equal(ImportBatchStatus.Succeeded, succeededAttempt.Status);
            Assert.Equal(gradeBatch.Id, succeededAttempt.GradeBatchId);
        }

        // Re-previewing the same file after commit yields zero changes and CanCommit = false (no duplicate import).
        ImportReviewReport repeatPreview = await validator.ValidateAsync(rows, FileName, context, metadata);
        Assert.False(repeatPreview.CanCommit);
        Assert.NotNull(repeatPreview.Diff);
        Assert.Equal(0, repeatPreview.Diff.New);
        Assert.Equal(0, repeatPreview.Diff.Changed);
        Assert.Equal(2, repeatPreview.Diff.Unchanged);
        Assert.Equal(1, repeatPreview.Diff.Kept);
    }

    [Fact]
    public async Task GradesCrashAfterDataCommitPreservesCommittedSuccessAndPreventsDuplicateImportOrOverwrite()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedCollegialGradeBaselineAsync(database);

        ProbeResult probe = await RunProbeAsync(database, "grades-after-data-commit");
        Assert.Equal(CrashExitCode, probe.ExitCode);
        Assert.True(probe.HasExited);

        ProbeMarker marker = ProbeMarker.Parse(probe.Marker);
        Assert.Equal("grades-after-data-commit", marker.Scenario);
        Assert.StartsWith("committed:", marker.Detail, StringComparison.Ordinal);
        int expectedGradeBatchId = int.Parse(marker.Detail["committed:".Length..], CultureInfo.InvariantCulture);
        Assert.True(marker.BatchId > 0);
        Assert.True(expectedGradeBatchId > 0);

        await AssertDatabaseIntegrityAsync(database);

        await using (Pencil2DbContext verify = database.Open())
        {
            ImportBatch batch = await verify.ImportBatches.SingleAsync(row => row.Id == marker.BatchId);
            Assert.Equal(ImportBatchStatus.Succeeded, batch.Status);
            Assert.NotNull(batch.FinishedAtUtc);
            Assert.Equal(2, batch.CommittedCount);
            Assert.Equal(0, batch.SkippedCount);
            Assert.Equal(0, batch.RejectedCount);
            Assert.Equal("grade_cell", batch.CountUnit);
            Assert.Equal(expectedGradeBatchId, batch.GradeBatchId);
            Assert.Null(batch.ErrorCode);

            List<GradeRecord> grades = await verify.Grades.AsNoTracking()
                .Where(g => g.SchoolYear == Year && g.CycleCode == CollegialCycle && g.StudentCode == StudentCode)
                .OrderBy(g => g.Assessment)
                .ToListAsync();
            Assert.Equal(3, grades.Count);
            Assert.Equal(15.0, Assert.Single(grades, g => g.Assessment == "EXAM_1").Grade);
            Assert.Equal(14.0, Assert.Single(grades, g => g.Assessment == "EXAM_2").Grade);
            Assert.Equal(16.0, Assert.Single(grades, g => g.Assessment == "EXAM_3").Grade);

            List<GradeImportChange> changes = await verify.GradeImportChanges.AsNoTracking()
                .Where(c => c.BatchId == expectedGradeBatchId)
                .OrderBy(c => c.Id)
                .ToListAsync();
            Assert.Equal(2, changes.Count);
            Assert.Contains(changes, c => c.Action == GradeImportChangeActions.Update && c.OldGrade == 12.0 && c.NewGrade == 15.0);
            Assert.Contains(changes, c => c.Action == GradeImportChangeActions.Insert && c.OldGrade is null && c.NewGrade == 16.0);

            Assert.Equal(1, await verify.AuditLog.CountAsync(a => a.Action == AuditAction.Imported));
        }

        // Recovery must never overwrite committed success with Interrupted or Failed.
        var recovery = new ImportAttemptRecovery(database.BatchStore);
        Assert.Empty(await recovery.ReconcileAsync(ImportExecutorExclusion.Proven));
        DateTime later = DateTime.UtcNow.AddSeconds(2);
        Assert.False(await database.BatchStore.TryMarkInterruptedAsync(
            marker.BatchId, later, ImportErrorCodes.ExecutorInterrupted));
        Assert.False(await database.BatchStore.CompleteAsync(
            marker.BatchId,
            new ImportBatchCompletion(ImportBatchStatus.Interrupted, later, ErrorCode: "LATE_RECOVERY")));
        Assert.False(await database.BatchStore.CompleteAsync(
            marker.BatchId,
            new ImportBatchCompletion(ImportBatchStatus.Failed, later, ErrorCode: "LOST_RESPONSE")));

        ImportBatch? preserved = await database.BatchStore.FindAsync(marker.BatchId);
        Assert.NotNull(preserved);
        Assert.Equal(ImportBatchStatus.Succeeded, preserved.Status);
        Assert.Equal(expectedGradeBatchId, preserved.GradeBatchId);

        // Fresh preview of the same file after lost-response crash detects already-saved values and prevents duplicate writes.
        (_, GradesValidator validator) = CreateGradesPipeline(database, CollegialCycle);
        ImportReviewReport previewAfterCrash = await validator.ValidateAsync(
            BuildCollegialRows(partialScenario: false),
            FileName,
            new ImportContext(Year, "PROBE", CollegialCycle, ActorId),
            BuildCollegialMetadata(partialScenario: false));
        Assert.False(previewAfterCrash.CanCommit);
        Assert.NotNull(previewAfterCrash.Diff);
        Assert.Equal(0, previewAfterCrash.Diff.New);
        Assert.Equal(0, previewAfterCrash.Diff.Changed);
        Assert.Equal(2, previewAfterCrash.Diff.Unchanged);
        Assert.Equal(1, previewAfterCrash.Diff.Kept);
    }

    [Fact]
    public async Task GradesCrashAfterPartialCommitPreservesPartialOutcomeAndPreventsOverwrite()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedCollegialGradeBaselineAsync(database);

        ProbeResult probe = await RunProbeAsync(database, "grades-after-data-commit-partial");
        Assert.Equal(CrashExitCode, probe.ExitCode);
        Assert.True(probe.HasExited);

        ProbeMarker marker = ProbeMarker.Parse(probe.Marker);
        Assert.Equal("grades-after-data-commit-partial", marker.Scenario);
        Assert.StartsWith("committed:", marker.Detail, StringComparison.Ordinal);
        int expectedGradeBatchId = int.Parse(marker.Detail["committed:".Length..], CultureInfo.InvariantCulture);

        await AssertDatabaseIntegrityAsync(database);

        await using (Pencil2DbContext verify = database.Open())
        {
            ImportBatch batch = await verify.ImportBatches.SingleAsync(row => row.Id == marker.BatchId);
            Assert.Equal(ImportBatchStatus.Partial, batch.Status);
            Assert.NotNull(batch.FinishedAtUtc);
            Assert.Equal(1, batch.CommittedCount);
            Assert.Equal(1, batch.SkippedCount);
            Assert.Equal(1, batch.RejectedCount);
            Assert.Equal("grade_cell", batch.CountUnit);
            Assert.Equal(expectedGradeBatchId, batch.GradeBatchId);

            // Valid cell (12 -> 15) committed; rejected cell (25 > 20) did NOT overwrite stored 14.
            List<GradeRecord> grades = await verify.Grades.AsNoTracking()
                .Where(g => g.SchoolYear == Year && g.CycleCode == CollegialCycle && g.StudentCode == StudentCode)
                .ToListAsync();
            Assert.Equal(2, grades.Count);
            Assert.Equal(15.0, Assert.Single(grades, g => g.Assessment == "EXAM_1").Grade);
            Assert.Equal(14.0, Assert.Single(grades, g => g.Assessment == "EXAM_2").Grade);
        }

        // Committed Partial outcome cannot be overwritten by startup recovery or late completion.
        var recovery = new ImportAttemptRecovery(database.BatchStore);
        Assert.Empty(await recovery.ReconcileAsync(ImportExecutorExclusion.Proven));
        Assert.False(await database.BatchStore.TryMarkInterruptedAsync(
            marker.BatchId, DateTime.UtcNow.AddSeconds(2), ImportErrorCodes.ExecutorInterrupted));
        Assert.False(await database.BatchStore.CompleteAsync(
            marker.BatchId,
            new ImportBatchCompletion(ImportBatchStatus.Interrupted, DateTime.UtcNow.AddSeconds(2))));

        ImportBatch? preserved = await database.BatchStore.FindAsync(marker.BatchId);
        Assert.NotNull(preserved);
        Assert.Equal(ImportBatchStatus.Partial, preserved.Status);
        Assert.Equal(expectedGradeBatchId, preserved.GradeBatchId);
    }

    [Fact]
    public async Task RecoveryLeavesCurrentLiveExecutorStartedAttemptUnconfirmedEvenWhenExclusionIsProven()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedCollegialGradeBaselineAsync(database);

        long liveBatchId = await database.BatchStore.CreateStartedAsync(new ImportBatch
        {
            ActorUserId = ActorId,
            Kind = nameof(ImportKind.Grades),
            SchoolYear = Year,
            CycleCode = CollegialCycle,
            SourceFileName = FileName,
            ExecutorInstanceId = ImportExecutorIdentity.Current,
            StartedAtUtc = DateTime.UtcNow,
        });

        var recovery = new ImportAttemptRecovery(database.BatchStore);
        IReadOnlyList<ImportAttemptResolution> resolutions =
            await recovery.ReconcileAsync(ImportExecutorExclusion.Proven);
        ImportAttemptResolution resolution = Assert.Single(resolutions);
        Assert.Equal(liveBatchId, resolution.AttemptId);
        Assert.Equal(ImportBatchStatus.Started, resolution.Status);
        Assert.Equal(ImportErrorCodes.AttemptOutcomeUnconfirmed, resolution.ReasonCode);
        Assert.False(resolution.OutcomeConfirmed);

        ImportBatch? stored = await database.BatchStore.FindAsync(liveBatchId);
        Assert.NotNull(stored);
        Assert.Equal(ImportBatchStatus.Started, stored.Status);
        Assert.Null(stored.FinishedAtUtc);
    }

    [Fact]
    public async Task PrimaryScaleBoundariesAndCrossScopeIsolationEnforcedIndependently()
    {
        await using ImportBatchTestDatabase database = await ImportBatchTestDatabase.CreateAsync();
        await SeedCollegialGradeBaselineAsync(database);
        await SeedPrimaryAndPriorYearBaselineAsync(database);

        // 1. Primary 0-10 scale: 0 and 10 accepted, justified absence accepted with null grade, 10.5 rejected.
        (ImportPipeline primaryPipeline, GradesValidator primaryValidator) = CreateGradesPipeline(database, PrimaryCycle);
        var primaryMetadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [NotesCcMetadataKeys.SubjectLabel] = "الرياضيات",
            [NotesCcMetadataKeys.Session] = "الدورة الأولى",
            [NotesCcMetadataKeys.Section] = PrimarySection,
            [NotesCcMetadataKeys.Markers] = "G:#1#;I:#2#;K:#3#;M:#5#",
            [NotesCcMetadataKeys.AssessmentHeaders] = "G:الفرض الأول;I:الفرض الثاني;K:الفرض الثالث;M:الفرض الرابع",
        };
        ImportRow[] primaryRows =
        [
            new ImportRow(18, new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["code"] = "P202600001",
                ["full_name"] = "سلمى الابتدائي",
                ["massar_id"] = "20001",
                ["mark.EXAM_1"] = "0",
                ["mark.EXAM_2"] = "10",
                ["mark.EXAM_3"] = "",
                ["absence.EXAM_3"] = "مبرر",
                ["mark.EXAM_4"] = "10.5", // exceeds primary max 10 -> rejected cell
            }),
        ];
        ImportContext primaryContext = new(Year, "PROBE", PrimaryCycle, ActorId);
        ImportReviewReport primaryReview = await primaryValidator.ValidateAsync(
            primaryRows, "primary-grades.xlsx", primaryContext, primaryMetadata);

        Assert.True(primaryReview.CanCommit);
        Assert.NotNull(primaryReview.Diff);
        Assert.Equal(3, primaryReview.Diff.New);
        Assert.Equal(1, primaryReview.Diff.RejectedCells);
        Assert.Contains(primaryReview.Rejects, r => r.Field == "EXAM_4" && r.Code == ImportErrorCodes.InvalidGrade);

        ImportStageToken primaryStage = primaryPipeline.RegisterStageForTesting(
            ImportKind.Grades, "primary-grades.xlsx", primaryRows, primaryReview, primaryContext, primaryMetadata);
        (ImportCommitResult? primaryResult, ImportFailure? primaryFailure) =
            await primaryPipeline.CommitAsync(primaryStage, changesConfirmed: true);

        Assert.Null(primaryFailure);
        Assert.NotNull(primaryResult);
        Assert.Equal(3, primaryResult.CommittedRows);

        await using (Pencil2DbContext verify = database.Open())
        {
            List<GradeRecord> primaryGrades = await verify.Grades.AsNoTracking()
                .Where(g => g.SchoolYear == Year && g.CycleCode == PrimaryCycle && g.StudentCode == "P202600001")
                .ToListAsync();
            Assert.Equal(3, primaryGrades.Count);
            Assert.Equal(0.0, Assert.Single(primaryGrades, g => g.Assessment == "EXAM_1").Grade);
            Assert.Equal(10.0, Assert.Single(primaryGrades, g => g.Assessment == "EXAM_2").Grade);
            GradeRecord absenceRow = Assert.Single(primaryGrades, g => g.Assessment == "EXAM_3");
            Assert.Null(absenceRow.Grade);
            Assert.Equal(GradeValues.JustifiedAbsence, absenceRow.Absence);

            // DB constraint independently rejects >10 mark on primary cycle.
            SqliteException checkEx = await Assert.ThrowsAsync<SqliteException>(() =>
                verify.Database.ExecuteSqlRawAsync("""
                    INSERT INTO grades (school_year, cycle_code, student_code, subject, subject_code, assessment, semester, grade, created_at, updated_at)
                    VALUES ('2026/2027', 'primary', 'P202600001', 'MATH', 'MATH', 'EXAM_4', '1', 10.5, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP);
                    """));
            Assert.Equal(19, checkEx.SqliteErrorCode);
        }

        // 2. Cross-scope isolation: Collegial validator in 2026/2027 rejects Primary student and Prior-Year-only student.
        (_, GradesValidator collegialValidator) = CreateGradesPipeline(database, CollegialCycle);
        ImportRow[] crossScopeRows =
        [
            new ImportRow(18, new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["code"] = "P202600001", // exists in primary 2026/2027 only
                ["full_name"] = "سلمى الابتدائي",
                ["mark.EXAM_1"] = "15",
            }),
            new ImportRow(19, new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["code"] = "G202500099", // exists in collegial 2025/2026 only
                ["full_name"] = "يوسف سنة سابقة",
                ["mark.EXAM_1"] = "15",
            }),
        ];
        ImportReviewReport crossReview = await collegialValidator.ValidateAsync(
            crossScopeRows,
            "cross-scope.xlsx",
            new ImportContext(Year, "PROBE", CollegialCycle, ActorId),
            BuildCollegialMetadata(partialScenario: false));
        Assert.False(crossReview.CanCommit);
        Assert.Equal(2, crossReview.Rejects.Count);
        Assert.All(crossReview.Rejects, r => Assert.Equal(ImportErrorCodes.UnknownStudentCodes, r.Code));

        // Store reads remain strictly partitioned by (data school year, education cycle).
        var gradeStore = new EfGradeStore(database.Factory);
        IReadOnlyList<GradeRecord> primaryReadOfCollegialStudent =
            await gradeStore.ListByStudentAsync(StudentCode, Year, PrimaryCycle);
        Assert.Empty(primaryReadOfCollegialStudent);

        IReadOnlyList<GradeRecord> priorYearReadOfCurrentStudent =
            await gradeStore.ListByStudentAsync(StudentCode, PriorYear, CollegialCycle);
        Assert.Empty(priorYearReadOfCurrentStudent);

        // Migration 0034 DB-level guards: import_batches cannot link a grade_import_batches row across scope
        // or bind two import_batches rows to the same non-null grade_batch_id.
        await using (Pencil2DbContext scopeCheck = database.Open())
        {
            int primaryGradeBatchId = primaryResult.BatchId!.Value;
            SqliteException crossCycleLink = await Assert.ThrowsAsync<SqliteException>(() =>
                scopeCheck.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO import_batches
                        (actor_user_id, kind, school_year, cycle_code, executor_instance_id, started_at_utc, finished_at_utc,
                         status, committed_count, skipped_count, rejected_count, grade_batch_id, raw_coverage)
                    VALUES
                        (7, 'Grades', {Year}, {CollegialCycle}, 'exec-cross', '2026-10-12T10:00:00.000Z', '2026-10-12T10:00:01.000Z',
                         'Succeeded', 1, 0, 0, {primaryGradeBatchId}, 'not_captured');
                    """));
            Assert.Equal(19, crossCycleLink.SqliteErrorCode);

            SqliteException duplicateLink = await Assert.ThrowsAsync<SqliteException>(() =>
                scopeCheck.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO import_batches
                        (actor_user_id, kind, school_year, cycle_code, executor_instance_id, started_at_utc, finished_at_utc,
                         status, committed_count, skipped_count, rejected_count, grade_batch_id, raw_coverage)
                    VALUES
                        (7, 'Grades', {Year}, {PrimaryCycle}, 'exec-dup', '2026-10-12T10:00:00.000Z', '2026-10-12T10:00:01.000Z',
                         'Succeeded', 1, 0, 0, {primaryGradeBatchId}, 'not_captured');
                    """));
            Assert.Equal(19, duplicateLink.SqliteErrorCode);
        }

        await AssertDatabaseIntegrityAsync(database);
    }

    private static async Task SeedCollegialGradeBaselineAsync(ImportBatchTestDatabase database)
    {
        await using Pencil2DbContext db = database.Open();
        db.Cycles.Add(new Cycle { Code = CollegialCycle, LabelAr = "الثانوي الإعدادي" });
        db.EducationLevels.Add(new EducationLevel
        {
            LevelCode = "1AC",
            CycleCode = CollegialCycle,
            LabelAr = "الأولى إعدادي",
            SortOrder = 1,
            IsActive = true,
        });
        db.EducationSubjects.AddRange(
            new EducationSubject { SubjectCode = "MATH", LabelAr = "الرياضيات", SortOrder = 1, IsActive = true },
            new EducationSubject { SubjectCode = "الرياضيات (فرض 1)", LabelAr = "الرياضيات (فرض 1)", SortOrder = 2, IsActive = true },
            new EducationSubject { SubjectCode = "الرياضيات (فرض 2)", LabelAr = "الرياضيات (فرض 2)", SortOrder = 3, IsActive = true });
        db.Sections.Add(new Section
        {
            SectionCode = CollegialSection,
            RawName = CollegialSection,
            NormalizedName = LookupNormalizer.Normalize(CollegialSection),
            NormalizerVersion = LookupNormalizer.Version,
            CycleCode = CollegialCycle,
            SchoolYear = Year,
            LevelCode = "1AC",
            IsActive = true,
        });
        var student = new Student
        {
            Code = StudentCode,
            FullName = StudentName,
            FamilyName = "بنعلي",
            NormalizedFullName = LookupNormalizer.Normalize(StudentName),
            NormalizerVersion = LookupNormalizer.Version,
            Section = CollegialSection,
            Level = "1AC",
            SchoolYear = Year,
            CycleCode = CollegialCycle,
            Status = StudentStatus.Active,
            RegistrationType = "new",
        };
        db.Students.Add(student);
        await db.SaveChangesAsync();

        db.Grades.AddRange(
            new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CollegialCycle,
                StudentId = student.Id,
                StudentCode = StudentCode,
                Section = CollegialSection,
                Subject = "الرياضيات (فرض 1)",
                SubjectCode = "MATH",
                Assessment = "EXAM_1",
                Semester = "1",
                Grade = 12.0,
            },
            new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CollegialCycle,
                StudentId = student.Id,
                StudentCode = StudentCode,
                Section = CollegialSection,
                Subject = "الرياضيات (فرض 2)",
                SubjectCode = "MATH",
                Assessment = "EXAM_2",
                Semester = "1",
                Grade = 14.0,
            });
        await db.SaveChangesAsync();
    }

    private static async Task SeedPrimaryAndPriorYearBaselineAsync(ImportBatchTestDatabase database)
    {
        await using Pencil2DbContext db = database.Open();
        db.Cycles.Add(new Cycle { Code = PrimaryCycle, LabelAr = "الابتدائي" });
        db.EducationLevels.Add(new EducationLevel
        {
            LevelCode = "1AP",
            CycleCode = PrimaryCycle,
            LabelAr = "الأولى ابتدائي",
            SortOrder = 1,
            IsActive = true,
        });
        db.Sections.AddRange(
            new Section
            {
                SectionCode = PrimarySection,
                RawName = PrimarySection,
                NormalizedName = LookupNormalizer.Normalize(PrimarySection),
                NormalizerVersion = LookupNormalizer.Version,
                CycleCode = PrimaryCycle,
                SchoolYear = Year,
                LevelCode = "1AP",
                IsActive = true,
            },
            new Section
            {
                SectionCode = CollegialSection,
                RawName = CollegialSection,
                NormalizedName = LookupNormalizer.Normalize(CollegialSection),
                NormalizerVersion = LookupNormalizer.Version,
                CycleCode = CollegialCycle,
                SchoolYear = PriorYear,
                LevelCode = "1AC",
                IsActive = true,
            });
        db.Students.AddRange(
            new Student
            {
                Code = "P202600001",
                FullName = "سلمى الابتدائي",
                NormalizedFullName = LookupNormalizer.Normalize("سلمى الابتدائي"),
                NormalizerVersion = LookupNormalizer.Version,
                Section = PrimarySection,
                Level = "1AP",
                SchoolYear = Year,
                CycleCode = PrimaryCycle,
                Status = StudentStatus.Active,
                RegistrationType = "new",
            },
            new Student
            {
                Code = "G202500099",
                FullName = "يوسف سنة سابقة",
                NormalizedFullName = LookupNormalizer.Normalize("يوسف سنة سابقة"),
                NormalizerVersion = LookupNormalizer.Version,
                Section = CollegialSection,
                Level = "1AC",
                SchoolYear = PriorYear,
                CycleCode = CollegialCycle,
                Status = StudentStatus.Active,
                RegistrationType = "new",
            });
        await db.SaveChangesAsync();
    }

    private static (ImportPipeline Pipeline, GradesValidator Validator) CreateGradesPipeline(
        ImportBatchTestDatabase database,
        string cycleCode)
    {
        var actor = new FixedActorProvider(new ActorContext(
            ActorId,
            cycleCode,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur }));
        var students = new EfStudentRepository(database.Factory, ambient: database.Scope);
        var grades = new EfGradeStore(database.Factory, ambient: database.Scope);
        var gradeImportStore = new EfGradeImportStore(database.Factory, ambient: database.Scope);
        var gradeService = new GradeService(grades, actor);
        var validator = new GradesValidator(students, grades);
        var committer = new GradesCommitter(gradeService, gradeImportStore, database.Unit);
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            [validator],
            [committer],
            actor,
            auditSink: database.AuditSink,
            unitOfWork: database.Unit,
            batchStore: database.BatchStore);
        return (pipeline, validator);
    }

    private static Dictionary<string, string?> BuildCollegialMetadata(bool partialScenario) =>
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [NotesCcMetadataKeys.SubjectLabel] = "الرياضيات",
            [NotesCcMetadataKeys.Session] = "الدورة الأولى",
            [NotesCcMetadataKeys.Section] = CollegialSection,
            [NotesCcMetadataKeys.Markers] = partialScenario
                ? "G:#1#;I:#2#"
                : "G:#1#;I:#2#;K:#3#",
            [NotesCcMetadataKeys.AssessmentHeaders] = partialScenario
                ? "G:الفرض الأول;I:الفرض الثاني"
                : "G:الفرض الأول;I:الفرض الثاني;K:الفرض الثالث",
        };

    private static ImportRow[] BuildCollegialRows(bool partialScenario)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["code"] = StudentCode,
            ["full_name"] = StudentName,
            ["massar_id"] = "10001",
            ["mark.EXAM_1"] = "15",
            ["mark.EXAM_2"] = partialScenario ? "25" : "",
        };
        if (!partialScenario)
        {
            values["mark.EXAM_3"] = "16";
        }

        return [new ImportRow(18, values)];
    }

    private static async Task AssertDatabaseIntegrityAsync(ImportBatchTestDatabase database)
    {
        await using Pencil2DbContext db = database.Open();
        await db.Database.OpenConnectionAsync();
        DbConnection conn = db.Database.GetDbConnection();

        await using (DbCommand integrityCmd = conn.CreateCommand())
        {
            integrityCmd.CommandText = "PRAGMA integrity_check;";
            string? integrity = Convert.ToString(await integrityCmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
            Assert.Equal("ok", integrity);
        }

        await using (DbCommand fkCmd = conn.CreateCommand())
        {
            fkCmd.CommandText = "PRAGMA foreign_key_check;";
            await using DbDataReader reader = await fkCmd.ExecuteReaderAsync();
            var violations = new List<string>();
            while (await reader.ReadAsync())
            {
                violations.Add($"{reader.GetString(0)}:{reader.GetInt64(1)}->{reader.GetString(2)}");
            }

            Assert.Empty(violations);
        }
    }

    private static async Task<ProbeResult> RunProbeAsync(ImportBatchTestDatabase database, string scenario)
    {
        string markerPath = Path.Combine(database.DirectoryPath, $"probe-{scenario}.marker");
        string probePath = Path.Combine(
            AppContext.BaseDirectory, "ImportBatchCrashProbe", "ImportBatchCrashProbe.exe");
        Assert.True(
            File.Exists(probePath),
            $"The hidden crash probe was not copied to '{probePath}'. Build the test project first.");

        var startInfo = new ProcessStartInfo(probePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = database.DirectoryPath,
        };
        startInfo.ArgumentList.Add("--db");
        startInfo.ArgumentList.Add(database.DbPath);
        startInfo.ArgumentList.Add("--key");
        startInfo.ArgumentList.Add(Convert.ToBase64String(database.Key));
        startInfo.ArgumentList.Add("--scenario");
        startInfo.ArgumentList.Add(scenario);
        startInfo.ArgumentList.Add("--marker");
        startInfo.ArgumentList.Add(markerPath);

        using var process = new Process { StartInfo = startInfo };
        Assert.True(process.Start(), "The hidden crash probe could not be started.");

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            throw new TimeoutException($"The crash probe '{scenario}' did not exit within 30 seconds.");
        }

        string stdout = await stdoutTask;
        string stderr = await stderrTask;
        Assert.True(
            File.Exists(markerPath),
            $"The crash probe '{scenario}' did not write its marker. exit={process.ExitCode} stdout={stdout} stderr={stderr}");
        string marker = await File.ReadAllTextAsync(markerPath);
        return new ProbeResult(process.ExitCode, process.HasExited, marker);
    }

    private sealed class FixedActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed record ProbeResult(int ExitCode, bool HasExited, string Marker);

    private sealed record ProbeMarker(string Scenario, long BatchId, string Detail)
    {
        public static ProbeMarker Parse(string text)
        {
            string[] parts = text.Trim().Split('|');
            Assert.Equal(3, parts.Length);
            return new ProbeMarker(
                parts[0],
                long.Parse(parts[1], CultureInfo.InvariantCulture),
                parts[2]);
        }
    }
}
