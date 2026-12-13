using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class ImportPipelineTests
{
    public enum CompanionFileChange
    {
        Unchanged,
        Changed,
    }

    private static readonly ActorContext Writer =
        new(1, "collegial", new HashSet<string> { "directeur" });
    private static readonly ActorContext Viewer =
        new(1, "collegial", new HashSet<string> { "viewer" });
    private static readonly ActorContext NoRole =
        new(1, "collegial", new HashSet<string>());

    private sealed class FakeReader : IImportReader
    {
        public ImportKind? SeenKind;
        public int Calls;
        public bool CanRead(string fileName) => true;

        public Task<IReadOnlyList<ImportRow>> ReadAsync(string path, ImportKind kind, CancellationToken ct = default)
        {
            Calls++;
            SeenKind = kind;
            IReadOnlyList<ImportRow> rows = new[]
            {
                new ImportRow(1, new Dictionary<string, string?> { ["code"] = "G100000001" }),
            };
            return Task.FromResult(rows);
        }
    }

    private sealed class MultiRowReader : IImportReader
    {
        public bool CanRead(string fileName) => true;

        public Task<IReadOnlyList<ImportRow>> ReadAsync(string path, ImportKind kind, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ImportRow>>(new[]
            {
                new ImportRow(1, new Dictionary<string, string?> { ["code"] = "G100000001" }),
                new ImportRow(2, new Dictionary<string, string?> { ["code"] = "G100000002" }),
                new ImportRow(3, new Dictionary<string, string?> { ["code"] = "G100000003" }),
            });
    }

    private sealed record TestScopedPayload(IReadOnlySet<int> InScopeRowNumbers)
        : IScopedValidationPayload;

    private sealed class FakeKindReader : IKindImportReader
    {
        public int Calls;
        public bool CanReadValue { get; init; } = true;
        public Exception? Throw { get; init; }
        public Action? DuringRead { get; init; }
        public ImportKind Kind { get; init; } = ImportKind.Grades;
        public IReadOnlyDictionary<string, string?> Metadata { get; init; } =
            new Dictionary<string, string?>();

        public bool CanRead(string fileName) => CanReadValue;

        public Task<IReadOnlyList<ImportRow>> ReadAsync(
            string path, ImportKind kind, CancellationToken ct = default) =>
            throw new NotSupportedException("The pipeline must use ReadWithMetadataAsync.");

        public Task<ImportReadResult> ReadWithMetadataAsync(string path, CancellationToken ct = default)
        {
            Calls++;
            if (Throw is not null)
            {
                throw Throw;
            }

            DuringRead?.Invoke();
            IReadOnlyList<ImportRow> rows = new[]
            {
                new ImportRow(1, new Dictionary<string, string?> { ["code"] = "G100000001" }),
            };
            return Task.FromResult(new ImportReadResult(rows, Metadata));
        }
    }

    private sealed class FakeValidator : IImportValidator
    {
        public Exception? Throw;
        public ImportContext? SeenContext;
        public ImportKind Kind { get; init; } = ImportKind.MassarStudents;
        public IReadOnlyList<RowReject> Rejects { get; init; } = Array.Empty<RowReject>();
        public IReadOnlyList<RowReject> Warnings { get; init; } = Array.Empty<RowReject>();
        public Func<IReadOnlyList<ImportRow>, StudentRosterCoverage?>? StudentCoverageFactory { get; init; }
        public IImportValidationPayload? Payload { get; init; }

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows, string fileName, ImportContext context, CancellationToken ct = default)
        {
            SeenContext = context;
            if (Throw is not null)
            {
                throw Throw;
            }

            return Task.FromResult(new ImportReviewReport(
                Kind, fileName, rows.Count, rows.Count, Rejects, Array.Empty<string>(), true)
            {
                StudentCoverage = StudentCoverageFactory?.Invoke(rows),
                Warnings = Warnings,
                ValidationPayload = Payload,
            });
        }
    }

    private sealed class FakeCommitter : IImportCommitter
    {
        public ImportCommitResult? Outcome { get; init; }
        public int Calls;
        public Exception? Throw;
        public IReadOnlyList<ImportRow>? SeenRows;
        public ImportKind Kind { get; init; } = ImportKind.MassarStudents;

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows, ImportReviewReport review, ImportContext context,
            CancellationToken ct = default)
        {
            Calls++;
            SeenRows = validRows;
            if (Throw is not null)
            {
                throw Throw;
            }

            return Task.FromResult(Outcome ?? new ImportCommitResult(
                Kind, review.FileName, validRows.Count, 0, Array.Empty<RowReject>(), ImportSaveState.FullySaved));
        }
    }

    private sealed class FakeKindCommitter : IKindImportCommitter
    {
        public int Calls;
        public Exception? Throw;
        public ImportContext? SeenContext;
        public IReadOnlyDictionary<string, string?>? SeenMetadata;
        public string? SeenSourceSha256;

        public ImportKind Kind => ImportKind.Grades;

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows, ImportReviewReport review, ImportContext context,
            CancellationToken ct = default) =>
            throw new NotSupportedException("The pipeline must use the kind committer overload.");

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows, ImportReviewReport review, ImportContext context,
            IReadOnlyDictionary<string, string?> metadata, string? sourceSha256,
            CancellationToken ct = default)
        {
            Calls++;
            SeenContext = context;
            SeenMetadata = metadata;
            SeenSourceSha256 = sourceSha256;
            if (Throw is not null)
            {
                throw Throw;
            }

            return Task.FromResult(new ImportCommitResult(
                Kind, review.FileName, validRows.Count, 0, Array.Empty<RowReject>(),
                ImportSaveState.FullySaved)
            {
                BatchId = 77,
            });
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
            auditSink is null ? null : new ImmediateUnitOfWork(),
            clock: new ImportTestClock());

    private static ImportReviewReport GoodReview() =>
        new(ImportKind.MassarStudents, "f.csv", 1, 1, Array.Empty<RowReject>(), Array.Empty<string>(), true);

    [Theory]
    [InlineData(ImportKind.MassarStudents)]
    [InlineData(ImportKind.Grades)]
    [InlineData(ImportKind.Absences)]
    [InlineData(ImportKind.StudentStatus)]
    [InlineData(ImportKind.PprTeachers)]
    [InlineData(ImportKind.FetTimetable)]
    [InlineData(ImportKind.StudentArrivals)]
    [InlineData(ImportKind.StudentDepartures)]
    public async Task ReplayWriterReceivesEachOutcomeAndItsFailureAbortsCommit(ImportKind kind)
    {
        ImportCommitResult saved = new(kind, "f.csv", 1, 0, [], ImportSaveState.FullySaved);
        var partial = saved with { SaveState = ImportSaveState.PartiallySaved, Rejects = [new RowReject(2, "SKIP", "Skipped")] };
        var unchanged = saved with { CommittedRows = 0, SaveState = ImportSaveState.NoneSaved, IsNoOp = true };
        foreach (var outcome in new[] { saved, partial, unchanged })
        {
            var recorded = new List<ImportCommitResult>();
            var failure = new InvalidOperationException("Replay store unavailable");
            var pipeline = new ImportPipeline(
                [], [new FakeValidator { Kind = kind }], [new FakeCommitter { Kind = kind, Outcome = outcome }],
                new StubActorProvider(Writer), unitOfWork: new ImmediateUnitOfWork(), clock: new ImportTestClock(),
                beforeDataCommitCallback: (result, _) =>
                {
                    recorded.Add(result);
                    return recorded.Count == 1 ? Task.FromException(failure) : Task.CompletedTask;
                });
            ImportStageToken Stage() => pipeline.RegisterStageForTesting(
                kind, "f.csv", [new ImportRow(1, new Dictionary<string, string?>())],
                GoodReview() with { Kind = kind }, Context());

            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                pipeline.CommitAsync(Stage(), changesConfirmed: true));
            Assert.Same(failure, thrown);
            var (result, error) = await pipeline.CommitAsync(Stage(), changesConfirmed: true);
            Assert.Null(error);
            Assert.Equal(outcome, result);
            Assert.Equal([outcome, outcome], recorded);
        }
    }

    [Fact]
    public async Task PreviewPassesKindToReaderAndReturnsTheValidatedRowCount()
    {
        var reader = new FakeReader();
        var pipeline = Pipeline(new[] { reader }, new[] { new FakeValidator { Kind = ImportKind.StudentStatus } }, Array.Empty<IImportCommitter>());

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.StudentStatus, "f.csv", Context());

        Assert.Equal(ImportKind.StudentStatus, reader.SeenKind);
        Assert.Equal(1, preview.Review!.TotalRows);
        Assert.NotNull(preview.Token);
    }

    [Fact]
    public async Task CommitScopesRowsToTheFreshValidationPayloadGenerically()
    {
        var validator = new FakeValidator
        {
            Kind = ImportKind.StudentStatus,
            Payload = new TestScopedPayload(new HashSet<int> { 1, 3 }),
        };
        var committer = new FakeCommitter { Kind = ImportKind.StudentStatus };
        var pipeline = Pipeline(
            new[] { new MultiRowReader() }, new[] { validator }, new[] { committer });

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.StudentStatus, "f.csv", Context());

        Assert.NotNull(preview.Token);
        // The staged preview copy carries no payload (and none of its memory).
        Assert.Null(preview.Review!.ValidationPayload);

        (ImportCommitResult? result, ImportFailure? failure) =
            await pipeline.CommitAsync(preview.Token!);

        Assert.Null(failure);
        Assert.Equal(2, result!.CommittedRows);
        Assert.Equal<int>([1, 3], committer.SeenRows!.Select(r => r.RowNumber));
    }

    [Fact]
    public async Task KindSpecificReaderWinsOverTheGenericReader()
    {
        var generic = new FakeReader();
        var kind = new FakeKindReader();
        var pipeline = Pipeline(
            new IImportReader[] { generic, kind },
            new[] { new FakeValidator { Kind = ImportKind.Grades } },
            Array.Empty<IImportCommitter>());

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.Grades, "notes.xlsx", Context());

        Assert.Null(preview.Failure);
        Assert.Equal(1, kind.Calls);
        Assert.Equal(0, generic.Calls);
        Assert.Equal(1, preview.Review!.TotalRows);
        Assert.NotNull(preview.Token);
    }

    [Fact]
    public async Task AKindReaderThatCannotReadDoesNotFallBackToTheGenericReader()
    {
        var generic = new FakeReader();
        var kind = new FakeKindReader { CanReadValue = false };
        var pipeline = Pipeline(
            new IImportReader[] { generic, kind },
            new[] { new FakeValidator { Kind = ImportKind.Grades } },
            Array.Empty<IImportCommitter>());

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.Grades, "notes.xlsx", Context());

        Assert.Equal(ImportErrorCodes.InvalidFileStructure, preview.Failure!.Code);
        Assert.Equal(0, kind.Calls);
        Assert.Equal(0, generic.Calls);
    }

    [Fact]
    public async Task KindReaderMetadataFeedsThePreflight()
    {
        var kind = new FakeKindReader
        {
            Metadata = new Dictionary<string, string?>
            {
                ["schoolYear"] = "2024/2025",
                ["level"] = "الأولى إعدادي",
                ["section"] = "1APIC-1",
                ["school_name"] = "ثانوية اختبار",
            },
        };
        var pipeline = Pipeline(
            new IImportReader[] { kind },
            new[] { new FakeValidator { Kind = ImportKind.Grades } },
            Array.Empty<IImportCommitter>());

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.Grades, "notes.xlsx", Context());

        Assert.Equal(ImportErrorCodes.SchoolYearMismatch, preview.Failure!.Code);
        Assert.Equal(ImportSaveState.NoneSaved, preview.Failure.SaveState);
    }

    [Fact]
    public async Task ImportTemplateExceptionMapsToTemplateUnknown()
    {
        var kind = new FakeKindReader { Throw = new ImportTemplateException("not NotesCC") };
        var pipeline = Pipeline(
            new IImportReader[] { kind },
            new[] { new FakeValidator { Kind = ImportKind.Grades } },
            Array.Empty<IImportCommitter>());

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.Grades, "notes.xlsx", Context());

        Assert.Equal(ImportErrorCodes.TemplateUnknown, preview.Failure!.Code);
        Assert.Equal(ImportSaveState.NoneSaved, preview.Failure.SaveState);
        Assert.Null(preview.Review);
    }

    [Fact]
    public async Task CodedReaderFailurePreservesItsImportErrorCode()
    {
        var kind = new FakeKindReader
        {
            Kind = ImportKind.FetTimetable,
            Throw = new ImportReadException(ImportErrorCodes.FetNotSolved, "unsolved"),
        };
        var pipeline = Pipeline(
            new IImportReader[] { kind },
            new[] { new FakeValidator { Kind = ImportKind.FetTimetable } },
            Array.Empty<IImportCommitter>());

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.FetTimetable, "schedule.fet", Context());

        Assert.Equal(ImportErrorCodes.FetNotSolved, preview.Failure!.Code);
        Assert.Equal(ImportSaveState.NoneSaved, preview.Failure.SaveState);
        Assert.Null(preview.Review);
    }

    [Fact]
    public async Task NotesCcPreflightBlockCarriesTheSwitchSuggestion()
    {
        var kind = new FakeKindReader
        {
            Metadata = NotesCcPreflightFixtures.Extra(extra =>
                extra[NotesCcMetadataKeys.YearLabel] = "2024/2025"),
        };
        var pipeline = Pipeline(
            new IImportReader[] { kind },
            new[] { new FakeValidator { Kind = ImportKind.Grades } },
            Array.Empty<IImportCommitter>());

        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.Grades, "notes.xlsx", NotesCcPreflightFixtures.Context(cycleCode: "collegial"));

        Assert.Equal(ImportErrorCodes.SchoolYearMismatch, preview.Failure!.Code);
        DestinationSwitch target = Assert.IsType<DestinationSwitch>(preview.Failure.Switch);
        Assert.Equal("2024/2025", target.TargetSchoolYear);
        Assert.Null(target.TargetCycleCode);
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
    public async Task CommitPropagatesStudentCoverageFromFreshValidationToCommitResult()
    {
        var validator = new FakeValidator
        {
            Rejects = [new RowReject(2, ImportErrorCodes.UnknownStudentCodes, "unknown code")],
            StudentCoverageFactory = DepartedStudentsDetector.ExtractCoverage,
        };
        var committer = new FakeCommitter();
        var pipeline = Pipeline(
            Array.Empty<IImportReader>(), new[] { validator }, new[] { committer });
        IReadOnlyList<ImportRow> rows =
        [
            new(1, new Dictionary<string, string?>
            {
                ["code"] = " g100 000 001 ",
                ["section"] = "2-A",
            }),
            new(2, new Dictionary<string, string?>
            {
                ["code"] = "g999999999",
                ["section"] = "3-B",
            }),
        ];
        ImportReviewReport stagedReview = GoodReview() with
        {
            StudentCoverage = new StudentRosterCoverage(["STALE"], ["stale"]),
        };
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "students.xlsx", rows, stagedReview, Context());

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(failure);
        StudentRosterCoverage coverage = Assert.IsType<StudentRosterCoverage>(result!.StudentCoverage);
        Assert.Equal(["G100000001", "G999999999"], coverage.FileCodes.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(["2a", "3b"], coverage.CoveredSections.Order(StringComparer.Ordinal).ToArray());
        Assert.Single(committer.SeenRows!);
    }

    [Fact]
    public async Task ACellScopeRejectKeepsTheStudentRowForTheCommitter()
    {
        var committer = new FakeCommitter { Kind = ImportKind.Grades };
        var validator = new FakeValidator
        {
            Kind = ImportKind.Grades,
            Rejects = new[]
            {
                new RowReject(1, ImportErrorCodes.InvalidGrade, "bad cell") { Field = "EXAM_1" },
            },
        };
        var pipeline = Pipeline(
            Array.Empty<IImportReader>(), new[] { validator }, new[] { committer });
        IReadOnlyList<ImportRow> rows = new[]
        {
            new ImportRow(1, new Dictionary<string, string?> { ["code"] = "G100000001" }),
            new ImportRow(2, new Dictionary<string, string?> { ["code"] = "G100000002" }),
        };
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", rows, GoodReview(), Context());

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.NotNull(committer.SeenRows);
        Assert.Equal(2, committer.SeenRows.Count);
    }

    [Fact]
    public async Task ARowScopeRejectDropsTheStudentRow()
    {
        var committer = new FakeCommitter { Kind = ImportKind.Grades };
        var validator = new FakeValidator
        {
            Kind = ImportKind.Grades,
            Rejects = new[]
            {
                new RowReject(1, ImportErrorCodes.UnknownStudentCodes, "unknown code"),
            },
        };
        var pipeline = Pipeline(
            Array.Empty<IImportReader>(), new[] { validator }, new[] { committer });
        IReadOnlyList<ImportRow> rows = new[]
        {
            new ImportRow(1, new Dictionary<string, string?> { ["code"] = "G999999999" }),
            new ImportRow(2, new Dictionary<string, string?> { ["code"] = "G100000002" }),
        };
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", rows, GoodReview(), Context());

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(failure);
        Assert.NotNull(result);
        ImportRow row = Assert.Single(committer.SeenRows!);
        Assert.Equal(2, row.RowNumber);
    }

    [Fact]
    public async Task PreviewRejectsCallerCycleThatDiffersFromTheActor()
    {
        var pipeline = Pipeline(
            new[] { new FakeReader() }, new[] { new FakeValidator() }, Array.Empty<IImportCommitter>());
        var context = new ImportContext("2025/2026", "INST1", "qualifiant", 1);

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => pipeline.PreviewAsync(ImportKind.MassarStudents, "f.csv", context));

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

        ImportPreview preview = await pipeline.PreviewAsync(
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

        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.MassarStudents, "f.csv", Context());

        Assert.Null(preview.Review);
        Assert.Equal(ImportErrorCodes.StudentsUnavailable, preview.Failure!.Code);
        Assert.Equal(ImportSaveState.NoneSaved, preview.Failure.SaveState);
        Assert.DoesNotContain("db down", string.Join(" ", preview.Failure.Details));
    }

    [Fact]
    public async Task GradesValidatorFailureMapsToGradesUnavailable()
    {
        var validator = new FakeValidator
        {
            Kind = ImportKind.Grades,
            Throw = new BusinessRuleException("db down"),
        };
        var pipeline = Pipeline(new[] { new FakeReader() }, new[] { validator }, Array.Empty<IImportCommitter>());

        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.Grades, "f.csv", Context());

        Assert.Null(preview.Review);
        Assert.Equal(ImportErrorCodes.GradesUnavailable, preview.Failure!.Code);
        Assert.Equal(ImportSaveState.NoneSaved, preview.Failure.SaveState);
        Assert.DoesNotContain("db down", string.Join(" ", preview.Failure.Details));
    }

    [Theory]
    [InlineData(ImportKind.PprTeachers, ImportErrorCodes.TeachersUnavailable)]
    [InlineData(ImportKind.FetTimetable, ImportErrorCodes.TimetableUnavailable)]
    public async Task ValidatorFailureMapsUnavailableCodeByKind(ImportKind kind, string expectedCode)
    {
        var validator = new FakeValidator
        {
            Kind = kind,
            Throw = new BusinessRuleException("db down"),
        };
        var pipeline = Pipeline(new[] { new FakeReader() }, new[] { validator }, Array.Empty<IImportCommitter>());

        ImportPreview preview = await pipeline.PreviewAsync(kind, "f.csv", Context());

        Assert.Null(preview.Review);
        Assert.Equal(expectedCode, preview.Failure!.Code);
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
            var pipeline = Pipeline(new[] { new FakeReader() }, new[] { new FakeValidator() }, Array.Empty<IImportCommitter>());

            ImportPreview preview = await pipeline.PreviewAsync(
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

        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.MassarStudents, "f.csv", context);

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
    public async Task PreviewAsyncUsesPipelineLocalizeDelegate()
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
        ImportPreview preview = await pipeline.PreviewAsync(ImportKind.MassarStudents, "f.csv", context);

        Assert.NotNull(preview.Failure);
        string detail = Assert.Single(preview.Failure.Details);
        Assert.Contains("année scolaire non spécifiée", detail);
    }

    [Fact]
    public async Task KindCommitterReceivesReaderMetadataConfirmationAndBatchId()
    {
        var committer = new FakeKindCommitter();
        var sink = new FakeAuditSink();
        var pipeline = Pipeline(
            Array.Empty<IImportReader>(),
            new[] { new FakeValidator { Kind = ImportKind.Grades } },
            new[] { committer },
            auditSink: sink);
        Dictionary<string, string?> metadata = NotesCcPreflightFixtures.Extra();
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", Array.Empty<ImportRow>(), GoodReview(), Context(),
            metadata);

        var (result, failure) = await pipeline.CommitAsync(token, changesConfirmed: true);

        Assert.Null(failure);
        Assert.Equal(1, committer.Calls);
        Assert.NotNull(committer.SeenContext);
        Assert.True(committer.SeenContext.ChangesConfirmed);
        Assert.NotNull(committer.SeenMetadata);
        Assert.Equal("#0019#", committer.SeenMetadata[NotesCcMetadataKeys.SubjectCode]);
        Assert.Null(committer.SeenSourceSha256);
        Assert.Equal(77, result!.BatchId);
        (ImportCommitResult recorded, _) = Assert.Single(sink.Calls);
        Assert.Equal(77, recorded.BatchId);
    }

    [Fact]
    public async Task PlainCommitDoesNotSetTheGradeConfirmation()
    {
        var committer = new FakeKindCommitter();
        var pipeline = Pipeline(
            Array.Empty<IImportReader>(),
            new[] { new FakeValidator { Kind = ImportKind.Grades } },
            new[] { committer });
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", Array.Empty<ImportRow>(), GoodReview(), Context());

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(failure);
        Assert.NotNull(result);
        Assert.NotNull(committer.SeenContext);
        Assert.False(committer.SeenContext.ChangesConfirmed);
    }

    [Fact]
    public async Task PreviewPassesTheStagedSourceHashToTheKindCommitter()
    {
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "synthetic grade workbook bytes");
            var committer = new FakeKindCommitter();
            var reader = new FakeKindReader
            {
                Kind = ImportKind.Grades,
                Metadata = NotesCcPreflightFixtures.Extra(),
            };
            var pipeline = Pipeline(
                new IImportReader[] { reader },
                new[] { new FakeValidator { Kind = ImportKind.Grades } },
                new[] { committer },
                actor: new ActorContext(1, "secondary_collegial", new HashSet<string> { "directeur" }));

            ImportPreview preview = await pipeline.PreviewAsync(
                ImportKind.Grades, path, NotesCcPreflightFixtures.Context());
            Assert.Null(preview.Failure);
            Assert.NotNull(preview.Token);

            var (result, failure) = await pipeline.CommitAsync(preview.Token);

            Assert.Null(failure);
            Assert.NotNull(result);
            byte[] bytes = await File.ReadAllBytesAsync(path);
            Assert.Equal(
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),
                committer.SeenSourceSha256);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(CompanionFileChange.Unchanged)]
    [InlineData(CompanionFileChange.Changed)]
    public async Task CommitChecksCompanionHashAgainstPreview(CompanionFileChange companionFileChange)
    {
        string sourcePath = Path.Combine(
            Environment.CurrentDirectory, $"fet-source-{Guid.NewGuid():N}.fet");
        string companionPath = Path.Combine(
            Environment.CurrentDirectory, $"fet-companion-{Guid.NewGuid():N}_activities.xml");
        try
        {
            await File.WriteAllTextAsync(sourcePath, "<fet />");
            await File.WriteAllTextAsync(companionPath, "<Activities_Timetable />");

            var reader = new FakeKindReader
            {
                Kind = ImportKind.FetTimetable,
                Metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["companion_path"] = companionPath,
                    ["companion_sha256"] = Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(
                            await File.ReadAllBytesAsync(companionPath))),
                },
            };
            var committer = new FakeCommitter { Kind = ImportKind.FetTimetable };
            var pipeline = Pipeline(
                new IImportReader[] { reader },
                new[] { new FakeValidator { Kind = ImportKind.FetTimetable } },
                new[] { committer });

            ImportPreview preview = await pipeline.PreviewAsync(
                ImportKind.FetTimetable, sourcePath, Context());
            Assert.Null(preview.Failure);
            Assert.NotNull(preview.Token);

            if (companionFileChange == CompanionFileChange.Changed)
            {
                await File.WriteAllTextAsync(companionPath, "<Activities_Timetable changed=\"yes\" />");
            }

            var (result, failure) = await pipeline.CommitAsync(
                preview.Token, changesConfirmed: true);

            if (companionFileChange == CompanionFileChange.Changed)
            {
                Assert.Null(result);
                Assert.Equal(ImportErrorCodes.SourceChanged, failure!.Code);
                Assert.Equal(0, committer.Calls);
            }
            else
            {
                Assert.Null(failure);
                Assert.NotNull(result);
                Assert.Equal(1, committer.Calls);
            }
        }
        finally
        {
            File.Delete(sourcePath);
            File.Delete(companionPath);
        }
    }

    [Theory]
    [InlineData(FetTimetableErrorCodes.ReplacesExisting)]
    [InlineData(ImportErrorCodes.InstitutionCodeMismatch)]
    public async Task ExplicitReviewAcknowledgementIsRequiredAtCommit(string warningCode)
    {
        var reader = new FakeKindReader { Kind = ImportKind.FetTimetable };
        var committer = new FakeCommitter { Kind = ImportKind.FetTimetable };
        var validator = new FakeValidator
        {
            Kind = ImportKind.FetTimetable,
            Warnings = [new RowReject(-1, warningCode, null)],
        };
        var pipeline = Pipeline([reader], [validator], [committer]);
        ImportPreview preview = await pipeline.PreviewAsync(
            ImportKind.FetTimetable, "sample.fet", Context());
        Assert.Null(preview.Failure);
        Assert.NotNull(preview.Token);

        var (unconfirmedResult, unconfirmedFailure) = await pipeline.CommitAsync(preview.Token);
        Assert.Null(unconfirmedResult);
        Assert.Equal(warningCode, unconfirmedFailure!.Code);
        Assert.Equal(0, committer.Calls);

        var (confirmedResult, confirmedFailure) = await pipeline.CommitAsync(
            preview.Token, changesConfirmed: true);
        Assert.Null(confirmedFailure);
        Assert.NotNull(confirmedResult);
        Assert.Equal(1, committer.Calls);
    }

    [Fact]
    public async Task SourceRewrittenDuringTheReadIsRejectedBeforeStaging()
    {
        string path = Path.Combine(
            Environment.CurrentDirectory, $"fet-during-read-{Guid.NewGuid():N}.fet");
        try
        {
            await File.WriteAllTextAsync(path, "<fet />");
            var reader = new FakeKindReader
            {
                Kind = ImportKind.FetTimetable,
                DuringRead = () => File.WriteAllText(path, "<fet changed=\"yes\" />"),
            };
            var pipeline = Pipeline(
                [reader],
                [new FakeValidator { Kind = ImportKind.FetTimetable }],
                [new FakeCommitter { Kind = ImportKind.FetTimetable }]);

            ImportPreview preview = await pipeline.PreviewAsync(
                ImportKind.FetTimetable, path, Context());

            Assert.Null(preview.Review);
            Assert.Null(preview.Token);
            Assert.Equal(ImportErrorCodes.SourceChanged, preview.Failure!.Code);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task KindCommitterRefusalKeepsItsContractCode()
    {
        var committer = new FakeKindCommitter
        {
            Throw = new ImportCommitException(ImportErrorCodes.GradeChangesUnconfirmed),
        };
        var pipeline = Pipeline(
            Array.Empty<IImportReader>(),
            new[] { new FakeValidator { Kind = ImportKind.Grades } },
            new[] { committer });
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.Grades, "grades.xlsx", Array.Empty<ImportRow>(), GoodReview(), Context());

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(result);
        Assert.Equal(ImportErrorCodes.GradeChangesUnconfirmed, failure!.Code);
        Assert.Equal(ImportSaveState.NoneSaved, failure.SaveState);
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

        _ = await pipeline.PreviewAsync(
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

    [Fact]
    public async Task ImportExceptionsInheritUserFacingExceptionAndBlockedReviewUsesArabicRowPrefix()
    {
        var inner = new InvalidDataException("corrupt xml");
        var templateEx = new ImportTemplateException("wrong template", inner);
        var readEx = new ImportReadException(ImportErrorCodes.FetNotSolved, "unsolved", inner);
        var validationEx = new ImportValidationException(ImportErrorCodes.InvalidFileStructure, "bad header", inner);
        var commitEx = new ImportCommitException(ImportErrorCodes.GradeChangesUnconfirmed, "confirm required", inner);

        Assert.IsAssignableFrom<UserFacingException>(templateEx);
        Assert.Equal(ImportErrorCodes.TemplateUnknown, templateEx.Code);
        Assert.Same(inner, templateEx.InnerException);

        Assert.IsAssignableFrom<UserFacingException>(readEx);
        Assert.Equal(ImportErrorCodes.FetNotSolved, readEx.Code);
        Assert.Same(inner, readEx.InnerException);

        Assert.IsAssignableFrom<UserFacingException>(validationEx);
        Assert.Equal(ImportErrorCodes.InvalidFileStructure, validationEx.Code);
        Assert.Same(inner, validationEx.InnerException);

        Assert.IsAssignableFrom<UserFacingException>(commitEx);
        Assert.Equal(ImportErrorCodes.GradeChangesUnconfirmed, commitEx.Code);
        Assert.Same(inner, commitEx.InnerException);

        var blockedReview = new ImportReviewReport(
            ImportKind.MassarStudents,
            "students.xlsx",
            TotalRows: 1,
            ValidRows: 0,
            Rejects: [new RowReject(4, ImportErrorCodes.UnknownStudentCodes, null)],
            UnmappableCodes: [],
            CanCommit: false);
        var pipeline = Pipeline(
            Array.Empty<IImportReader>(),
            [new FakeValidator()],
            [new FakeCommitter()]);
        ImportStageToken token = pipeline.RegisterStageForTesting(
            ImportKind.MassarStudents, "students.xlsx", Array.Empty<ImportRow>(), blockedReview, Context());

        var (result, failure) = await pipeline.CommitAsync(token);

        Assert.Null(result);
        Assert.NotNull(failure);
        Assert.Equal(["السطر 4: " + ImportErrorCodes.UnknownStudentCodes], failure.Details);
    }
}
