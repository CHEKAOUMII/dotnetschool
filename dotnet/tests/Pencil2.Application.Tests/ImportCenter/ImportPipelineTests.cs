using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class ImportPipelineTests
{
    private static readonly ActorContext Writer =
        new(1, "collegial", new HashSet<string> { "principal" });
    private static readonly ActorContext Viewer =
        new(1, "collegial", new HashSet<string> { "viewer" });
    private static readonly ActorContext NoRole =
        new(1, "collegial", new HashSet<string>());

    private sealed class FakeReader : IImportReader
    {
        public ImportKind? SeenKind;
        public bool CanRead(string fileName) => true;

        public Task<IReadOnlyList<ImportRow>> ReadAsync(string path, ImportKind kind, CancellationToken ct = default)
        {
            SeenKind = kind;
            IReadOnlyList<ImportRow> rows = new[]
            {
                new ImportRow(1, new Dictionary<string, string?> { ["code"] = "G100000001" }),
            };
            return Task.FromResult(rows);
        }
    }

    private sealed class FakeValidator : IImportValidator
    {
        public Exception? Throw;
        public ImportContext? SeenContext;
        public ImportKind Kind { get; init; } = ImportKind.MassarStudents;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows, string fileName, ImportContext context, CancellationToken ct = default)
        {
            SeenContext = context;
            if (Throw is not null)
            {
                throw Throw;
            }

            return Task.FromResult(new ImportReviewReport(
                Kind, fileName, rows.Count, rows.Count, Array.Empty<RowReject>(), Array.Empty<string>(), true));
        }
    }

    private sealed class FakeCommitter : IImportCommitter
    {
        public int Calls;
        public Exception? Throw;
        public ImportKind Kind { get; init; } = ImportKind.MassarStudents;

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows, ImportReviewReport review, ImportContext context,
            CancellationToken ct = default)
        {
            Calls++;
            if (Throw is not null)
            {
                throw Throw;
            }

            return Task.FromResult(new ImportCommitResult(
                Kind, review.FileName, validRows.Count, 0, Array.Empty<RowReject>(), ImportSaveState.FullySaved));
        }
    }

    private sealed class FakeAuditSink : IImportAuditSink
    {
        public List<(ImportCommitResult Result, ImportContext Context)> Calls { get; } = new();

        public Task RecordCommittedAsync(
            ImportCommitResult result, ImportContext context, CancellationToken ct = default)
        {
            Calls.Add((result, context));
            return Task.CompletedTask;
        }
    }

    private sealed class ImmediateUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(
            Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private static ImportContext Context(DateTime? lastImportUtc = null) =>
        new("2025/2026", "INST1", "collegial", 1, lastImportUtc);

    private static ImportPipeline Pipeline(
        IEnumerable<IImportReader> readers,
        IEnumerable<IImportValidator> validators,
        IEnumerable<IImportCommitter> committers,
        ActorContext? actor = null,
        Func<string, string>? localize = null,
        IImportAuditSink? auditSink = null) =>
        new(
            readers,
            validators,
            committers,
            new StubActorProvider(actor ?? Writer),
            localize,
            auditSink,
            auditSink is null ? null : new ImmediateUnitOfWork());

    private static ImportReviewReport GoodReview() =>
        new(ImportKind.MassarStudents, "f.csv", 1, 1, Array.Empty<RowReject>(), Array.Empty<string>(), true);

    [Fact]
    public async Task PreviewPassesKindToReaderAndReturnsTheValidatedRows()
    {
        var reader = new FakeReader();
        var pipeline = Pipeline(new[] { reader }, new[] { new FakeValidator { Kind = ImportKind.StudentStatus } }, Array.Empty<IImportCommitter>());

        ImportPreview preview = await pipeline.PreviewWithRowsAsync(
            ImportKind.StudentStatus, "f.csv", Context());

        Assert.Equal(ImportKind.StudentStatus, reader.SeenKind);
        Assert.Single(preview.Rows);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("viewer")]
    public async Task CommitIsForbiddenWithoutWriteRole(string? role)
    {
        var committer = new FakeCommitter();
        ActorContext actor = role is null
            ? NoRole
            : new ActorContext(1, "collegial", new HashSet<string> { role });
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(), Array.Empty<IImportValidator>(), new[] { committer },
            new StubActorProvider(actor));

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "f.csv", Array.Empty<ImportRow>(), GoodReview(), Context());
        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(result);
        Assert.Equal(ImportErrorCodes.Forbidden, failure!.Code);
        Assert.Equal(ImportSaveState.NoneSaved, failure.SaveState);
        Assert.Equal(0, committer.Calls);
    }

    [Fact]
    public async Task CommitRunsForWriteRole()
    {
        var committer = new FakeCommitter();
        var pipeline = Pipeline(
            Array.Empty<IImportReader>(), new[] { new FakeValidator() }, new[] { committer });

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "f.csv", Array.Empty<ImportRow>(), GoodReview(), Context());
        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(failure);
        Assert.Equal(ImportSaveState.FullySaved, result!.SaveState);
        Assert.Equal(1, committer.Calls);
    }

    [Fact]
    public async Task PreviewRejectsCallerCycleThatDiffersFromTheActor()
    {
        var pipeline = Pipeline(
            new[] { new FakeReader() }, new[] { new FakeValidator() }, Array.Empty<IImportCommitter>());
        var context = new ImportContext("2025/2026", "INST1", "qualifiant", 1);

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => pipeline.PreviewWithRowsAsync(ImportKind.MassarStudents, "f.csv", context));

        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
    }

    [Fact]
    public void StageRegistrationRejectsCallerActorIdThatDiffersFromTheActor()
    {
        var committer = new FakeCommitter();
        var pipeline = Pipeline(
            Array.Empty<IImportReader>(), Array.Empty<IImportValidator>(), new[] { committer });
        var context = new ImportContext("2025/2026", "INST1", "collegial", 99);

        AuthorizationException error = Assert.Throws<AuthorizationException>(
            () => pipeline.RegisterStageForTesting(
                ImportKind.MassarStudents, "f.csv", Array.Empty<ImportRow>(), GoodReview(), context));

        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
        Assert.Equal(0, committer.Calls);
    }

    [Fact]
    public async Task PreviewBindsTheSessionCycleAndUserIdIntoTheValidatorContext()
    {
        var validator = new FakeValidator();
        var pipeline = Pipeline(
            new[] { new FakeReader() }, new[] { validator }, Array.Empty<IImportCommitter>());
        var context = new ImportContext("2025/2026", "INST1", string.Empty, 0);

        ImportPreview preview = await pipeline.PreviewWithRowsAsync(
            ImportKind.MassarStudents, "f.csv", context);

        Assert.Null(preview.Failure);
        Assert.NotNull(validator.SeenContext);
        Assert.Equal("collegial", validator.SeenContext.CycleCode);
        Assert.Equal(1, validator.SeenContext.ActorUserId);
    }

    [Fact]
    public async Task CommitPropagatesUnexpectedCommitterFailure()
    {
        var committer = new FakeCommitter { Throw = new InvalidOperationException("db down") };
        var pipeline = Pipeline(
            Array.Empty<IImportReader>(), new[] { new FakeValidator() }, new[] { committer });
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "f.csv", Array.Empty<ImportRow>(), GoodReview(), Context());

        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.CommitAsync(token));

        Assert.Equal(1, committer.Calls);
    }

    [Fact]
    public async Task CancelledCommitIsNotReportedAsRollback()
    {
        var committer = new FakeCommitter { Throw = new OperationCanceledException("cancelled") };
        var pipeline = Pipeline(
            Array.Empty<IImportReader>(), new[] { new FakeValidator() }, new[] { committer });
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "f.csv", Array.Empty<ImportRow>(), GoodReview(), Context());

        await Assert.ThrowsAsync<OperationCanceledException>(() => pipeline.CommitAsync(token));

        Assert.Equal(1, committer.Calls);
    }

    [Fact]
    public async Task ValidatorUserFacingFailureFailsClosedInsteadOfProducingAReview()
    {
        var validator = new FakeValidator { Throw = new BusinessRuleException("db down") };
        var pipeline = Pipeline(new[] { new FakeReader() }, new[] { validator }, Array.Empty<IImportCommitter>());

        ImportPreview preview = await pipeline.PreviewWithRowsAsync(ImportKind.MassarStudents, "f.csv", Context());

        Assert.Null(preview.Review);
        Assert.Equal(ImportErrorCodes.StudentsUnavailable, preview.Failure!.Code);
        Assert.Equal(ImportSaveState.NoneSaved, preview.Failure.SaveState);
        Assert.DoesNotContain("db down", string.Join(" ", preview.Failure.Details));
    }

    [Fact]
    public async Task StaleFileIsAWarningNotARejectedRow()
    {
        string path = Path.Combine(Path.GetTempPath(), $"stale-{Guid.NewGuid():N}.csv");
        await File.WriteAllTextAsync(path, "x");
        File.SetLastWriteTimeUtc(path, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        try
        {
            var pipeline = Pipeline(new[] { new FakeReader() }, new[] { new FakeValidator() }, Array.Empty<IImportCommitter>());

            ImportPreview preview = await pipeline.PreviewWithRowsAsync(
                ImportKind.MassarStudents, path, Context(lastImportUtc: new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc)));

            Assert.Null(preview.Failure);
            Assert.Empty(preview.Review!.Rejects);
            Assert.Equal("STALE_FILE", Assert.Single(preview.Review.Warnings).Code);
            Assert.True(preview.Review.CanCommit);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("", "collegial", "السنة الدراسية غير محددة")]
    [InlineData("", "", "السنة الدراسية غير محددة")]
    public async Task PreviewFailsClosedWhenDestinationContextIsMissing(string schoolYear, string cycleCode, string expectedDetailSubstring)
    {
        var pipeline = Pipeline(new[] { new FakeReader() }, new[] { new FakeValidator() }, Array.Empty<IImportCommitter>());
        var context = new ImportContext(schoolYear, "INST1", cycleCode, 1);

        ImportPreview preview = await pipeline.PreviewWithRowsAsync(ImportKind.MassarStudents, "f.csv", context);

        Assert.Null(preview.Review);
        Assert.NotNull(preview.Failure);
        Assert.Equal(ImportErrorCodes.DestinationContextUnavailable, preview.Failure.Code);
        Assert.Equal(ImportSaveState.NoneSaved, preview.Failure.SaveState);
        string detail = Assert.Single(preview.Failure.Details);
        Assert.Contains(expectedDetailSubstring, detail);
    }

    [Fact]
    public void DestinationUnavailableDetailsReturnsEmptyWhenContextIsComplete()
    {
        var context = new ImportContext("2025/2026", "INST1", "collegial", 1);
        IReadOnlyList<string> details = ImportPipeline.DestinationUnavailableDetails(context);
        Assert.Empty(details);
    }

    [Theory]
    [InlineData("", "", "année scolaire et cycle non spécifiés")]
    [InlineData("", "collegial", "année scolaire non spécifiée")]
    [InlineData("2025/2026", "", "cycle d'enseignement non spécifié")]
    public void DestinationUnavailableDetailsUsesLocalizeDelegateWhenSupplied(string schoolYear, string cycleCode, string expectedSubstring)
    {
        var frMap = new Dictionary<string, string>
        {
            ["Import_Error_DESTINATION_CONTEXT_UNAVAILABLE"] = "Impossible de déterminer la destination d'enregistrement (année scolaire et cycle non spécifiés).",
            ["Import_Error_DESTINATION_YEAR_MISSING"] = "Impossible de déterminer la destination d'enregistrement (année scolaire non spécifiée).",
            ["Import_Error_DESTINATION_CYCLE_MISSING"] = "Impossible de déterminer la destination d'enregistrement (cycle d'enseignement non spécifié).",
        };

        var context = new ImportContext(schoolYear, "INST1", cycleCode, 1);
        IReadOnlyList<string> details = ImportPipeline.DestinationUnavailableDetails(context, key => frMap.GetValueOrDefault(key, string.Empty));

        string detail = Assert.Single(details);
        Assert.Contains(expectedSubstring, detail);
    }

    [Fact]
    public async Task PreviewWithRowsAsyncUsesPipelineLocalizeDelegate()
    {
        var frMap = new Dictionary<string, string>
        {
            ["Import_Error_DESTINATION_YEAR_MISSING"] = "Impossible de déterminer la destination d'enregistrement (année scolaire non spécifiée).",
        };

        var pipeline = Pipeline(
            new[] { new FakeReader() },
            new[] { new FakeValidator() },
            Array.Empty<IImportCommitter>(),
            localize: key => frMap.GetValueOrDefault(key, string.Empty));

        var context = new ImportContext("", "INST1", "collegial", 1);
        ImportPreview preview = await pipeline.PreviewWithRowsAsync(ImportKind.MassarStudents, "f.csv", context);

        Assert.NotNull(preview.Failure);
        string detail = Assert.Single(preview.Failure.Details);
        Assert.Contains("année scolaire non spécifiée", detail);
    }

    [Fact]
    public async Task CommittedImportRecordsExactlyOneAuditEvent()
    {
        var committer = new FakeCommitter();
        var sink = new FakeAuditSink();
        var pipeline = Pipeline(
            Array.Empty<IImportReader>(),
            new[] { new FakeValidator() },
            new[] { committer },
            auditSink: sink);

        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "f.csv", Array.Empty<ImportRow>(), GoodReview(), Context());
        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(failure);
        Assert.NotNull(result);
        (ImportCommitResult recorded, ImportContext context) = Assert.Single(sink.Calls);
        Assert.Equal(ImportKind.MassarStudents, recorded.Kind);
        Assert.Equal("f.csv", recorded.FileName);
        Assert.Equal("collegial", context.CycleCode);
    }

    [Fact]
    public void AuditSinkWithoutUnitOfWorkFailsClosed()
    {
        ArgumentException error = Assert.Throws<ArgumentException>(() => new ImportPipeline(
            Array.Empty<IImportReader>(),
            Array.Empty<IImportValidator>(),
            Array.Empty<IImportCommitter>(),
            new StubActorProvider(Writer),
            auditSink: new FakeAuditSink()));

        Assert.Contains("unit of work", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PreviewAndNoOpCommitDoNotRecordAnImportAuditEvent()
    {
        var sink = new FakeAuditSink();
        var pipeline = Pipeline(
            new[] { new FakeReader() },
            new[] { new FakeValidator() },
            Array.Empty<IImportCommitter>(),
            auditSink: sink);

        _ = await pipeline.PreviewWithRowsAsync(
            ImportKind.MassarStudents, "f.csv", Context());

        var noOpCommitter = new NoOpCommitter();
        var noOpPipeline = Pipeline(
            Array.Empty<IImportReader>(),
            new[] { new FakeValidator() },
            new[] { noOpCommitter },
            auditSink: sink);

        ImportStageToken noOpToken = noOpPipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "f.csv", Array.Empty<ImportRow>(), GoodReview(), Context());
        var (noOpResult, noOpFailure) = await noOpPipeline.CommitAsync(noOpToken);

        Assert.NotNull(noOpResult);
        Assert.Null(noOpFailure);
        Assert.Equal(ImportSaveState.NoneSaved, noOpResult.SaveState);
        Assert.Empty(sink.Calls);
    }

    private sealed class NoOpCommitter : IImportCommitter
    {
        public ImportKind Kind => ImportKind.MassarStudents;

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows, ImportReviewReport review, ImportContext context,
            CancellationToken ct = default) =>
            Task.FromResult(new ImportCommitResult(
                Kind, review.FileName, 0, 0, Array.Empty<RowReject>(), ImportSaveState.NoneSaved));
    }
}

