using System.Text.Json;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Fet;

public sealed class FetTimetableValidatorTests
{
    private const string Year = "2025/2026";
    private const string Institution = "10401E";
    private static readonly string[] ExpectedSlotRejectCodes =
    [
        FetTimetableErrorCodes.SlotConflict,
        FetTimetableErrorCodes.DayUnknown,
        FetTimetableErrorCodes.HourOutOfRange,
        FetTimetableErrorCodes.ActivityNoTeacher,
    ];
    private static readonly int[] ExpectedSlotRejectRows = [2, 3, 4, 5];
    private static readonly string[] ExpectedSummarySubjects =
    [
        "9999",
        "الرياضيات",
        "العلوم",
        "الفيزياء",
    ];
    private static readonly string[] ExpectedSummaryClasses = ["TC1", "TC2", "TC3"];

    private sealed class MemoryTeacherImportStore : ITeacherImportStore
    {
        public IReadOnlyList<Teacher> Teachers { get; set; } = Array.Empty<Teacher>();
        public IReadOnlyList<TeacherAlias> Aliases { get; set; } = Array.Empty<TeacherAlias>();

        public Task<IReadOnlyList<Teacher>> ListByYearAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(Teachers);

        public Task<int> AddAsync(Teacher teacher, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task UpdateAsync(Teacher teacher, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(Aliases);

        public Task UpsertAliasAsync(
            int teacherId,
            string schoolYear,
            string aliasName,
            string source,
            CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private sealed class MemoryTimetableDataStore : ITimetableDataStore
    {
        public Dictionary<(string SchoolYear, string CycleCode), TimetableDataRow> Documents { get; } = new();

        public string? SavedSchoolYear { get; private set; }
        public string? SavedCycleCode { get; private set; }
        public string? SavedJson { get; private set; }

        public Task<TimetableDataRow?> GetAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(Documents.GetValueOrDefault((schoolYear, cycleCode)));

        public Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TimetableDataRow>>(
                Documents.Where(kvp => kvp.Key.SchoolYear == schoolYear).Select(kvp => kvp.Value).ToList());

        public Task UpsertAsync(
            string schoolYear,
            string cycleCode,
            string json,
            int? expectedRevision = null,
            string? expectedGenerationId = null,
            string? policyJson = null,
            CancellationToken ct = default)
        {
            SavedSchoolYear = schoolYear;
            SavedCycleCode = cycleCode;
            SavedJson = json;
            int nextRev = Documents.TryGetValue((schoolYear, cycleCode), out var existing) ? existing.Revision + 1 : 1;
            string genId = existing is not null ? existing.GenerationId : Guid.NewGuid().ToString();
            Documents[(schoolYear, cycleCode)] = new TimetableDataRow
            {
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                DataJson = json,
                Revision = nextRev,
                GenerationId = genId,
                PolicyJson = policyJson ?? existing?.PolicyJson,
            };
            return Task.CompletedTask;
        }

        public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct = default) =>
            UpsertAsync(schoolYear, cycleCode, json, null, null, null, ct);

        public Task DeleteAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            Documents.Remove((schoolYear, cycleCode));
            return Task.CompletedTask;
        }
    }

    private sealed class ImmediateUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
            work(ct);
    }

    private static ImportContext Context(string cycle = CycleCodes.Qualifiant) =>
        new(Year, Institution, cycle, 7);

    private sealed record FetRowSpec(int Number)
    {
        public string Teacher { get; init; } = "مريم العلمي";
        public string Day { get; init; } = "الاثنين";
        public string Period { get; init; } = "morning";
        public string Slot { get; init; } = "H1";
        public string Cycle { get; init; } = CycleCodes.Qualifiant;
        public string SubjectRaw { get; init; } = "0019";
        public string Subject { get; init; } = "الرياضيات";
        public string ClassName { get; init; } = "TC1";
        public string? StudentsAll { get; init; }
    }

    private static ImportRow Row(int number) => Row(new FetRowSpec(number));

