// Pencil2 — GradesCommitter tests. The validator output (diff) is the committer's
// only accepted-cell input; these tests pin the mapping, confirmation gate and the
// batch/change ledger without touching a database.
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class GradesCommitterTests
{
    private const string Year = "2025/2026";
    private const string Code1 = "G100000001";
    private const string Code2 = "G100000002";
    private const string FileName = "ملف-نقط-تجريبي.xlsx";
    private const string Hash = "ABC123";

    private static readonly ActorContext Writer =
        new(7, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur });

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

    private sealed class RecordingGradeStore : IGradeStore
    {
        public List<GradeRecord> Saved { get; } = new();

        /// <summary>Old values the fake store pretends the updated cells held.</summary>
        public double? OldGrade { get; set; }

        public string? OldAbsence { get; set; }

        public Task<IReadOnlyList<GradeWriteResult>> SaveManyWithResultsAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
        {
            Saved.AddRange(records);
            IReadOnlyList<GradeWriteResult> results = records
                .Select((record, index) => new GradeWriteResult(
                    GradeId: 1000 + index + 1,
                    Action: OldGrade is null && OldAbsence is null
                        ? GradeImportChangeActions.Insert
                        : GradeImportChangeActions.Update,
                    OldGrade: OldGrade,
                    OldAbsence: OldAbsence,
                    NewGrade: record.Grade,
                    NewAbsence: record.Absence))
                .ToList();
            return Task.FromResult(results);
        }

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class RecordingImportStore : IGradeImportStore
    {
        public List<string> SubjectLabels { get; } = new();
        public List<GradeImportBatch> Batches { get; } = new();
        public List<GradeImportChange> Changes { get; } = new();
        public (int Inserted, int Updated)? Counts { get; private set; }
        public int NextBatchId { get; init; } = 42;

        public Task EnsureSubjectsAsync(
            IReadOnlyCollection<string> subjectLabels, CancellationToken ct = default)
        {
            SubjectLabels.AddRange(subjectLabels);
            return Task.CompletedTask;
        }

        public Task<int> CreateBatchAsync(GradeImportBatch batch, CancellationToken ct = default)
        {
            batch.Id = NextBatchId;
            Batches.Add(batch);
            return Task.FromResult(batch.Id);
        }

        public Task CompleteBatchAsync(
            int batchId, int inserted, int updated, CancellationToken ct = default)
        {
            Counts = (inserted, updated);
            return Task.CompletedTask;
        }

        public Task AddChangesAsync(
            IReadOnlyList<GradeImportChange> changes, CancellationToken ct = default)
        {
            Changes.AddRange(changes);
            return Task.CompletedTask;
        }

        public Task<GradeImportBatch?> GetBatchAsync(int batchId, CancellationToken ct = default) =>
            Task.FromResult(Batches.FirstOrDefault(batch => batch.Id == batchId));

        public Task<GradeImportBatch?> GetLatestOpenBatchAsync(
            string schoolYear,
            string cycleCode,
            string? section,
            string subjectCode,
            string? semester,
            CancellationToken ct = default) =>
            Task.FromResult(Batches.LastOrDefault());

        public Task<IReadOnlyList<GradeImportChange>> ListChangesAsync(
            int batchId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeImportChange>>(
                Changes.Where(change => change.BatchId == batchId).ToList());

        public Task<IReadOnlyList<GradeRecord>> ListGradesAsync(
            IReadOnlyCollection<int> gradeIds, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task DeleteGradesAsync(
            IReadOnlyCollection<int> gradeIds, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task RestoreGradesAsync(
            IReadOnlyList<GradeRestoreRow> rows, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task MarkBatchUndoneAsync(
            int batchId, DateTime undoneAtUtc, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private static ImportContext Context(bool confirmed = true) =>
        new(Year, NotesCcPreflightFixtures.SchoolCode, CycleCodes.Collegial, 7,
            InstitutionName: NotesCcPreflightFixtures.SchoolName,
            ChangesConfirmed: confirmed);

    private static ImportRow Row(int rowNumber, string code, string? massarId) =>
        new(rowNumber, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["code"] = code,
            ["massar_id"] = massarId,
        });

    private static GradeChange Change(
        string code,
        string assessmentLabel,
        double? newGrade,
        string? newAbsence,
        double? oldGrade = null,
        string? oldAbsence = null,
        string? assessmentCode = null) =>
        new(18, code, "تلميذ تجريبي", assessmentLabel,
            oldGrade, oldAbsence, newGrade, newAbsence, assessmentCode ?? string.Empty);

    private static ImportReviewReport Review(
        GradeChange[] changes, int newCount, int changedCount = 0) =>
        new(
            ImportKind.Grades,
            FileName,
            TotalRows: changes.Length,
            ValidRows: changes.Length,
            Rejects: Array.Empty<RowReject>(),
            UnmappableCodes: Array.Empty<string>(),
            CanCommit: newCount + changedCount > 0)
        {
            Diff = new GradeDiff(
                "1/1 · الرياضيات · الدورة الأولى · 2025/2026 · الثانوي الإعدادي",
                ["الفرض الأول", "الفرض الشفهي"],
                newCount,
                changedCount,
                Unchanged: 0,
                Kept: 0,
                RejectedCells: 0,
                changes),
        };

    private static (GradesCommitter Committer, RecordingGradeStore Grades, RecordingImportStore Import) Create()
    {
        var grades = new RecordingGradeStore();
        var import = new RecordingImportStore();
        var service = new GradeService(grades, new StubActor(Writer), clock: new ImportTestClock());
        var committer = new GradesCommitter(
            service, import, new ImmediateUnitOfWork(), new ImportTestClock());
        return (committer, grades, import);
    }

    [Fact]
    public async Task AConfirmedChangeFromTwelveToFifteenIsWrittenOnceAndSkipsTheEmptyCell()
    {
        (GradesCommitter committer, RecordingGradeStore grades, _) = Create();
        GradeChange[] changes =
        [
            Change(Code1, "الفرض الأول", newGrade: 15, newAbsence: null, oldGrade: 12, assessmentCode: "EXAM_1"),
        ];
        ImportReviewReport review = new(
            ImportKind.Grades,
            FileName,
            TotalRows: 1,
            ValidRows: 1,
            Rejects: [],
            UnmappableCodes: [],
            CanCommit: true)
        {
            Diff = new GradeDiff(
                "1/1 · الرياضيات · الدورة الأولى · 2025/2026 · الثانوي الإعدادي",
                ["الفرض الأول", "الفرض الثاني"],
                New: 0,
                Changed: 1,
                Unchanged: 0,
                Kept: 1,
                RejectedCells: 0,
                changes),
        };

        ImportCommitResult result = await committer.CommitAsync(
            [Row(18, Code1, "123456789")],
            review,
            Context(),
            NotesCcPreflightFixtures.Extra(),
            Hash);

        Assert.Equal(1, result.CommittedRows);
        GradeRecord saved = Assert.Single(grades.Saved);
        Assert.Equal(15, saved.Grade);
        Assert.Equal("EXAM_1", saved.Assessment);
    }

    [Fact]
    public async Task MapsEveryAcceptedCellWithTheDualWrittenSubject()
    {
        (GradesCommitter committer, RecordingGradeStore grades, RecordingImportStore import) = Create();
        IReadOnlyList<ImportRow> rows =
            [Row(18, Code1, "123456789"), Row(19, Code2, "987654321")];
        GradeChange[] changes =
        [
            Change(Code1, "الفرض الأول", newGrade: 14.5, newAbsence: null),
            Change(Code2, "الفرض الشفهي", newGrade: null, newAbsence: GradeValues.JustifiedAbsence),
        ];

        ImportCommitResult result = await committer.CommitAsync(
            rows,
            Review(changes, newCount: 2),
            Context(),
            NotesCcPreflightFixtures.Extra(),
            Hash);

        Assert.Equal(ImportSaveState.FullySaved, result.SaveState);
        Assert.Equal(2, result.CommittedRows);
        Assert.Equal(42, result.BatchId);
        Assert.Equal(
            ["الرياضيات (الفرض الشفهي)", "الرياضيات (فرض 1)"],
            import.SubjectLabels.OrderBy(label => label, StringComparer.Ordinal));

        Assert.Equal(2, grades.Saved.Count);
        GradeRecord first = grades.Saved[0];
        Assert.Equal(Code1, first.StudentCode);
        Assert.Equal("الرياضيات (فرض 1)", first.Subject);
        Assert.Equal("MATH", first.SubjectCode);
        Assert.Equal("EXAM_1", first.Assessment);
        Assert.Equal(14.5, first.Grade);
        Assert.Null(first.Absence);
        Assert.True(first.HasCellValue);
        Assert.Equal("1/1", first.Section);
        Assert.Equal("1", first.Semester);
        Assert.Equal(123456789, first.MassarStudentId);
        Assert.Equal(FileName, first.SourceFileName);
        Assert.Equal(Hash, first.SourceSha256);
        Assert.Equal(42, first.ImportBatchId);

        GradeRecord second = grades.Saved[1];
        Assert.Equal("ORAL", second.Assessment);
        Assert.Null(second.Grade);
        Assert.Equal(GradeValues.JustifiedAbsence, second.Absence);

        GradeImportBatch batch = Assert.Single(import.Batches);
        Assert.Equal(Year, batch.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, batch.CycleCode);
        Assert.Equal("1/1", batch.Section);
        Assert.Equal("MATH", batch.SubjectCode);
        Assert.Equal("1", batch.Semester);
        Assert.Equal(FileName, batch.FileName);
        Assert.Equal(Hash, batch.SourceSha256);
        Assert.Equal(7, batch.ActorUserId);
        Assert.Equal((2, 0), import.Counts);

        Assert.Equal(2, import.Changes.Count);
        Assert.All(import.Changes, change =>
        {
            Assert.Equal(42, change.BatchId);
            Assert.Equal(GradeImportChangeActions.Insert, change.Action);
        });
        Assert.Equal(14.5, import.Changes[0].NewGrade);
        Assert.Equal(GradeValues.JustifiedAbsence, import.Changes[1].NewAbsence);
    }

    [Fact]
    public async Task RefusesChangingStoredMarksWithoutConfirmation()
    {
        (GradesCommitter committer, RecordingGradeStore grades, RecordingImportStore import) = Create();
        GradeChange changed = Change(
            Code1, "الفرض الأول", newGrade: 16, newAbsence: null,
            oldGrade: 12, oldAbsence: null);

        ImportCommitException error = await Assert.ThrowsAsync<ImportCommitException>(() =>
            committer.CommitAsync(
                [Row(18, Code1, "1")],
                Review([changed], newCount: 0, changedCount: 1),
                Context(confirmed: false),
                NotesCcPreflightFixtures.Extra(),
                Hash));

        Assert.Equal(ImportErrorCodes.GradeChangesUnconfirmed, error.Code);
        Assert.Empty(grades.Saved);
        Assert.Empty(import.Batches);
        Assert.Empty(import.Changes);
    }

    [Fact]
    public async Task NewMarksDoNotRequireConfirmation()
    {
        (GradesCommitter committer, RecordingGradeStore grades, _) = Create();
        GradeChange added = Change(Code1, "الفرض الأول", newGrade: 11, newAbsence: null);

        ImportCommitResult result = await committer.CommitAsync(
            [Row(18, Code1, "1")],
            Review([added], newCount: 1),
            Context(confirmed: false),
            NotesCcPreflightFixtures.Extra(),
            Hash);

        Assert.Equal(ImportSaveState.FullySaved, result.SaveState);
        Assert.Single(grades.Saved);
    }

    [Fact]
    public async Task ConfirmedChangesStillWriteTheOldValuesToTheLedger()
    {
        (GradesCommitter committer, RecordingGradeStore grades, RecordingImportStore import) = Create();
        GradeChange changed = Change(
            Code1, "الفرض الأول", newGrade: 16, newAbsence: null,
            oldGrade: 12, oldAbsence: GradeValues.JustifiedAbsence);
        grades.OldGrade = 12;
        grades.OldAbsence = GradeValues.JustifiedAbsence;

        await committer.CommitAsync(
            [Row(18, Code1, "1")],
            Review([changed], newCount: 0, changedCount: 1),
            Context(confirmed: true),
            NotesCcPreflightFixtures.Extra(),
            Hash);

        Assert.Single(grades.Saved);
        GradeImportChange row = Assert.Single(import.Changes);
        Assert.Equal(12, row.OldGrade);
        Assert.Equal(GradeValues.JustifiedAbsence, row.OldAbsence);
        Assert.Equal(1001, row.GradeId);
    }

    [Fact]
    public async Task FreshValidationPayloadSuppliesSubjectAndSemesterWithoutMetadata()
    {
        (GradesCommitter committer, RecordingGradeStore grades, RecordingImportStore import) = Create();
        GradeChange change = Change(Code1, "الفرض الأول", newGrade: 13, newAbsence: null, assessmentCode: "EXAM_1");
        ImportReviewReport review = Review([change], newCount: 1) with
        {
            ValidationPayload = new GradesValidationPayload("MATH", "الرياضيات", "1"),
        };

        ImportCommitResult result = await committer.CommitAsync(
            [Row(18, Code1, "1")],
            review,
            Context(),
            new Dictionary<string, string?>(),
            Hash);

        Assert.Equal(1, result.CommittedRows);
        GradeRecord saved = Assert.Single(grades.Saved);
        Assert.Equal("MATH", saved.SubjectCode);
        Assert.Equal("الرياضيات (فرض 1)", saved.Subject);
        Assert.Equal("1", saved.Semester);
        Assert.Equal("MATH", Assert.Single(import.Batches).SubjectCode);
    }

    [Fact]
    public async Task MetadataContradictionsFailClosed()
    {
        (GradesCommitter committer, RecordingGradeStore grades, RecordingImportStore import) = Create();
        GradeChange added = Change(Code1, "الفرض الأول", newGrade: 11, newAbsence: null);

        ImportCommitException missingSubject = await Assert.ThrowsAsync<ImportCommitException>(() =>
            committer.CommitAsync(
                [Row(18, Code1, "1")],
                Review([added], newCount: 1),
                Context(),
                NotesCcPreflightFixtures.Extra(extra =>
                {
                    extra[NotesCcMetadataKeys.SubjectCode] = null;
                    extra[NotesCcMetadataKeys.SubjectLabel] = null;
                }),
                Hash));
        Assert.Equal(ImportErrorCodes.SubjectUnresolved, missingSubject.Code);

        ImportCommitException missingSemester = await Assert.ThrowsAsync<ImportCommitException>(() =>
            committer.CommitAsync(
                [Row(18, Code1, "1")],
                Review([added], newCount: 1),
                Context(),
                NotesCcPreflightFixtures.Extra(extra =>
                    extra[NotesCcMetadataKeys.Session] = "دورة غير معروفة"),
                Hash));
        Assert.Equal(ImportErrorCodes.SemesterUnresolved, missingSemester.Code);
        Assert.Empty(grades.Saved);
        Assert.Empty(import.Batches);
    }

    [Fact]
    public async Task MissingDiffIsRefusedBeforeAnyWrite()
    {
        (GradesCommitter committer, RecordingGradeStore grades, RecordingImportStore import) = Create();
        var review = new ImportReviewReport(
            ImportKind.Grades, FileName, 1, 1, Array.Empty<RowReject>(),
            Array.Empty<string>(), CanCommit: true);

        ImportCommitException error = await Assert.ThrowsAsync<ImportCommitException>(() =>
            committer.CommitAsync(
                [Row(18, Code1, "1")], review, Context(),
                NotesCcPreflightFixtures.Extra(), Hash));

        Assert.Equal(ImportErrorCodes.ImportUnavailable, error.Code);
        Assert.Empty(grades.Saved);
        Assert.Empty(import.Batches);
    }

    [Fact]
    public async Task ADisplayLabelChangeWithTheSameCanonicalCodeKeepsTheAssessmentTarget()
    {
        (GradesCommitter committer, RecordingGradeStore grades, RecordingImportStore import) = Create();
        // Fresh validation renamed the row-16 header but the marker (and thus the
        // canonical code) is unchanged: the write must keep its assessment identity.
        GradeChange change = Change(
            Code1, "عنوان معدل", newGrade: 14, newAbsence: null,
            assessmentCode: "EXAM_1");

        ImportCommitResult result = await committer.CommitAsync(
            [Row(18, Code1, "1")],
            Review([change], newCount: 1),
            Context(),
            NotesCcPreflightFixtures.Extra(),
            Hash);

        Assert.Equal(ImportSaveState.FullySaved, result.SaveState);
        GradeRecord saved = Assert.Single(grades.Saved);
        Assert.Equal("EXAM_1", saved.Assessment);
        Assert.Equal("الرياضيات (فرض 1)", saved.Subject);
        Assert.Equal(14, saved.Grade);
        Assert.Equal(["الرياضيات (فرض 1)"], import.SubjectLabels);
    }

    [Fact]
    public async Task AnUnknownCanonicalAssessmentCodeIsRefusedBeforeAnyWrite()
    {
        (GradesCommitter committer, RecordingGradeStore grades, RecordingImportStore import) = Create();
        GradeChange change = Change(
            Code1, "الفرض الأول", newGrade: 14, newAbsence: null,
            assessmentCode: "EXAM_99");

        ImportCommitException error = await Assert.ThrowsAsync<ImportCommitException>(() =>
            committer.CommitAsync(
                [Row(18, Code1, "1")],
                Review([change], newCount: 1),
                Context(),
                NotesCcPreflightFixtures.Extra(),
                Hash));

        Assert.Equal(ImportErrorCodes.AssessmentUnresolved, error.Code);
        Assert.Empty(grades.Saved);
        Assert.Empty(import.Batches);
        Assert.Empty(import.Changes);
    }

    [Fact]
    public async Task ALegacyLabelOnlyChangeStillResolvesTheKnownHeader()
    {
        (GradesCommitter committer, RecordingGradeStore grades, _) = Create();
        // No canonical code (legacy producer): the known Arabic header is the fallback.
        GradeChange change = Change(
            Code1, "الفرض الشفهي", newGrade: null, newAbsence: GradeValues.JustifiedAbsence,
            assessmentCode: null);

        ImportCommitResult result = await committer.CommitAsync(
            [Row(18, Code1, "1")],
            Review([change], newCount: 1),
            Context(),
            NotesCcPreflightFixtures.Extra(),
            Hash);

        Assert.Equal(ImportSaveState.FullySaved, result.SaveState);
        GradeRecord saved = Assert.Single(grades.Saved);
        Assert.Equal("ORAL", saved.Assessment);
        Assert.Equal("الرياضيات (الفرض الشفهي)", saved.Subject);
        Assert.Equal(GradeValues.JustifiedAbsence, saved.Absence);
    }

    [Fact]
    public async Task AChangeForAnUnacceptedRowIsRefused()
    {
        (GradesCommitter committer, RecordingGradeStore grades, RecordingImportStore import) = Create();
        GradeChange change = Change(Code2, "الفرض الأول", newGrade: 11, newAbsence: null);

        ImportCommitException error = await Assert.ThrowsAsync<ImportCommitException>(() =>
            committer.CommitAsync(
                [Row(18, Code1, "1")],
                Review([change], newCount: 1),
                Context(),
                NotesCcPreflightFixtures.Extra(),
                Hash));

        Assert.Equal(ImportErrorCodes.UnknownStudentCodes, error.Code);
        Assert.Empty(grades.Saved);
        Assert.Empty(import.Batches);
    }
}
