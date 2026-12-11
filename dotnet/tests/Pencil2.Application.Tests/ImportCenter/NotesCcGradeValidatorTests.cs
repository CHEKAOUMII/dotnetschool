// Pencil2 — NotesCC GradesValidator tests (design §5). Every cell-table row is
// covered, plus row warnings/rejects and the diff counts. All names and codes are
// synthetic; the workbook is never read here (rows are built directly).
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class NotesCcGradeValidatorTests
{
    private const string Code1 = "G100000001";
    private const string Code2 = "G100000002";
    private const string Code3 = "G100000003";
    private const string StoredName = "تلميذ تجريبي";
    private const string NotesFileName = "ملف-نقط-تجريبي.xlsx";

    private static readonly ImportContext Context =
        new("2025/2026", NotesCcPreflightFixtures.SchoolCode, CycleCodes.Collegial, 1);

    private sealed class FakeStudentRepo : IStudentRepository
    {
        public List<Student> Rows { get; } = new();

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>(Rows);

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeGradeStore : IGradeStore
    {
        public List<GradeImportCell> Cells { get; } = new();
        public List<string> RequestedCodes { get; } = new();
        public string? RequestedSubject { get; private set; }
        public string? RequestedSemester { get; private set; }

        public Task<IReadOnlyList<GradeImportCell>> ListImportCellsAsync(
            string schoolYear,
            string cycleCode,
            IReadOnlyCollection<string> studentCodes,
            string subjectCode,
            string semester,
            CancellationToken ct = default)
        {
            RequestedCodes.Clear();
            RequestedCodes.AddRange(studentCodes);
            RequestedSubject = subjectCode;
            RequestedSemester = semester;
            var wanted = new HashSet<string>(studentCodes, StringComparer.OrdinalIgnoreCase);
            IReadOnlyList<GradeImportCell> rows = Cells
                .Where(cell => wanted.Contains(cell.StudentCode))
                .ToList();
            return Task.FromResult(rows);
        }

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) => throw new NotImplementedException();
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private static Student Student(string code, string? name = null, string section = "1/1") => new()
    {
        Code = code,
        FullName = name ?? StoredName,
        Section = section,
        SchoolYear = "2025/2026",
        CycleCode = CycleCodes.Collegial,
        Level = "2A",
        SchoolName = NotesCcPreflightFixtures.SchoolName,
    };

    private static ImportRow Row(
        int rowNumber,
        string code,
        string name = StoredName,
        params (string Key, string? Value)[] cells)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["code"] = code,
            ["full_name"] = name,
        };
        foreach ((string key, string? value) in cells)
        {
            values[key] = value;
        }

        return new ImportRow(rowNumber, values);
    }

    private static IReadOnlyDictionary<string, string?> Metadata(
        Action<Dictionary<string, string?>>? customize = null) =>
        NotesCcPreflightFixtures.Metadata(customize).Extra;

    private static (GradesValidator Validator, FakeStudentRepo Students, FakeGradeStore Grades) Create(
        IEnumerable<Student>? students = null,
        IEnumerable<GradeImportCell>? stored = null)
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.AddRange(students ?? new[] { Student(Code1), Student(Code2), Student(Code3) });
        var gradeStore = new FakeGradeStore();
        gradeStore.Cells.AddRange(stored ?? Array.Empty<GradeImportCell>());
        return (new GradesValidator(studentRepo, gradeStore), studentRepo, gradeStore);
    }

    private static GradeImportCell Stored(
        string code,
        string assessment = "EXAM_1",
        double? grade = null,
        string? absence = null,
        int gradeId = 1) =>
        new(gradeId, code, assessment, grade, absence);

    [Fact]
    public async Task EmptyMarkAndEmptyAbsenceKeepAStoredMark()
    {
        (GradesValidator validator, _, _) = Create(stored: new[] { Stored(Code1, grade: 12) });

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1) }, NotesFileName, Context, Metadata());

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(0, diff.New);
        Assert.Equal(0, diff.Changed);
        Assert.Equal(0, diff.Unchanged);
        Assert.Equal(1, diff.Kept);
        Assert.Equal(0, diff.RejectedCells);
        Assert.Empty(diff.Changes);
        Assert.False(report.CanCommit);
        Assert.Empty(report.Rejects);
    }

    [Fact]
    public async Task FreshValidationCarriesTheResolvedSubjectAndSemesterPayload()
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            [Row(18, Code1, cells: [("mark.EXAM_1", "15")])],
            NotesFileName, Context, Metadata());

        Assert.IsAssignableFrom<IImportValidationPayload>(report.ValidationPayload);
    }

    [Fact]
    public async Task ASingleSpaceAbsenceMeansPresent()
    {
        (GradesValidator validator, _, _) = Create(stored: new[] { Stored(Code1, grade: 12) });

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("absence.EXAM_1", " ")]) },
            NotesFileName,
            Context,
            Metadata());

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(1, diff.Kept);
        Assert.Equal(0, diff.RejectedCells);
        Assert.Empty(report.Rejects);
        Assert.False(report.CanCommit);
    }

    [Fact]
    public async Task ChangingTwelveToFifteenKeepsTheEmptyCellsStoredMark()
    {
        (GradesValidator validator, _, _) = Create(stored:
        [
            Stored(Code1, "EXAM_1", grade: 12, gradeId: 1),
            Stored(Code1, "EXAM_2", grade: 14, gradeId: 2),
        ]);

        ImportReviewReport report = await validator.ValidateAsync(
            [Row(18, Code1, cells: [("mark.EXAM_1", "15")])],
            NotesFileName,
            Context,
            Metadata());

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(1, diff.Changed);
        Assert.Equal(1, diff.Kept);
        Assert.Equal(0, diff.New);
        Assert.True(report.CanCommit);
        GradeChange change = Assert.Single(diff.Changes);
        Assert.Equal(12, change.OldGrade);
        Assert.Equal(15, change.NewGrade);
        Assert.Equal("EXAM_1", change.AssessmentCode);
        Assert.DoesNotContain(diff.Changes, item => item.AssessmentCode == "EXAM_2");
    }

    [Fact]
    public async Task ANumberWritesANewMark()
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("mark.EXAM_1", "15.5")]) },
            NotesFileName,
            Context,
            Metadata());

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(1, diff.New);
        Assert.Equal(0, diff.Changed);
        Assert.True(report.CanCommit);
        GradeChange change = Assert.Single(diff.Changes);
        Assert.Equal(18, change.RowNumber);
        Assert.Equal(Code1, change.StudentCode);
        Assert.Equal(StoredName, change.StudentName);
        Assert.Equal("الفرض الأول", change.Assessment);
        Assert.Null(change.OldGrade);
        Assert.Null(change.OldAbsence);
        Assert.Equal(15.5, change.NewGrade);
        Assert.Null(change.NewAbsence);
    }

    [Fact]
    public async Task ANumberClearsAStoredJustifiedAbsence()
    {
        (GradesValidator validator, _, _) = Create(stored: new[]
        {
            Stored(Code1, grade: null, absence: GradeValues.JustifiedAbsence),
        });

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("mark.EXAM_1", "15")]) },
            NotesFileName,
            Context,
            Metadata());

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(1, diff.Changed);
        GradeChange change = Assert.Single(diff.Changes);
        Assert.Null(change.OldGrade);
        Assert.Equal(GradeValues.JustifiedAbsence, change.OldAbsence);
        Assert.Equal(15, change.NewGrade);
        Assert.Null(change.NewAbsence);
        Assert.True(report.CanCommit);
    }

    [Fact]
    public async Task AnUnchangedMarkIsCountedButNotAChange()
    {
        (GradesValidator validator, _, _) = Create(stored: new[] { Stored(Code1, grade: 15) });

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("mark.EXAM_1", "15")]) },
            NotesFileName,
            Context,
            Metadata());

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(1, diff.Unchanged);
        Assert.Equal(0, diff.New);
        Assert.Equal(0, diff.Changed);
        Assert.Empty(diff.Changes);
        Assert.False(report.CanCommit);
    }

    [Fact]
    public async Task AChangedMarkRecordsOldAndNewValues()
    {
        (GradesValidator validator, _, _) = Create(stored: new[] { Stored(Code1, grade: 12) });

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("mark.EXAM_1", "15")]) },
            NotesFileName,
            Context,
            Metadata());

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(1, diff.Changed);
        GradeChange change = Assert.Single(diff.Changes);
        Assert.Equal(12, change.OldGrade);
        Assert.Equal(15, change.NewGrade);
        Assert.True(report.CanCommit);
    }

    [Theory]
    [InlineData("20.5")]
    [InlineData("-0.5")]
    [InlineData("abc")]
    public async Task AnInvalidMarkRejectsOnlyThatCell(string mark)
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[]
            {
                Row(18, Code1, cells: [("mark.EXAM_1", mark), ("mark.EXAM_2", "14")]),
            },
            NotesFileName,
            Context,
            Metadata());

        RowReject reject = Assert.Single(report.Rejects);
        Assert.Equal(18, reject.RowNumber);
        Assert.Equal(ImportErrorCodes.InvalidGrade, reject.Code);
        Assert.Equal("EXAM_1", reject.Field);

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(1, diff.RejectedCells);
        Assert.Equal(1, diff.New);
        GradeChange change = Assert.Single(diff.Changes);
        Assert.Equal("الفرض الثاني", change.Assessment);
        Assert.Equal(14, change.NewGrade);
        Assert.True(report.CanCommit);
    }

    [Fact]
    public async Task AnInvalidRawMarkTextRejectsTheCell()
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("mark.EXAM_1.raw", "غير رقمي")]) },
            NotesFileName,
            Context,
            Metadata());

        RowReject reject = Assert.Single(report.Rejects);
        Assert.Equal(ImportErrorCodes.InvalidGrade, reject.Code);
        Assert.Equal("EXAM_1", reject.Field);
        Assert.False(report.CanCommit);
    }

    [Fact]
    public async Task AJustifiedAbsenceWritesNoMark()
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("absence.EXAM_1", "مبرر")]) },
            NotesFileName,
            Context,
            Metadata());

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(1, diff.New);
        GradeChange change = Assert.Single(diff.Changes);
        Assert.Null(change.NewGrade);
        Assert.Equal(GradeValues.JustifiedAbsence, change.NewAbsence);
        Assert.True(report.CanCommit);
    }

    [Fact]
    public async Task AJustifiedAbsenceClearsAStoredMark()
    {
        (GradesValidator validator, _, _) = Create(stored: new[] { Stored(Code1, grade: 12) });

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("absence.EXAM_1", "مبرر")]) },
            NotesFileName,
            Context,
            Metadata());

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(1, diff.Changed);
        GradeChange change = Assert.Single(diff.Changes);
        Assert.Equal(12, change.OldGrade);
        Assert.Null(change.NewGrade);
        Assert.Equal(GradeValues.JustifiedAbsence, change.NewAbsence);
    }

    [Fact]
    public async Task TheSameJustifiedAbsenceIsUnchanged()
    {
        (GradesValidator validator, _, _) = Create(stored: new[]
        {
            Stored(Code1, absence: GradeValues.JustifiedAbsence),
        });

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("absence.EXAM_1", "مبرر")]) },
            NotesFileName,
            Context,
            Metadata());

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(1, diff.Unchanged);
        Assert.Equal(0, diff.Changed);
        Assert.Empty(diff.Changes);
        Assert.False(report.CanCommit);
    }

    [Fact]
    public async Task AMarkWithAJustifiedAbsenceRejectsTheCell()
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[]
            {
                Row(18, Code1, cells: [("mark.EXAM_1", "15"), ("absence.EXAM_1", "مبرر")]),
            },
            NotesFileName,
            Context,
            Metadata());

        RowReject reject = Assert.Single(report.Rejects);
        Assert.Equal(ImportErrorCodes.AbsenceWithMark, reject.Code);
        Assert.Equal("EXAM_1", reject.Field);
        Assert.False(report.CanCommit);
    }

    [Theory]
    [InlineData("غائب")]
    [InlineData("Justified")]
    [InlineData("مبرر غير مبرر")]
    public async Task AnyOtherAbsenceTextRejectsTheCell(string absence)
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("absence.EXAM_1", absence)]) },
            NotesFileName,
            Context,
            Metadata());

        RowReject reject = Assert.Single(report.Rejects);
        Assert.Equal(ImportErrorCodes.InvalidAbsence, reject.Code);
        Assert.Equal("EXAM_1", reject.Field);
        Assert.False(report.CanCommit);
    }

    [Fact]
    public async Task AJustifiedAbsenceWithSurroundingSpacesIsStillJustified()
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("absence.EXAM_1", "  مبرر  ")]) },
            NotesFileName,
            Context,
            Metadata());

        Assert.Empty(report.Rejects);
        Assert.Equal(1, report.Diff!.New);
        Assert.True(report.CanCommit);
    }

    [Fact]
    public async Task AnUnknownCodeRejectsTheRowAndLeavesTheRestImportable()
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[]
            {
                Row(18, "G999999999", cells: [("mark.EXAM_1", "12")]),
                Row(19, Code1, cells: [("mark.EXAM_1", "14")]),
            },
            NotesFileName,
            Context,
            Metadata());

        RowReject reject = Assert.Single(report.Rejects);
        Assert.Equal(18, reject.RowNumber);
        Assert.Equal(ImportErrorCodes.UnknownStudentCodes, reject.Code);
        Assert.Null(reject.Field);
        Assert.Contains("G999999999", report.UnmappableCodes);
        Assert.Equal(1, report.ValidRows);
        Assert.True(report.CanCommit);
        Assert.Equal(1, report.Diff!.New);
    }

    [Fact]
    public async Task ADuplicateCodeWarnsAndTheLastRowWins()
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[]
            {
                Row(18, Code1, cells: [("mark.EXAM_1", "12")]),
                Row(19, Code1, cells: [("mark.EXAM_1", "16")]),
            },
            NotesFileName,
            Context,
            Metadata());

        RowReject warning = Assert.Single(report.Warnings);
        Assert.Equal(ImportErrorCodes.DuplicateGrade, warning.Code);
        Assert.Equal(19, warning.RowNumber);
        Assert.Equal(1, report.ValidRows);
        GradeChange change = Assert.Single(report.Diff!.Changes);
        Assert.Equal(19, change.RowNumber);
        Assert.Equal(16, change.NewGrade);
    }

    [Fact]
    public async Task ANameMismatchIsAWarning()
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[]
            {
                Row(18, Code1, name: "اسم آخر", cells: [("mark.EXAM_1", "12")]),
            },
            NotesFileName,
            Context,
            Metadata());

        RowReject warning = Assert.Single(report.Warnings);
        Assert.Equal(ImportErrorCodes.StudentNameMismatch, warning.Code);
        Assert.Equal(18, warning.RowNumber);
        Assert.Empty(report.Rejects);
        Assert.True(report.CanCommit);
    }

    [Fact]
    public async Task ASectionMismatchIsAWarning()
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code2, cells: [("mark.EXAM_1", "12")]) },
            NotesFileName,
            Context,
            Metadata(extra => extra[NotesCcMetadataKeys.Section] = "2/2"));

        Assert.Empty(report.Rejects);
        Assert.Contains(report.Warnings, w => w.Code == ImportErrorCodes.StudentSectionMismatch && w.RowNumber == 18);
        Assert.Contains(report.Warnings, w => w.Code == ImportErrorCodes.SectionUnknown && w.RowNumber == 0);
    }

    [Fact]
    public async Task AnUnknownFileSectionIsAWarning()
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("mark.EXAM_1", "12")]) },
            NotesFileName,
            Context,
            Metadata(extra => extra[NotesCcMetadataKeys.Section] = "9/9"));

        Assert.Contains(report.Warnings, w => w.Code == ImportErrorCodes.SectionUnknown && w.RowNumber == 0);
        Assert.Contains(report.Warnings, w => w.Code == ImportErrorCodes.StudentSectionMismatch && w.RowNumber == 18);
        Assert.Empty(report.Rejects);
    }

    [Fact]
    public async Task TheDiffCarriesTheCanonicalAssessmentCodeNextToTheLabel()
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[]
            {
                Row(18, Code1, cells: [("mark.EXAM_1", "12"), ("mark.EXAM_2", "14")]),
            },
            NotesFileName,
            Context,
            Metadata());

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(2, diff.Changes.Count);
        Assert.Collection(
            diff.Changes.OrderBy(change => change.AssessmentCode, StringComparer.Ordinal),
            first =>
            {
                Assert.Equal("EXAM_1", first.AssessmentCode);
                Assert.Equal("الفرض الأول", first.Assessment);
            },
            second =>
            {
                Assert.Equal("EXAM_2", second.AssessmentCode);
                Assert.Equal("الفرض الثاني", second.Assessment);
            });
    }

    [Fact]
    public async Task TheDiffCarriesTheDestinationAndAssessmentLabels()
    {
        (GradesValidator validator, _, _) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("mark.EXAM_1", "12")]) },
            NotesFileName,
            Context,
            Metadata());

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(
            "1/1 · الرياضيات · الدورة الأولى · 2025/2026 · الثانوي الإعدادي",
            diff.Destination);
        Assert.Collection(
            diff.Assessments,
            item => Assert.Equal("الفرض الأول", item),
            item => Assert.Equal("الفرض الثاني", item));
    }

    [Fact]
    public async Task TheDiffCountsNewChangedUnchangedKeptAndRejectedCells()
    {
        (GradesValidator validator, _, _) = Create(stored: new[]
        {
            Stored(Code1, grade: 10, gradeId: 1),
            Stored(Code2, grade: 14, gradeId: 2),
            Stored(Code3, grade: 8, gradeId: 3),
        });

        ImportReviewReport report = await validator.ValidateAsync(
            new[]
            {
                Row(18, Code1, cells: [("mark.EXAM_1", "12"), ("mark.EXAM_2", "15")]),
                Row(19, Code2),
                Row(20, Code3, cells: [("mark.EXAM_1", "8"), ("mark.EXAM_2", "21")]),
            },
            NotesFileName,
            Context,
            Metadata());

        GradeDiff diff = Assert.IsType<GradeDiff>(report.Diff);
        Assert.Equal(1, diff.New);
        Assert.Equal(1, diff.Changed);
        Assert.Equal(1, diff.Unchanged);
        Assert.Equal(1, diff.Kept);
        Assert.Equal(1, diff.RejectedCells);
        Assert.Equal(2, diff.Changes.Count);
        Assert.Single(report.Rejects);
        Assert.True(report.CanCommit);
    }

    [Fact]
    public async Task TheStoredLookupUsesTheResolvedSubjectAndSemester()
    {
        (GradesValidator validator, _, FakeGradeStore grades) = Create();

        _ = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("mark.EXAM_1", "12")]) },
            NotesFileName,
            Context,
            Metadata());

        Assert.Equal("MATH", grades.RequestedSubject);
        Assert.Equal("1", grades.RequestedSemester);
        string code = Assert.Single(grades.RequestedCodes);
        Assert.Equal(Code1, code);
    }

    public static TheoryData<Action<Dictionary<string, string?>>, string> MetadataFailures => new()
    {
        {
            extra =>
            {
                extra[NotesCcMetadataKeys.SubjectCode] = "";
                extra[NotesCcMetadataKeys.SubjectLabel] = "";
            },
            ImportErrorCodes.SubjectUnresolved
        },
        {
            extra => extra[NotesCcMetadataKeys.Session] = "",
            ImportErrorCodes.SemesterUnresolved
        },
        {
            extra => extra[NotesCcMetadataKeys.Markers] = "G:#999#",
            ImportErrorCodes.AssessmentUnresolved
        },
        {
            extra => extra[NotesCcMetadataKeys.Markers] = "",
            ImportErrorCodes.AssessmentUnresolved
        },
    };

    [Theory]
    [MemberData(nameof(MetadataFailures))]
    public async Task UnresolvedMetadataFailsClosed(
        Action<Dictionary<string, string?>> customize,
        string expectedCode)
    {
        (GradesValidator validator, _, FakeGradeStore grades) = Create();

        ImportReviewReport report = await validator.ValidateAsync(
            new[] { Row(18, Code1, cells: [("mark.EXAM_1", "12")]) },
            NotesFileName,
            Context,
            Metadata(customize));

        RowReject reject = Assert.Single(report.Rejects);
        Assert.Equal(0, reject.RowNumber);
        Assert.Equal(expectedCode, reject.Code);
        Assert.False(report.CanCommit);
        Assert.Null(report.Diff);
        Assert.Empty(grades.RequestedCodes);
    }
}