    private static ImportRow Row(FetRowSpec spec)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["teacher_raw"] = spec.Teacher,
            ["day_ar"] = spec.Day,
            ["period"] = spec.Period,
            ["slot_key"] = spec.Slot,
            ["class_cycle"] = spec.Cycle,
            ["subject_raw"] = spec.SubjectRaw,
            ["subject"] = spec.Subject,
            ["class"] = spec.ClassName,
        };
        if (spec.StudentsAll is not null)
        {
            values["students_all"] = spec.StudentsAll;
        }

        return new ImportRow(spec.Number, values);
    }

    private static FetTimetableValidator Validator(
        MemoryTimetableDataStore? timetableStore = null) =>
        Validator(new MemoryTeacherImportStore(), timetableStore);

    private static FetTimetableValidator Validator(
        MemoryTeacherImportStore teacherStore,
        MemoryTimetableDataStore? timetableStore = null) =>
        new(teacherStore, timetableStore ?? new MemoryTimetableDataStore());

    private static Teacher Teacher(int id, string name, string? cin = null) =>
        new()
        {
            Id = id,
            SchoolYear = Year,
            FullName = name,
            Cin = cin,
        };

    private static TeacherAlias Alias(int teacherId, string name) =>
        new()
        {
            TeacherId = teacherId,
            SchoolYear = Year,
            AliasName = name,
            AliasNormalized = name,
        };

    [Fact]
    public async Task MixedFileSkipsPureForeignSlotsAndRejectsUnresolvedSlots()
    {
        FetTimetableValidator validator = Validator();
        ImportRow[] rows =
        [
            Row(1),
            Row(new FetRowSpec(2) { Teacher = "سعيد", Cycle = CycleCodes.Collegial }),
            Row(new FetRowSpec(3) { Teacher = "منير", Cycle = "" }),
        ];

        ImportReviewReport review = await validator.ValidateAsync(rows, "sample.fet", Context());

        Assert.Equal(1, review.ValidRows);
        Assert.True(review.CanCommit);
        RowReject reject = Assert.Single(review.Rejects);
        Assert.Equal(3, reject.RowNumber);
        Assert.Equal(FetTimetableErrorCodes.ClassCycleUnknown, reject.Code);
        FetTimetableSummary summary = Assert.IsType<FetTimetableSummary>(review.FetSummary);
        Assert.Equal(1, summary.SkippedOtherCycleSlots);
        Assert.Equal([CycleCodes.Collegial], summary.SkippedOtherCycleCodes);
        Assert.Empty(review.UnmappableCodes);
        RowReject skipped = Assert.Single(
            review.Warnings,
            warning => warning.Code == FetTimetableErrorCodes.OtherCycleSkipped);
        Assert.Contains("1 حصة", skipped.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(
            review.Warnings,
            warning => warning.Code == FetTimetableErrorCodes.ClassCycleUnknown);
    }

    [Fact]
    public async Task CannotCommitWhenEveryPlacedSlotBelongsToAnotherCycle()
    {
        FetTimetableValidator validator = Validator();
        ImportReviewReport review = await validator.ValidateAsync(
            [Row(new FetRowSpec(1) { Cycle = CycleCodes.Collegial })],
            "sample.fet",
            Context());

        Assert.Equal(0, review.ValidRows);
        Assert.False(review.CanCommit);
        Assert.Empty(review.Rejects);
        Assert.Contains(review.Warnings, warning => warning.Code == FetTimetableErrorCodes.OtherCycleSkipped);
    }

    [Fact]
    public async Task ValidateAsyncPopulatesSkippedOtherCycleCodesInFirstSeenOrder()
    {
        FetTimetableValidator validator = Validator();
        ImportRow[] rows =
        [
            Row(new FetRowSpec(1) { Cycle = CycleCodes.Collegial, Slot = "H1" }),
            Row(new FetRowSpec(2) { Cycle = CycleCodes.Primary, Slot = "H2" }),
            Row(new FetRowSpec(3) { Cycle = CycleCodes.Collegial, Slot = "H3" }),
            Row(new FetRowSpec(4) { Cycle = CycleCodes.Qualifiant, Slot = "H4" }),
        ];

        ImportReviewReport review = await validator.ValidateAsync(rows, "sample.fet", Context());
        FetTimetableSummary summary = Assert.IsType<FetTimetableSummary>(review.FetSummary);

        Assert.Equal(1, review.ValidRows);
        Assert.Equal(3, summary.SkippedOtherCycleSlots);
        Assert.Equal(
            [CycleCodes.Collegial, CycleCodes.Primary],
            summary.SkippedOtherCycleCodes);
    }

    [Fact]
    public async Task RejectsUnknownDaysOutOfRangeSlotsMissingTeachersAndLaterSlotConflicts()
    {
        FetTimetableValidator validator = Validator();
        ImportRow[] rows =
        [
            Row(1),
            Row(2),
            Row(new FetRowSpec(3) { Day = "اليوم الثامن" }),
            Row(new FetRowSpec(4) { Slot = "H9" }),
            Row(new FetRowSpec(5) { Teacher = "" }),
        ];

        ImportReviewReport review = await validator.ValidateAsync(rows, "sample.fet", Context());

        Assert.Equal(1, review.ValidRows);
        Assert.Equal(ExpectedSlotRejectCodes, review.Rejects.Select(reject => reject.Code));
        Assert.Equal(ExpectedSlotRejectRows, review.Rejects.Select(reject => reject.RowNumber));
    }

    [Fact]
    public async Task AcceptsHourEightButRejectsHourNineAndUnsupportedPeriods()
    {
        FetTimetableValidator validator = Validator();
        ImportRow[] rows =
        [
            Row(new FetRowSpec(1) { Period = "afternoon", Slot = "H8" }),
            Row(new FetRowSpec(2) { Period = "morning", Slot = "H9" }),
            Row(new FetRowSpec(3) { Period = "evening", Slot = "H8" }),
        ];

        ImportReviewReport review = await validator.ValidateAsync(rows, "sample.fet", Context());

        Assert.Equal(1, review.ValidRows);
        Assert.Collection(
            review.Rejects,
            reject =>
            {
                Assert.Equal(2, reject.RowNumber);
                Assert.Equal(FetTimetableErrorCodes.HourOutOfRange, reject.Code);
            },
            reject =>
            {
                Assert.Equal(3, reject.RowNumber);
                Assert.Equal(FetTimetableErrorCodes.HourOutOfRange, reject.Code);
            });
    }

    [Fact]
    public async Task WarnsWhenTheImportWillReplaceStoredData()
    {
        var store = new MemoryTimetableDataStore();
        store.Documents[(Year, CycleCodes.Qualifiant)] = new TimetableDataRow
        {
            SchoolYear = Year,
            CycleCode = CycleCodes.Qualifiant,
            DataJson = "stored-json",
        };
        FetTimetableValidator validator = Validator(store);

        ImportReviewReport review = await validator.ValidateAsync(
            [Row(1)],
            "sample.fet",
            Context());

        Assert.Contains(review.Warnings, warning => warning.Code == FetTimetableErrorCodes.ReplacesExisting);
    }

    [Fact]
    public async Task WarnsWhenAFourDigitSubjectCodeWasNotTranslated()
    {
        FetTimetableValidator validator = Validator();
        ImportReviewReport review = await validator.ValidateAsync(
            [Row(new FetRowSpec(1) { SubjectRaw = "9999", Subject = "9999" })],
            "sample.fet",
            Context(),
            new Dictionary<string, string?> { ["school_code"] = Institution });

        Assert.Contains(review.Warnings, warning => warning.Code == FetTimetableErrorCodes.SubjectCodeUnknown);
        Assert.Equal("9999", Assert.Single(review.UnmappableCodes));
    }

    [Fact]
    public async Task WarnsOncePerUnmatchedSubject()
    {
        FetTimetableValidator validator = Validator();
        ImportRow[] rows =
        [
            Row(new FetRowSpec(1) { Subject = "علوم 4", SubjectRaw = "علوم 4" }),
            Row(new FetRowSpec(2) { Slot = "H2", Subject = "علوم 4", SubjectRaw = "علوم 4" }),
            Row(new FetRowSpec(3) { Slot = "H3", Subject = "الرياضيات", SubjectRaw = "0019" }),
        ];

        ImportReviewReport review = await validator.ValidateAsync(rows, "sample.fet", Context());

        RowReject warning = Assert.Single(
            review.Warnings,
            w => w.Code == FetTimetableErrorCodes.SubjectUnmatched);
        Assert.Contains("علوم 4", warning.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReportsTeacherResolutionCountsKeptAndSkippedSlotsAndDistinctLabels()
    {
        var teacherStore = new MemoryTeacherImportStore
        {
            Teachers =
            [
                Teacher(1, "أستاذ CIN", "M123"),
                Teacher(2, "ليلى الإدريسي"),
                Teacher(3, "سعيد المرابط"),
                Teacher(4, "المرابط سعيد"),
            ],
            Aliases = [Alias(2, "اسم قديم")],
        };
        FetTimetableValidator validator = Validator(teacherStore);
        ImportRow[] rows =
        [
            Row(new FetRowSpec(1) { Teacher = "M123", Slot = "H1" }),
            Row(new FetRowSpec(2) { Teacher = "اسم قديم", Slot = "H2" }),
            Row(new FetRowSpec(3) { Teacher = "ليلى الإدريسي", Slot = "H3", ClassName = "TC2", Subject = "الفيزياء", SubjectRaw = "0023" }),
            Row(new FetRowSpec(4) { Teacher = "المرابط سعيد", Slot = "H4" }),
            Row(new FetRowSpec(5)
            {
                Teacher = "غير معروف",
                Period = "afternoon",
                Slot = "H5",
                ClassName = "TC3",
                Subject = "9999",
                SubjectRaw = "9999",
            }),
            Row(new FetRowSpec(6)
            {
                Teacher = "MATH01",
                Period = "afternoon",
                Slot = "H6",
                Subject = "العلوم",
                SubjectRaw = "0030",
            }),
            Row(new FetRowSpec(7) { Teacher = "M123", Period = "afternoon", Slot = "H7" }),
            Row(new FetRowSpec(8) { Teacher = "معلّم سلك آخر", Cycle = CycleCodes.Collegial }),
        ];

        ImportReviewReport review = await validator.ValidateAsync(rows, "sample.fet", Context());
        FetTimetableSummary summary = Assert.IsType<FetTimetableSummary>(review.FetSummary);

        Assert.Equal(5, summary.TotalTeachers);
        Assert.Equal(1, summary.MatchedByCin);
        Assert.Equal(1, summary.MatchedByName);
        Assert.Equal(1, summary.Ambiguous);
        Assert.Equal(1, summary.Unmatched);
        Assert.Equal(1, summary.Placeholders);
        Assert.Equal(7, summary.KeptSlots);
        Assert.Equal(1, summary.SkippedOtherCycleSlots);
        Assert.Equal(ExpectedSummarySubjects, summary.Subjects);
        Assert.Equal(ExpectedSummaryClasses, summary.Classes);
        Assert.Equal("9999", Assert.Single(review.UnmappableCodes));
    }

    [Fact]
    public async Task SummaryClassesIncludeAllClassesFromMultiSetActivityAndMatchCommittedClasses()
    {
        var teacherStore = new MemoryTeacherImportStore
        {
            Teachers = [Teacher(1, "مريم العلمي", "M123")],
        };
        var timetableStore = new MemoryTimetableDataStore();
        FetTimetableValidator validator = Validator(teacherStore, timetableStore);
        ImportRow[] rows =
        [
            Row(new FetRowSpec(1)
            {
                Teacher = "M123",
                ClassName = "1BAC-1:G1",
                StudentsAll = "1BAC-1:G1 + 1BAC-2:G1",
            }),
        ];

        ImportReviewReport review = await validator.ValidateAsync(rows, "sample.fet", Context());
        FetTimetableSummary summary = Assert.IsType<FetTimetableSummary>(review.FetSummary);

        Assert.Equal(["1BAC-1", "1BAC-2"], summary.Classes);

        var committer = new FetTimetableCommitter(
            timetableStore,
            teacherStore,
            new ImmediateUnitOfWork(),
            TimeProvider.System);

        await committer.CommitAsync(rows, review, Context());

        using JsonDocument document = JsonDocument.Parse(timetableStore.SavedJson!);
        string[] committedClasses = document.RootElement
            .GetProperty("classes")
            .EnumerateArray()
            .Select(element => element.GetString()!)
            .ToArray();

        Assert.Equal(summary.Classes, committedClasses);
    }

    [Fact]
    public async Task WarnsUnknownCycleOncePerDistinctClass()
    {
        FetTimetableValidator validator = Validator();
        ImportRow[] rows =
        [
            Row(new FetRowSpec(1) { Cycle = "", ClassName = "TC1", Slot = "H1" }),
            Row(new FetRowSpec(2) { Cycle = "", ClassName = "TC1", Slot = "H2" }),
            Row(new FetRowSpec(3) { Cycle = "", ClassName = "TC2", Slot = "H3" }),
        ];

        ImportReviewReport review = await validator.ValidateAsync(rows, "sample.fet", Context());

        RowReject[] warnings = review.Warnings
            .Where(warning => warning.Code == FetTimetableErrorCodes.ClassCycleUnknown)
            .ToArray();

        Assert.Equal(2, warnings.Length);
        Assert.Equal(1, warnings[0].RowNumber);
        Assert.Contains("TC1", warnings[0].Detail, StringComparison.Ordinal);
        Assert.Equal(3, warnings[1].RowNumber);
        Assert.Contains("TC2", warnings[1].Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("TC1 + 1AC-1", CycleCodes.Qualifiant)]
    [InlineData("1AC-1 + TC1", CycleCodes.Collegial)]
    public async Task JointActivityWithCrossCycleSetsIsRejectedWhateverTheSetOrder(
        string studentsAll,
        string firstSetCycle)
    {
        FetTimetableValidator validator = Validator();
        ImportRow[] rows =
        [
            Row(1),
            Row(new FetRowSpec(2)
            {
                Teacher = "أستاذ مشترك",
                Cycle = firstSetCycle,
                StudentsAll = studentsAll,
                Slot = "H2",
            }),
        ];

        ImportReviewReport review = await validator.ValidateAsync(rows, "sample.fet", Context());

        Assert.Equal(1, review.ValidRows);
        RowReject reject = Assert.Single(review.Rejects);
        Assert.Equal(2, reject.RowNumber);
        Assert.Equal(FetTimetableErrorCodes.ClassCycleConflict, reject.Code);
        FetTimetableSummary summary = Assert.IsType<FetTimetableSummary>(review.FetSummary);
        Assert.Equal(0, summary.SkippedOtherCycleSlots);
        Assert.DoesNotContain(
            review.Warnings,
            warning => warning.Code == FetTimetableErrorCodes.OtherCycleSkipped);
    }

    [Fact]
    public async Task PartiallyKnownJointActivityIsRejected()
    {
        FetTimetableValidator validator = Validator();
        ImportReviewReport review = await validator.ValidateAsync(
            [
                Row(new FetRowSpec(1)
                {
                    StudentsAll = "TC1 + XYZ-9",
                }),
            ],
            "sample.fet",
            Context());

        Assert.Equal(0, review.ValidRows);
        Assert.False(review.CanCommit);
        RowReject reject = Assert.Single(review.Rejects);
        Assert.Equal(FetTimetableErrorCodes.ClassCycleUnknown, reject.Code);
        Assert.Contains("XYZ-9", reject.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PureForeignJointActivityIsStillSkippedNotRejected()
    {
        FetTimetableValidator validator = Validator();
        ImportRow[] rows =
        [
            Row(1),
            Row(new FetRowSpec(2)
            {
                Teacher = "أستاذ إعدادي",
                Cycle = CycleCodes.Collegial,
                StudentsAll = "1AC-1 + 2AC-1",
                Slot = "H2",
            }),
        ];

        ImportReviewReport review = await validator.ValidateAsync(rows, "sample.fet", Context());

        Assert.Equal(1, review.ValidRows);
        Assert.Empty(review.Rejects);
        FetTimetableSummary summary = Assert.IsType<FetTimetableSummary>(review.FetSummary);
        Assert.Equal(1, summary.SkippedOtherCycleSlots);
        Assert.Equal([CycleCodes.Collegial], summary.SkippedOtherCycleCodes);
    }

    [Fact]
    public async Task ReaderConflictIsMixedCycleEvidenceForOtherUnknownSlots()
    {
        var conflictingValues = new Dictionary<string, string?>(Row(1).Values, StringComparer.Ordinal)
        {
            ["class_cycles"] = "conflict",
        };
        ImportRow[] rows =
        [
            new(1, conflictingValues),
            Row(new FetRowSpec(2) { Teacher = "منير", Cycle = "", Slot = "H2" }),
        ];

        ImportReviewReport review = await Validator().ValidateAsync(rows, "sample.fet", Context());

        Assert.False(review.CanCommit);
        Assert.Collection(
            review.Rejects,
            reject => Assert.Equal(FetTimetableErrorCodes.ClassCycleConflict, reject.Code),
            reject => Assert.Equal(FetTimetableErrorCodes.ClassCycleUnknown, reject.Code));
    }

    [Fact]
    public async Task UnknownSlotKeepsLegacyWarningWhenOtherSlotsBelongToTheSessionCycle()
    {
        FetTimetableValidator validator = Validator();
        ImportRow[] rows =
        [
            Row(new FetRowSpec(1) { Teacher = "أستاذ تأهيلي", Cycle = CycleCodes.Qualifiant }),
            Row(new FetRowSpec(2) { Teacher = "منير", Cycle = "", Slot = "H2" }),
        ];

        ImportReviewReport review = await validator.ValidateAsync(rows, "sample.fet", Context());

        Assert.Equal(2, review.ValidRows);
        Assert.True(review.CanCommit);
        Assert.Empty(review.Rejects);
        Assert.Contains(
            review.Warnings,
            warning => warning.Code == FetTimetableErrorCodes.ClassCycleUnknown);
    }

    [Theory]
    [InlineData("Unrecognized")]
    [InlineData("")]
    public async Task ForeignEvidenceBlocksUnresolvedSlotsEvenWithoutKnownSessionRows(string students)
    {
        ImportRow[] rows =
        [
            Row(new FetRowSpec(1) { Cycle = CycleCodes.Collegial }),
            Row(new FetRowSpec(2) { Teacher = "منير", Cycle = "", Slot = "H2", ClassName = students }),
        ];

        ImportReviewReport review = await Validator().ValidateAsync(rows, "sample.fet", Context());

        Assert.False(review.CanCommit);
        Assert.Equal(0, review.ValidRows);
        Assert.Equal(FetTimetableErrorCodes.ClassCycleUnknown, Assert.Single(review.Rejects).Code);
    }

    [Fact]
    public async Task StructuredGroupNameWithPlusKeepsItsReaderClassification()
    {
        var values = new Dictionary<string, string?>(Row(1).Values, StringComparer.Ordinal)
        {
            ["students_all"] = "2BAC-SVT+PC",
            ["student_sets"] = "2BAC-SVT+PC",
            ["class_cycles"] = CycleCodes.Qualifiant,
        };
        ImportRow row = new(1, values);

        ImportReviewReport review = await Validator().ValidateAsync([row], "sample.fet", Context());
        Assert.True(review.CanCommit);
        Assert.Equal("2BAC-SVT+PC", Assert.Single(FetTimetableRowRules.ExtractStudentGroups(row)).ClassName);
    }
}
