using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class ImportPipelineClosedYearTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string ActorCycle = "collegial";

    private static readonly ActorContext PrincipalActor =
        new(1, ActorCycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Principal });

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear)
        {
            return string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class SwitchableCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsYearClosed { get; set; }
        public bool ThrowOnCheck { get; set; }

        public bool IsClosed(string schoolYear) => ThrowOnCheck
            ? throw new BusinessRuleException("Calendar unavailable", "CALENDAR_UNAVAILABLE")
            : IsYearClosed;
    }

    private sealed class TestReader : IKindImportReader
    {
        private readonly IReadOnlyDictionary<string, string?> _metadata;
        public int Calls { get; private set; }

        public TestReader(IReadOnlyDictionary<string, string?>? metadata = null)
        {
            _metadata = metadata ?? new Dictionary<string, string?>();
        }

        public ImportKind Kind => ImportKind.MassarStudents;

        public bool CanRead(string fileName) => true;

        public Task<IReadOnlyList<ImportRow>> ReadAsync(string path, ImportKind kind, CancellationToken ct = default)
        {
            throw new NotSupportedException("Pipeline should use ReadWithMetadataAsync for kind readers.");
        }

        public Task<ImportReadResult> ReadWithMetadataAsync(string path, CancellationToken ct = default)
        {
            Calls++;
            IReadOnlyList<ImportRow> rows =
            [
                new ImportRow(1, new Dictionary<string, string?> { ["code"] = "G123456789" }),
            ];
            return Task.FromResult(new ImportReadResult(rows, _metadata));
        }
    }

    [Theory]
    [InlineData("2025/2026")]
    [InlineData("2027/2028")]
    public async Task NonCurrentDestinationIsRefusedBeforeReadingSource(string schoolYear)
    {
        var reader = new TestReader();
        var pipeline = new ImportPipeline(
            readers: [reader],
            validators: [new TestValidator()],
            committers: [new TestCommitter()],
            actor: new StubActorProvider(PrincipalActor),
            clock: new ImportTestClock(2026));

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.MassarStudents, "students.xlsx", new ImportContext(schoolYear, "INST1", ActorCycle, 1));

        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, preview.Failure?.Code);
        Assert.Equal(ImportSaveState.NoneSaved, preview.Failure?.SaveState);
        Assert.Null(preview.Review);
        Assert.Null(preview.Token);
        Assert.Equal(0, reader.Calls);
    }

    private sealed class TestValidator : IImportValidator
    {
        public ImportKind Kind => ImportKind.MassarStudents;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows,
            string fileName,
            ImportContext context,
            CancellationToken ct = default)
        {
            return Task.FromResult(new ImportReviewReport(
                Kind,
                fileName,
                rows.Count,
                rows.Count,
                Array.Empty<RowReject>(),
                Array.Empty<string>(),
                CanCommit: true));
        }
    }

    private sealed class TestCommitter : IImportCommitter
    {
        public ImportKind Kind => ImportKind.MassarStudents;

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows,
            ImportReviewReport review,
            ImportContext context,
            CancellationToken ct = default)
        {
            return Task.FromResult(new ImportCommitResult(
                Kind,
                review.FileName,
                validRows.Count,
                0,
                Array.Empty<RowReject>(),
                ImportSaveState.FullySaved));
        }
    }

    private static ImportPipeline CreatePipeline(
        IAcademicWriteGuard guard,
        IReadOnlyDictionary<string, string?>? metadata = null,
        ImportStageStore? stageStore = null)
    {
        return new ImportPipeline(
            readers: [new TestReader(metadata)],
            validators: [new TestValidator()],
            committers: [new TestCommitter()],
            actor: new StubActorProvider(PrincipalActor),
            stages: stageStore,
            guard: guard);
    }

    [Fact]
    public async Task PreviewOnClosedDestinationYearReturnsYearClosedFailure()
    {
        StubActorProvider actorProvider = new(PrincipalActor);
        AcademicWriteGuard guard = new(actorProvider, new ClosedCalendarSnapshot(), new ImportTestClock(2026));
        ImportPipeline pipeline = CreatePipeline(guard);

        ImportContext context = new(ClosedYear, "INST1", ActorCycle, 1);
        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.MassarStudents, "students.xlsx", context);

        Assert.NotNull(preview.Failure);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, preview.Failure.Code);
        Assert.False(preview.CanCommit);
        Assert.Null(preview.Review);
    }

    [Fact]
    public async Task PreviewOnClosedFileMetadataYearReturnsYearClosedFailure()
    {
        StubActorProvider actorProvider = new(PrincipalActor);
        AcademicWriteGuard guard = new(actorProvider, new ClosedCalendarSnapshot(), new ImportTestClock(2026));
        Dictionary<string, string?> metadata = new(StringComparer.OrdinalIgnoreCase)
        {
            ["schoolYear"] = ClosedYear,
        };
        ImportPipeline pipeline = CreatePipeline(guard, metadata);

        ImportContext context = new(ActiveYear, "INST1", ActorCycle, 1);
        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.MassarStudents, "students.xlsx", context);

        Assert.NotNull(preview.Failure);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, preview.Failure.Code);
        Assert.False(preview.CanCommit);
    }

    [Fact]
    public async Task CommitOnClosedYearReturnsYearClosedFailure()
    {
        StubActorProvider actorProvider = new(PrincipalActor);
        ClosedCalendarSnapshot calendar = new();
        AcademicWriteGuard guard = new(actorProvider, calendar, new ImportTestClock(2026));
        ImportStageStore stageStore = new();
        ImportPipeline pipeline = CreatePipeline(guard, stageStore: stageStore);

        ImportContext closedContext = new(ClosedYear, "INST1", ActorCycle, 1);
        ImportReviewReport review = new(
            ImportKind.MassarStudents,
            "students.xlsx",
            1,
            1,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: true);

        ImportStageToken token = stageStore.Register(
            ImportKind.MassarStudents,
            "students.xlsx",
            "students.xlsx",
            null,
            [new ImportRow(1, new Dictionary<string, string?>())],
            review,
            closedContext,
            new Dictionary<string, string?>());

        (ImportCommitResult? result, ImportFailure? failure) = await pipeline.CommitAsync(token);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, failure.Code);
    }

    [Fact]
    public async Task ClosedYearRefusalAllowsRetryAfterReopening()
    {
        StubActorProvider actorProvider = new(PrincipalActor);
        var calendar = new SwitchableCalendarSnapshot();
        var guard = new AcademicWriteGuard(actorProvider, calendar, new ImportTestClock(2026));
        ImportPipeline pipeline = CreatePipeline(guard);
        ImportContext context = new(ActiveYear, "INST1", ActorCycle, 1);
        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.MassarStudents, "students.xlsx", context);
        Assert.NotNull(preview.Token);

        calendar.IsYearClosed = true;
        var (refused, failure) = await pipeline.CommitAsync(preview.Token);
        Assert.Null(refused);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, failure?.Code);

        calendar.IsYearClosed = false;
        var (committed, retryFailure) = await pipeline.CommitAsync(preview.Token);
        Assert.Null(retryFailure);
        Assert.NotNull(committed);
        Assert.Equal(1, committed.CommittedRows);
    }

    [Fact]
    public async Task CalendarFailureDuringCommitAllowsRetry()
    {
        var calendar = new SwitchableCalendarSnapshot();
        var guard = new AcademicWriteGuard(new StubActorProvider(PrincipalActor), calendar, new ImportTestClock(2026));
        ImportPipeline pipeline = CreatePipeline(guard);
        ImportContext context = new(ActiveYear, "INST1", ActorCycle, 1);
        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.MassarStudents, "students.xlsx", context);
        Assert.NotNull(preview.Token);

        calendar.ThrowOnCheck = true;
        var exception = await Assert.ThrowsAsync<BusinessRuleException>(() => pipeline.CommitAsync(preview.Token));
        Assert.Equal("CALENDAR_UNAVAILABLE", exception.Code);
        calendar.ThrowOnCheck = false;

        var (committed, failure) = await pipeline.CommitAsync(preview.Token);
        Assert.Null(failure);
        Assert.NotNull(committed);
    }

    [Fact]
    public async Task PreviewAndCommitOnActiveYearSucceedNormally()
    {
        StubActorProvider actorProvider = new(PrincipalActor);
        AcademicWriteGuard guard = new(actorProvider, new ClosedCalendarSnapshot(), new ImportTestClock(2026));
        ImportPipeline pipeline = CreatePipeline(guard);

        ImportContext context = new(ActiveYear, "INST1", ActorCycle, 1);
        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.MassarStudents, "students.xlsx", context);

        Assert.Null(preview.Failure);
        Assert.NotNull(preview.Review);
        Assert.True(preview.CanCommit);
        Assert.NotNull(preview.Token);

        (ImportCommitResult? result, ImportFailure? failure) = await pipeline.CommitAsync(preview.Token!);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.Equal(1, result.CommittedRows);
        Assert.Equal(ImportSaveState.FullySaved, result.SaveState);
    }
}
