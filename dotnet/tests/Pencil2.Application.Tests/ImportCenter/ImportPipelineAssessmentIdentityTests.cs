using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

/// <summary>
/// Candidate 03 regression tests: the canonical assessment code is the write identity
/// across commit-time revalidation. A display-label change with the same code must not
/// redirect or invalidate a reviewed write, while a fresh validation that targets a
/// different (student, assessment) requires a fresh preview (ASSESSMENT_CHANGED).
/// </summary>
public sealed class ImportPipelineAssessmentIdentityTests
{
    private const string Student = "G100000001";

    private static readonly ActorContext Writer =
        new(1, "collegial", new HashSet<string> { "directeur" });

    private sealed class ScriptedGradesValidator(ImportReviewReport fresh) : IImportValidator
    {
        public int Calls;
        public ImportReviewReport? SeenReport;

        public ImportKind Kind => ImportKind.Grades;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows,
            string fileName,
            ImportContext context,
            CancellationToken ct = default)
        {
            Calls++;
            ImportReviewReport report = fresh with { FileName = fileName };
            SeenReport = report;
            return Task.FromResult(report);
        }
    }

    private sealed class RecordingKindCommitter : IKindImportCommitter
    {
        public int Calls;
        public ImportReviewReport? SeenReview;

        public ImportKind Kind => ImportKind.Grades;

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows,
            ImportReviewReport review,
            ImportContext context,
            CancellationToken ct = default) =>
            throw new NotSupportedException("The pipeline must use the kind committer overload.");

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows,
            ImportReviewReport review,
            ImportContext context,
            IReadOnlyDictionary<string, string?> metadata,
            string? sourceSha256,
            CancellationToken ct = default)
        {
            Calls++;
            SeenReview = review;
            return Task.FromResult(new ImportCommitResult(
                Kind, review.FileName, validRows.Count, 0, Array.Empty<RowReject>(),
                ImportSaveState.FullySaved));
        }
    }

    private static ImportContext Context() =>
        new("2025/2026", "INST1", "collegial", 1);

    private static ImportPipeline Pipeline(
        IImportValidator validator, IImportCommitter committer, ISessionSwitchGate? switchGate = null) =>
        new(
            Array.Empty<IImportReader>(),
            new[] { validator },
            new[] { committer },
            new StubActorProvider(Writer),
            clock: new ImportTestClock(),
            switchGate: switchGate);

    [Fact]
    public async Task DestinationPreparationRefusesNewPreviewsAndCommitsBeforeClaimingAStage()
    {
        ImportReviewReport review = ReviewWithDiff(Change("Assessment 1", "EXAM_1"));
        var validator = new ScriptedGradesValidator(review);
        var committer = new RecordingKindCommitter();
        var gate = new MutableSwitchGate { IsPreparing = true };
        ImportPipeline pipeline = Pipeline(validator, committer, gate);
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", Rows(), review, Context());

        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.Grades, "grades.xlsx", Context());
        (ImportCommitResult? result, ImportFailure? failure) = await pipeline.CommitAsync(token);

        Assert.Null(preview.Token);
        Assert.Equal(AcademicWriteGuardErrorCodes.DestinationSwitching, preview.Failure?.Code);
        Assert.Null(result);
        Assert.Equal(AcademicWriteGuardErrorCodes.DestinationSwitching, failure?.Code);
        Assert.Equal(0, committer.Calls);

        gate.IsPreparing = false;
        (_, failure) = await pipeline.CommitAsync(token);
        Assert.Null(failure);
        Assert.Equal(1, committer.Calls);
    }

    private sealed class MutableSwitchGate : ISessionSwitchGate
    {
        public bool IsPreparing { get; set; }
    }

    private static GradeChange Change(
        string label,
        string? code,
        double? newGrade = 12) =>
        new(
            RowNumber: 18,
            StudentCode: Student,
            StudentName: "Test Student",
            Assessment: label,
            OldGrade: null,
            OldAbsence: null,
            NewGrade: newGrade,
            NewAbsence: null,
            AssessmentCode: code ?? string.Empty);

    private static ImportReviewReport ReviewWithDiff(params GradeChange[] changes) =>
        new(
            ImportKind.Grades,
            "grades.xlsx",
            TotalRows: 1,
            ValidRows: 1,
            Rejects: Array.Empty<RowReject>(),
            UnmappableCodes: Array.Empty<string>(),
            CanCommit: true)
        {
            Diff = new GradeDiff(
                Destination: "1APIC-1",
                Assessments: changes.Select(c => c.AssessmentCode).ToArray(),
                New: changes.Length,
                Changed: 0,
                Unchanged: 0,
                Kept: 0,
                RejectedCells: 0,
                Changes: changes),
        };

    private static IReadOnlyList<ImportRow> Rows() =>
        [new ImportRow(18, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["code"] = Student,
        })];

    [Fact]
    public async Task CommitRefusesWithAssessmentChangedWhenFreshValidationTargetsADifferentAssessment()
    {
        ImportReviewReport staged = ReviewWithDiff(Change("الفرض الأول", "EXAM_1"));
        ImportReviewReport fresh = ReviewWithDiff(Change("الفرض الثاني", "EXAM_2"));
        var validator = new ScriptedGradesValidator(fresh);
        var committer = new RecordingKindCommitter();
        ImportPipeline pipeline = Pipeline(validator, committer);

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", Rows(), staged, Context());

        var (result, failure) = await pipeline.CommitAsync(token, changesConfirmed: true);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(ImportErrorCodes.AssessmentChanged, failure.Code);
        Assert.Equal(ImportSaveState.NoneSaved, failure.SaveState);
        Assert.Equal(0, committer.Calls);
    }

    [Fact]
    public async Task CommitProceedsWhenOnlyTheLocalizedLabelDiffersButTheCanonicalCodeIsTheSame()
    {
        ImportReviewReport staged = ReviewWithDiff(Change("الفرض الأول", "EXAM_1"));
        // Fresh validation renamed the row-16 header; the canonical code is unchanged,
        // so the exact assessment identity survives and the write may proceed.
        ImportReviewReport fresh = ReviewWithDiff(Change("عنوان معدل", "EXAM_1"));
        var validator = new ScriptedGradesValidator(fresh);
        var committer = new RecordingKindCommitter();
        ImportPipeline pipeline = Pipeline(validator, committer);

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", Rows(), staged, Context());

        var (result, failure) = await pipeline.CommitAsync(token, changesConfirmed: true);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.Equal(ImportSaveState.FullySaved, result.SaveState);
        Assert.Equal(1, committer.Calls);
        GradeChange written = Assert.Single(committer.SeenReview!.Diff!.Changes);
        Assert.Equal("EXAM_1", written.AssessmentCode);
    }

    [Fact]
    public async Task ALegacyLabelOnlyStagedChangeIsMappedToItsCanonicalCodeAndIsNotDrift()
    {
        // A legacy producer staged the write with the label only; the known Arabic
        // header maps to EXAM_1, so fresh validation targeting EXAM_1 is the same write.
        ImportReviewReport staged = ReviewWithDiff(Change("الفرض الأول", code: null));
        ImportReviewReport fresh = ReviewWithDiff(Change("الفرض الأول", "EXAM_1"));
        var validator = new ScriptedGradesValidator(fresh);
        var committer = new RecordingKindCommitter();
        ImportPipeline pipeline = Pipeline(validator, committer);

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", Rows(), staged, Context());

        var (result, failure) = await pipeline.CommitAsync(token, changesConfirmed: true);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.Equal(1, committer.Calls);
    }

    [Theory]
    [InlineData("WEIRD_A", "WEIRD_B", true)]
    [InlineData("WEIRD_A", "WEIRD_A", false)]
    public async Task UnknownUnresolvableLabelsAreComparedAsIs(
        string stagedLabel, string freshLabel, bool expectDrift)
    {
        ImportReviewReport staged = ReviewWithDiff(Change(stagedLabel, code: null));
        ImportReviewReport fresh = ReviewWithDiff(Change(freshLabel, code: null));
        var validator = new ScriptedGradesValidator(fresh);
        var committer = new RecordingKindCommitter();
        ImportPipeline pipeline = Pipeline(validator, committer);

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", Rows(), staged, Context());

        var (result, failure) = await pipeline.CommitAsync(token, changesConfirmed: true);

        if (expectDrift)
        {
            Assert.Null(result);
            Assert.Equal(ImportErrorCodes.AssessmentChanged, failure!.Code);
            Assert.Equal(0, committer.Calls);
        }
        else
        {
            Assert.Null(failure);
            Assert.NotNull(result);
            Assert.Equal(1, committer.Calls);
        }
    }

    [Fact]
    public async Task AWriteThatFreshValidationNoLongerNeedsIsNotDriftAndMayProceed()
    {
        // The database already holds the value (fresh validation produced no change for
        // it): a shrinking target set is not a drift and must not block the commit.
        ImportReviewReport staged = ReviewWithDiff(Change("الفرض الأول", "EXAM_1"));
        ImportReviewReport fresh = ReviewWithDiff();
        var validator = new ScriptedGradesValidator(fresh);
        var committer = new RecordingKindCommitter();
        ImportPipeline pipeline = Pipeline(validator, committer);

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", Rows(), staged, Context());

        var (result, failure) = await pipeline.CommitAsync(token, changesConfirmed: true);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.Equal(1, committer.Calls);
    }

    [Fact]
    public async Task ANewStudentTargetInFreshValidationIsDriftEvenForTheSameAssessment()
    {
        ImportReviewReport staged = ReviewWithDiff(Change("الفرض الأول", "EXAM_1"));
        ImportReviewReport fresh = ReviewWithDiff(
            Change("الفرض الأول", "EXAM_1"),
            new GradeChange(
                RowNumber: 19,
                StudentCode: "G100000002",
                StudentName: "Other Student",
                Assessment: "الفرض الأول",
                OldGrade: null,
                OldAbsence: null,
                NewGrade: 15,
                NewAbsence: null,
                AssessmentCode: "EXAM_1"));
        var validator = new ScriptedGradesValidator(fresh);
        var committer = new RecordingKindCommitter();
        ImportPipeline pipeline = Pipeline(validator, committer);

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", Rows(), staged, Context());

        var (result, failure) = await pipeline.CommitAsync(token, changesConfirmed: true);

        // The fresh target (G100000002, EXAM_1) was not in the staged review: drift.
        Assert.Null(result);
        Assert.Equal(ImportErrorCodes.AssessmentChanged, failure!.Code);
        Assert.Equal(0, committer.Calls);
    }
}
