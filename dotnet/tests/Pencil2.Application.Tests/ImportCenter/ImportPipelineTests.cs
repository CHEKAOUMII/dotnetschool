using Pencil2.Application.ImportCenter;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class ImportPipelineTests
{
    private static readonly IReadOnlySet<string> Writer = new HashSet<string> { "teacher" };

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
        public ImportKind Kind { get; init; } = ImportKind.MassarStudents;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows, string fileName, ImportContext context, CancellationToken ct = default)
        {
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

    private static ImportContext Context(IReadOnlySet<string>? roles, DateTime? lastImportUtc = null) =>
        new("2025/2026", "INST1", "collegial", 1, roles, lastImportUtc);

    private static ImportReviewReport GoodReview() =>
        new(ImportKind.MassarStudents, "f.csv", 1, 1, Array.Empty<RowReject>(), Array.Empty<string>(), true);

    [Fact]
    public async Task PreviewPassesKindToReaderAndReturnsTheValidatedRows()
    {
        var reader = new FakeReader();
        var pipeline = new ImportPipeline(new[] { reader }, new[] { new FakeValidator { Kind = ImportKind.StudentStatus } }, Array.Empty<IImportCommitter>());

        ImportPreview preview = await pipeline.PreviewWithRowsAsync(
            ImportKind.StudentStatus, "f.csv", Context(Writer));

        Assert.Equal(ImportKind.StudentStatus, reader.SeenKind);
        Assert.Single(preview.Rows);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("viewer")]
    public async Task CommitIsForbiddenWithoutWriteRole(string? role)
    {
        var committer = new FakeCommitter();
        var pipeline = new ImportPipeline(Array.Empty<IImportReader>(), Array.Empty<IImportValidator>(), new[] { committer });
        IReadOnlySet<string>? roles = role is null ? null : new HashSet<string> { role };

        var (result, failure) = await pipeline.CommitAsync(
            ImportKind.MassarStudents, Array.Empty<ImportRow>(), GoodReview(), Context(roles));

        Assert.Null(result);
        Assert.Equal(ImportErrorCodes.Forbidden, failure!.Code);
        Assert.Equal(ImportSaveState.NoneSaved, failure.SaveState);
        Assert.Equal(0, committer.Calls);
    }

    [Fact]
    public async Task CommitRunsForWriteRole()
    {
        var committer = new FakeCommitter();
        var pipeline = new ImportPipeline(Array.Empty<IImportReader>(), Array.Empty<IImportValidator>(), new[] { committer });

        var (result, failure) = await pipeline.CommitAsync(
            ImportKind.MassarStudents, Array.Empty<ImportRow>(), GoodReview(), Context(Writer));

        Assert.Null(failure);
        Assert.Equal(ImportSaveState.FullySaved, result!.SaveState);
        Assert.Equal(1, committer.Calls);
    }

    [Fact]
    public async Task CancelledCommitIsNotReportedAsRollback()
    {
        var committer = new FakeCommitter { Throw = new OperationCanceledException("cancelled") };
        var pipeline = new ImportPipeline(Array.Empty<IImportReader>(), Array.Empty<IImportValidator>(), new[] { committer });

        await Assert.ThrowsAsync<OperationCanceledException>(() => pipeline.CommitAsync(
            ImportKind.MassarStudents, Array.Empty<ImportRow>(), GoodReview(), Context(Writer)));

        Assert.Equal(1, committer.Calls);
    }

    [Fact]
    public async Task ValidatorFailureFailsClosedInsteadOfProducingAReview()
    {
        var validator = new FakeValidator { Throw = new InvalidOperationException("db down") };
        var pipeline = new ImportPipeline(new[] { new FakeReader() }, new[] { validator }, Array.Empty<IImportCommitter>());

        ImportPreview preview = await pipeline.PreviewWithRowsAsync(ImportKind.MassarStudents, "f.csv", Context(Writer));

        Assert.Null(preview.Review);
        Assert.Equal(ImportErrorCodes.StudentsUnavailable, preview.Failure!.Code);
        Assert.Equal(ImportSaveState.NoneSaved, preview.Failure.SaveState);
    }

    [Fact]
    public async Task StaleFileIsAWarningNotARejectedRow()
    {
        string path = Path.Combine(Path.GetTempPath(), $"stale-{Guid.NewGuid():N}.csv");
        await File.WriteAllTextAsync(path, "x");
        File.SetLastWriteTimeUtc(path, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        try
        {
            var pipeline = new ImportPipeline(new[] { new FakeReader() }, new[] { new FakeValidator() }, Array.Empty<IImportCommitter>());

            ImportPreview preview = await pipeline.PreviewWithRowsAsync(
                ImportKind.MassarStudents, path, Context(Writer, lastImportUtc: new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc)));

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
    [InlineData("", "", "والسلك التعليمي غير محددين")]
    [InlineData("", "collegial", "السنة الدراسية غير محددة")]
    [InlineData("2025/2026", "", "السلك التعليمي غير محدد")]
    public async Task PreviewFailsClosedWhenDestinationContextIsMissing(string schoolYear, string cycleCode, string expectedDetailSubstring)
    {
        var pipeline = new ImportPipeline(new[] { new FakeReader() }, new[] { new FakeValidator() }, Array.Empty<IImportCommitter>());
        var context = new ImportContext(schoolYear, "INST1", cycleCode, 1, Writer);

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

        var pipeline = new ImportPipeline(
            new[] { new FakeReader() },
            new[] { new FakeValidator() },
            Array.Empty<IImportCommitter>(),
            key => frMap.GetValueOrDefault(key, string.Empty));

        var context = new ImportContext("", "INST1", "collegial", 1, Writer);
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
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            Array.Empty<IImportValidator>(),
            new[] { committer },
            auditSink: sink);

        var (result, failure) = await pipeline.CommitAsync(
            ImportKind.MassarStudents, Array.Empty<ImportRow>(), GoodReview(), Context(Writer));

        Assert.Null(failure);
        Assert.NotNull(result);
        (ImportCommitResult recorded, ImportContext context) = Assert.Single(sink.Calls);
        Assert.Equal(ImportKind.MassarStudents, recorded.Kind);
        Assert.Equal("f.csv", recorded.FileName);
        Assert.Equal("collegial", context.CycleCode);
    }

    [Fact]
    public async Task PreviewAndNoOpCommitDoNotRecordAnImportAuditEvent()
    {
        var sink = new FakeAuditSink();
        var pipeline = new ImportPipeline(
            new[] { new FakeReader() },
            new[] { new FakeValidator() },
            Array.Empty<IImportCommitter>(),
            auditSink: sink);

        _ = await pipeline.PreviewWithRowsAsync(
            ImportKind.MassarStudents, "f.csv", Context(Writer));

        var noOpCommitter = new NoOpCommitter();
        var noOpPipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            Array.Empty<IImportValidator>(),
            new[] { noOpCommitter },
            auditSink: sink);

        var (noOpResult, noOpFailure) = await noOpPipeline.CommitAsync(
            ImportKind.MassarStudents, Array.Empty<ImportRow>(), GoodReview(), Context(Writer));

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

