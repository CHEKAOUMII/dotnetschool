using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Importing;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class ImportBatchOutcomesTests
{
    private static readonly DateTime FinishedAtUtc = new(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc);

    private static ImportCommitResult Result(
        ImportKind kind,
        int committedRows,
        int skippedRows,
        ImportSaveState saveState,
        IReadOnlyList<RowReject>? rejects = null,
        bool isNoOp = false,
        int? batchId = null) =>
        new(kind, "file.xlsx", committedRows, skippedRows, rejects ?? Array.Empty<RowReject>(), saveState)
        {
            IsNoOp = isNoOp,
            BatchId = batchId,
        };

    [Fact]
    public void ExplicitValidatedNoOpWithUnchangedZeroWriteOutcomeClassifiesAsNoOp()
    {
        ImportCommitResult result = Result(
            ImportKind.MassarStudents,
            committedRows: 0, skippedRows: 0, saveState: ImportSaveState.NoneSaved, isNoOp: true);

        ImportBatchCompletion completion = ImportBatchOutcomes.FromResult(result, FinishedAtUtc);

        Assert.Equal(ImportBatchStatus.NoOp, completion.Status);
        Assert.Equal(0, completion.CommittedCount);
        Assert.Equal(0, completion.SkippedCount);
        Assert.Equal(0, completion.RejectedCount);
        Assert.Null(completion.ErrorCode);
        Assert.Equal(FinishedAtUtc, completion.FinishedAtUtc);
    }

    [Fact]
    public void ZeroWritesWithoutExplicitUnchangedProofClassifiesAsRejectedWithFirstStableCode()
    {
        ImportCommitResult result = Result(
            ImportKind.MassarStudents,
            committedRows: 0, skippedRows: 0, saveState: ImportSaveState.NoneSaved,
            rejects:
            [
                new RowReject(2, "   ", null),
                new RowReject(5, "CODE_REQUIRED", null),
            ]);

        ImportBatchCompletion completion = ImportBatchOutcomes.FromResult(result, FinishedAtUtc);

        Assert.Equal(ImportBatchStatus.Rejected, completion.Status);
        Assert.Equal(2, completion.RejectedCount);
        Assert.Equal("CODE_REQUIRED", completion.ErrorCode);
    }

    [Fact]
    public void ZeroWritesWithSkipsButNoExplicitUnchangedProofClassifiesAsRejected()
    {
        ImportCommitResult result = Result(
            ImportKind.MassarStudents,
            committedRows: 0, skippedRows: 36, saveState: ImportSaveState.NoneSaved);

        ImportBatchCompletion completion = ImportBatchOutcomes.FromResult(result, FinishedAtUtc);

        Assert.Equal(ImportBatchStatus.Rejected, completion.Status);
        Assert.Equal(36, completion.SkippedCount);
    }

    [Fact]
    public void ExplicitValidatedNoOpMayCarryAllUnchangedSkippedWork()
    {
        ImportCommitResult result = Result(
            ImportKind.MassarStudents,
            committedRows: 0, skippedRows: 36, saveState: ImportSaveState.NoneSaved, isNoOp: true);

        ImportBatchCompletion completion = ImportBatchOutcomes.FromResult(result, FinishedAtUtc);

        Assert.Equal(ImportBatchStatus.NoOp, completion.Status);
        Assert.Equal(36, completion.SkippedCount);
    }

    [Fact]
    public void FullySavedWithRowAndCellScopeRejectsClassifiesAsPartialAndRetainsLegacyGradeBatchId()
    {
        ImportCommitResult result = Result(
            ImportKind.Grades,
            committedRows: 9, skippedRows: 2, saveState: ImportSaveState.FullySaved,
            rejects:
            [
                new RowReject(3, "INVALID_GRADE", null) { Field = "CC1" },
                new RowReject(7, "UNKNOWN_STUDENT_CODES", null),
            ],
            batchId: 42);

        ImportBatchCompletion completion = ImportBatchOutcomes.FromResult(result, FinishedAtUtc);

        Assert.Equal(ImportBatchStatus.Partial, completion.Status);
        Assert.Equal(9, completion.CommittedCount);
        Assert.Equal(2, completion.SkippedCount);
        Assert.Equal(2, completion.RejectedCount);
        Assert.Null(completion.ErrorCode);
        Assert.Equal(42, completion.GradeBatchId);
        Assert.Equal("grade_cell", completion.CountUnit);
    }

    [Fact]
    public void WritesWithPartiallySavedAndNoRejectsOrSkipsClassifiesAsPartial()
    {
        ImportCommitResult result = Result(
            ImportKind.Absences,
            committedRows: 12, skippedRows: 0, saveState: ImportSaveState.PartiallySaved);

        ImportBatchCompletion completion = ImportBatchOutcomes.FromResult(result, FinishedAtUtc);

        Assert.Equal(ImportBatchStatus.Partial, completion.Status);
    }

    [Fact]
    public void WritesWithSkipsButFullySavedClassifiesAsPartial()
    {
        ImportCommitResult result = Result(
            ImportKind.MassarStudents,
            committedRows: 5, skippedRows: 3, saveState: ImportSaveState.FullySaved);

        ImportBatchCompletion completion = ImportBatchOutcomes.FromResult(result, FinishedAtUtc);

        Assert.Equal(ImportBatchStatus.Partial, completion.Status);
    }

    [Theory]
    [InlineData(42)]
    [InlineData(null)]
    public void CleanWritesClassifyAsSucceededAndRetainLegacyGradeBatchId(int? legacyBatchId)
    {
        ImportCommitResult result = Result(
            ImportKind.Grades,
            committedRows: 30, skippedRows: 0, saveState: ImportSaveState.FullySaved, batchId: legacyBatchId);

        ImportBatchCompletion completion = ImportBatchOutcomes.FromResult(result, FinishedAtUtc);

        Assert.Equal(ImportBatchStatus.Succeeded, completion.Status);
        Assert.Equal(legacyBatchId, completion.GradeBatchId);
    }

    [Fact]
    public void ExplicitNoOpWithCommittedRowsIsRefused()
    {
        ImportCommitResult result = Result(
            ImportKind.Grades,
            committedRows: 4, skippedRows: 0, saveState: ImportSaveState.NoneSaved, isNoOp: true);

        Assert.Throws<ArgumentException>(() => ImportBatchOutcomes.FromResult(result, FinishedAtUtc));
    }

    [Fact]
    public void ExplicitNoOpWithRejectsIsRefused()
    {
        ImportCommitResult result = Result(
            ImportKind.MassarStudents,
            committedRows: 0, skippedRows: 0, saveState: ImportSaveState.NoneSaved,
            rejects: [new RowReject(1, "CODE_REQUIRED", null)],
            isNoOp: true);

        Assert.Throws<ArgumentException>(() => ImportBatchOutcomes.FromResult(result, FinishedAtUtc));
    }

    [Theory]
    [InlineData(ImportSaveState.FullySaved)]
    [InlineData(ImportSaveState.PartiallySaved)]
    public void ExplicitNoOpCarryingASavedStateIsRefused(ImportSaveState saveState)
    {
        ImportCommitResult result = Result(
            ImportKind.MassarStudents,
            committedRows: 0, skippedRows: 0, saveState, isNoOp: true);

        Assert.Throws<ArgumentException>(() => ImportBatchOutcomes.FromResult(result, FinishedAtUtc));
    }

    [Fact]
    public void NegativeResultCountersAreRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ImportBatchOutcomes.FromResult(
            Result(ImportKind.MassarStudents, committedRows: -1, skippedRows: 0, saveState: ImportSaveState.NoneSaved),
            FinishedAtUtc));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImportBatchOutcomes.FromResult(
            Result(ImportKind.MassarStudents, committedRows: 0, skippedRows: -1, saveState: ImportSaveState.NoneSaved),
            FinishedAtUtc));
    }

    [Fact]
    public void DefaultFinishTimeIsRefused()
    {
        ImportCommitResult result = Result(
            ImportKind.MassarStudents,
            committedRows: 1, skippedRows: 0, saveState: ImportSaveState.FullySaved);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ImportBatchOutcomes.FromResult(result, default));
    }

    [Fact]
    public void NegativeCompletionCountersAreRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ImportBatchCompletion(ImportBatchStatus.Succeeded, FinishedAtUtc, CommittedCount: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ImportBatchCompletion(ImportBatchStatus.Partial, FinishedAtUtc, CommittedCount: 1, SkippedCount: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ImportBatchCompletion(ImportBatchStatus.Failed, FinishedAtUtc, CommittedCount: 0, RejectedCount: -1));
    }

    [Theory]
    [InlineData(ImportBatchStatus.Started)]
    [InlineData((ImportBatchStatus)999)]
    public void CompletionWithStartedOrUndefinedStatusIsRefused(ImportBatchStatus status)
    {
        Assert.Throws<ArgumentException>(() => new ImportBatchCompletion(status, FinishedAtUtc));
    }

    [Fact]
    public void CompletionWithDefaultFinishTimeIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ImportBatchCompletion(ImportBatchStatus.Rejected, default));
    }

    [Theory]
    [InlineData(ImportBatchStatus.Succeeded, 0, 0, 0)]
    [InlineData(ImportBatchStatus.Succeeded, 3, 1, 0)]
    [InlineData(ImportBatchStatus.Succeeded, 3, 0, 1)]
    [InlineData(ImportBatchStatus.Partial, 0, 0, 0)]
    [InlineData(ImportBatchStatus.Rejected, 1, 0, 0)]
    [InlineData(ImportBatchStatus.Failed, 1, 0, 0)]
    [InlineData(ImportBatchStatus.Cancelled, 1, 0, 0)]
    [InlineData(ImportBatchStatus.Interrupted, 1, 0, 0)]
    [InlineData(ImportBatchStatus.NoOp, 1, 0, 0)]
    [InlineData(ImportBatchStatus.NoOp, 0, 0, 1)]
    public void CompletionWithCountersContradictingItsStatusIsRefused(
        ImportBatchStatus status, int committedCount, int skippedCount, int rejectedCount)
    {
        Assert.Throws<ArgumentException>(() => new ImportBatchCompletion(
            status, FinishedAtUtc, committedCount, skippedCount, rejectedCount));
    }

    [Fact]
    public void CompletionWithNonPositiveLegacyGradeBatchIdIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImportBatchCompletion(
            ImportBatchStatus.Rejected, FinishedAtUtc, GradeBatchId: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ImportBatchCompletion(
            ImportBatchStatus.Rejected, FinishedAtUtc, GradeBatchId: -7));
    }

    [Theory]
    [InlineData(ImportKind.MassarStudents, "student")]
    [InlineData(ImportKind.StudentStatus, "student")]
    [InlineData(ImportKind.Grades, "grade_cell")]
    [InlineData(ImportKind.Absences, "absence_record")]
    [InlineData(ImportKind.PprTeachers, "teacher")]
    [InlineData(ImportKind.FetTimetable, "timetable_session")]
    public void CountUnitReflectsTheCountedWorkPerKind(ImportKind kind, string expectedUnit)
    {
        ImportCommitResult result = Result(
            kind, committedRows: 2, skippedRows: 0, saveState: ImportSaveState.FullySaved);

        ImportBatchCompletion completion = ImportBatchOutcomes.FromResult(result, FinishedAtUtc);

        Assert.Equal(expectedUnit, completion.CountUnit);
    }

    [Fact]
    public void OrientationHasNoCountedWorkUnitAndIsRefusedRatherThanGuessed()
    {
        ImportCommitResult result = Result(
            ImportKind.Orientation, committedRows: 1, skippedRows: 0, saveState: ImportSaveState.FullySaved);

        Assert.Throws<ArgumentOutOfRangeException>(() => ImportBatchOutcomes.FromResult(result, FinishedAtUtc));
    }
}
