using Pencil2.Application.Absences;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class AbsencesValidatorTests
{
    private const string Code1 = "G100000001";
    private const string Code2 = "G100000002";
    private const string Code3 = "G100000003";
    private const string Code4 = "G100000004";
    private const string Code5 = "G100000005";
    private const string FileName = "export_abs_mois_10.xlsx";

    private static readonly ImportContext Context =
        new("2025/2026", "10401E", CycleCodes.Collegial, 1);

    private sealed class FakeStudentRepo : IStudentRepository
    {
        public List<Student> Rows { get; } = new();
        public Dictionary<string, string> CodeCycles { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>(Rows);

        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(CodeCycles);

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

    private sealed class FakeAbsenceRepo : IAbsenceRepository
    {
        public List<AbsenceDto> StoredAbsences { get; } = new();
        public List<AbsenceDay> StoredDays { get; } = new();

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDto>>(StoredAbsences);

        public Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(
            string schoolYear, string cycleCode, string? section, DateOnly? targetDate, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceDay>>(StoredDays);

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private static Student CreateStudent(string code, string name = "تلميذ تجريبي", string section = "1APIC-1") => new()
    {
        Code = code,
        FullName = name,
        Section = section,
        Level = "1AC",
        CycleCode = CycleCodes.Collegial,
        SchoolYear = Context.SchoolYear,
        Status = StudentStatus.Active,
    };

    private static ImportRow MakeRow(
        int rowNumber,
        string code,
        string month = "10",
        string? jDays = "0",
        string? jHours = "0",
        string? uDays = "0",
        string? uHours = "0",
        string? section = "1APIC-1")
    {
        var values = new Dictionary<string, string?>
        {
            ["code"] = code,
            ["month"] = month,
            ["section"] = section,
            ["justified_days"] = jDays,
            ["justified_hours"] = jHours,
            ["unjustified_days"] = uDays,
            ["unjustified_hours"] = uHours,
        };
        return new ImportRow(rowNumber, values);
    }

    [Fact]
    public async Task UnknownStudentIsRowRejectDoesNotAbortFile()
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.Add(CreateStudent(Code1));
        var absenceRepo = new FakeAbsenceRepo();
        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        var rows = new[]
        {
            MakeRow(1, "UNKNOWN999", "10", "1", "2"),
            MakeRow(2, Code1, "10", "1", "2"),
        };

        var review = await validator.ValidateAsync(rows, FileName, Context);

        Assert.Equal(2, review.TotalRows);
        Assert.Equal(1, review.ValidRows);
        Assert.Single(review.Rejects);
        Assert.Equal(ImportErrorCodes.UnknownStudent, review.Rejects[0].Code);
        Assert.Equal(1, review.Rejects[0].RowNumber);
        Assert.True(review.CanCommit);
    }

    [Fact]
    public async Task ForeignCycleStudentIsRejectedWithForeignCycleCode()
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.CodeCycles["QUAL100"] = CycleCodes.Qualifiant;
        var absenceRepo = new FakeAbsenceRepo();
        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        var rows = new[]
        {
            MakeRow(1, "QUAL100", "10", "1", "2"),
        };

        var review = await validator.ValidateAsync(rows, FileName, Context);

        Assert.Equal(1, review.TotalRows);
        Assert.Equal(0, review.ValidRows);
        Assert.Single(review.Rejects);
        Assert.Equal(ImportErrorCodes.ForeignCycle, review.Rejects[0].Code);
        Assert.False(review.CanCommit);
    }

    [Fact]
    public async Task HoursGreaterThan24AcceptedUpTo300Over300Rejected()
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.Add(CreateStudent(Code1));
        studentRepo.Rows.Add(CreateStudent(Code2));
        var absenceRepo = new FakeAbsenceRepo();
        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        var rows = new[]
        {
            MakeRow(1, Code1, "10", jDays: "5", jHours: "120"), // 120 hours accepted
            MakeRow(2, Code2, "10", jDays: "5", jHours: "305"), // 305 hours rejected (> 300)
        };

        var review = await validator.ValidateAsync(rows, FileName, Context);

        Assert.Equal(2, review.TotalRows);
        Assert.Equal(1, review.ValidRows);
        Assert.Single(review.Rejects);
        Assert.Equal(ImportErrorCodes.AbsenceOutOfRange, review.Rejects[0].Code);
        Assert.Equal(2, review.Rejects[0].RowNumber);
        Assert.True(review.CanCommit);
    }

    [Fact]
    public async Task HalfDayStepsAcceptedNonHalfDayStepsRejected()
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.Add(CreateStudent(Code1));
        studentRepo.Rows.Add(CreateStudent(Code2));
        studentRepo.Rows.Add(CreateStudent(Code3));
        var absenceRepo = new FakeAbsenceRepo();
        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        var rows = new[]
        {
            MakeRow(1, Code1, "10", jDays: "1.5", jHours: "2"), // 1.5 days accepted
            MakeRow(2, Code2, "10", jDays: "0.5", jHours: "0"), // 0.5 days accepted
            MakeRow(3, Code3, "10", jDays: "1.3", jHours: "2"), // 1.3 days rejected
        };

        var review = await validator.ValidateAsync(rows, FileName, Context);

        Assert.Equal(3, review.TotalRows);
        Assert.Equal(2, review.ValidRows);
        Assert.Single(review.Rejects);
        Assert.Equal(ImportErrorCodes.InvalidAbsenceNumber, review.Rejects[0].Code);
        Assert.Equal(3, review.Rejects[0].RowNumber);
        Assert.True(review.CanCommit);
    }

    [Theory]
    [InlineData("NaN", "2")]
    [InlineData("2", "NaN")]
    [InlineData("Infinity", "2")]
    public async Task NonFiniteNumberIsRejected(string days, string hours)
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.Add(CreateStudent(Code1));
        var absenceRepo = new FakeAbsenceRepo();
        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        var rows = new[]
        {
            MakeRow(1, Code1, "10", jDays: days, jHours: hours),
        };

        var review = await validator.ValidateAsync(rows, FileName, Context);

        Assert.Single(review.Rejects);
        Assert.Equal(ImportErrorCodes.InvalidAbsenceNumber, review.Rejects[0].Code);
        Assert.Equal(1, review.Rejects[0].RowNumber);
        Assert.False(review.CanCommit);
    }

    [Fact]
    public async Task DuplicateStudentMonthIsRejected()
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.Add(CreateStudent(Code1));
        var absenceRepo = new FakeAbsenceRepo();
        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        var rows = new[]
        {
            MakeRow(1, Code1, "10", jDays: "1", jHours: "2"),
            MakeRow(2, Code1, "10", jDays: "2", jHours: "4"), // duplicate student + month + type
        };

        var review = await validator.ValidateAsync(rows, FileName, Context);

        Assert.Equal(2, review.TotalRows);
        Assert.Equal(1, review.ValidRows);
        Assert.Single(review.Rejects);
        Assert.Equal(ImportErrorCodes.DuplicateStudentMonth, review.Rejects[0].Code);
        Assert.Equal(2, review.Rejects[0].RowNumber);
        Assert.True(review.CanCommit);
    }

    [Fact]
    public async Task SectionMismatchEmitsWarning()
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.Add(CreateStudent(Code1, section: "1APIC-1"));
        var absenceRepo = new FakeAbsenceRepo();
        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        var rows = new[]
        {
            MakeRow(1, Code1, "10", jDays: "1", jHours: "2", section: "1APIC-2"), // stored section != row section
        };

        var review = await validator.ValidateAsync(rows, FileName, Context);

        Assert.Equal(1, review.TotalRows);
        Assert.Equal(1, review.ValidRows);
        Assert.Empty(review.Rejects);
        Assert.Single(review.Warnings);
        Assert.Equal(ImportErrorCodes.SectionMismatch, review.Warnings[0].Code);
        Assert.True(review.CanCommit);
    }

    [Fact]
    public async Task DiffCountsNewChangedUnchangedClearedBlankSkipped()
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.Add(CreateStudent(Code1)); // New
        studentRepo.Rows.Add(CreateStudent(Code2)); // Changed
        studentRepo.Rows.Add(CreateStudent(Code3)); // Unchanged
        studentRepo.Rows.Add(CreateStudent(Code4)); // Cleared
        studentRepo.Rows.Add(CreateStudent(Code5)); // Blank-skipped

        var absenceRepo = new FakeAbsenceRepo();
        // Stored:
        // Code2 has (1 day, 2 hours)
        absenceRepo.StoredAbsences.Add(new AbsenceDto(2, 2, Code2, null, "1APIC-1", null, "10", AbsenceType.Justified, 2, 1, null, Context.SchoolYear, Context.CycleCode));
        // Code3 has (1 day, 2 hours)
        absenceRepo.StoredAbsences.Add(new AbsenceDto(3, 3, Code3, null, "1APIC-1", null, "10", AbsenceType.Justified, 2, 1, null, Context.SchoolYear, Context.CycleCode));
        // Code4 has (1 day, 2 hours)
        absenceRepo.StoredAbsences.Add(new AbsenceDto(4, 4, Code4, null, "1APIC-1", null, "10", AbsenceType.Justified, 2, 1, null, Context.SchoolYear, Context.CycleCode));
        // Code5 has (1 day, 2 hours)
        absenceRepo.StoredAbsences.Add(new AbsenceDto(5, 5, Code5, null, "1APIC-1", null, "10", AbsenceType.Justified, 2, 1, null, Context.SchoolYear, Context.CycleCode));

        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        // Note: each row evaluates both justified and unjustified columns.
        // To test exact counts for justified, we can leave unjustified as blank (skipped-blank)
        var rows = new[]
        {
            MakeRow(1, Code1, "10", jDays: "1", jHours: "2", uDays: null, uHours: null), // New
            MakeRow(2, Code2, "10", jDays: "2", jHours: "4", uDays: null, uHours: null), // Changed
            MakeRow(3, Code3, "10", jDays: "1", jHours: "2", uDays: null, uHours: null), // Unchanged
            MakeRow(4, Code4, "10", jDays: "0", jHours: "0", uDays: null, uHours: null), // Cleared
            MakeRow(5, Code5, "10", jDays: null, jHours: null, uDays: null, uHours: null), // Blank-skipped
        };

        var review = await validator.ValidateAsync(rows, FileName, Context);

        Assert.NotNull(review.AbsenceDiff);
        AbsenceDiff diff = review.AbsenceDiff;
        Assert.Equal(1, diff.New);
        Assert.Equal(1, diff.Changed);
        Assert.Equal(1, diff.Unchanged);
        Assert.Equal(1, diff.Cleared);
        // Blank-skipped: row 1-4 each have unjustified blank (4), plus row 5 has both justified and unjustified blank (2) = 6
        Assert.Equal(6, diff.SkippedBlank);
        Assert.Equal(3, diff.TotalChanges); // 1 new + 1 changed + 1 cleared = 3
        Assert.True(review.CanCommit);
    }

    [Fact]
    public async Task DayDetailDiffersEmitsWarningWhenDayTotalsMismatch()
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.Add(CreateStudent(Code1));
        var absenceRepo = new FakeAbsenceRepo();

        // Stored day row: 1 full day, 4 hours
        absenceRepo.StoredDays.Add(new AbsenceDay
        {
            StudentCode = Code1,
            AbsenceDate = new DateOnly(2025, 10, 15),
            IsFullDay = true,
            Hours = 4,
            AbsenceType = AbsenceType.Justified,
            SchoolYear = Context.SchoolYear,
            CycleCode = Context.CycleCode,
        });

        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        // File row has 2 days and 8 hours (differs from stored 1 day, 4 hours)
        var rows = new[]
        {
            MakeRow(1, Code1, "10", jDays: "2", jHours: "8", uDays: null, uHours: null),
        };

        var review = await validator.ValidateAsync(rows, FileName, Context);

        Assert.Single(review.Warnings);
        Assert.Equal(ImportErrorCodes.DayDetailDiffers, review.Warnings[0].Code);
    }

    private static AbsenceDto CreateStoredAbsence(
        string code,
        string month,
        AbsenceType type,
        double days,
        double hours) => new(
            Id: 1,
            StudentId: 1,
            StudentCode: code,
            FullName: "تلميذ تجريبي",
            Section: "1APIC-1",
            AbsenceDate: null,
            Month: month,
            AbsenceType: type,
            Hours: hours,
            Days: days,
            Reason: null,
            SchoolYear: Context.SchoolYear,
            CycleCode: Context.CycleCode);

    [Fact]
    public async Task UnknownStudentInMultipleMonthsEmitsExactlyOneReject()
    {
        var studentRepo = new FakeStudentRepo();
        var absenceRepo = new FakeAbsenceRepo();
        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        // 10 months for UNKNOWN999 on the same Excel row 15
        string[] months = ["9", "10", "11", "12", "1", "2", "3", "4", "5", "6"];
        ImportRow[] rows = months.Select(m => MakeRow(15, "UNKNOWN999", month: m, jDays: "1", jHours: "2")).ToArray();

        ImportReviewReport review = await validator.ValidateAsync(rows, "export_abs_classe_guid_mois_.xlsx", Context);

        Assert.Single(review.Rejects);
        Assert.Equal(ImportErrorCodes.UnknownStudent, review.Rejects[0].Code);
        Assert.Equal(15, review.Rejects[0].RowNumber);
        Assert.Null(review.Rejects[0].Field);
        Assert.Equal(0, review.ValidRows);
    }

    [Fact]
    public async Task L3BadMonthCellEmitsCellScopeRejectWithField()
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.Add(CreateStudent(Code1));
        var absenceRepo = new FakeAbsenceRepo();
        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        // Student on Excel row 15 with 10 months: month 10 has bad number "abc"
        string[] months = ["9", "10", "11", "12", "1", "2", "3", "4", "5", "6"];
        ImportRow[] rows = months.Select(m => MakeRow(
            15, Code1, month: m,
            jDays: m == "10" ? "abc" : "1",
            jHours: "2",
            uDays: null,
            uHours: null)).ToArray();

        ImportReviewReport review = await validator.ValidateAsync(rows, "export_abs_classe_guid_mois_.xlsx", Context);

        Assert.Equal(9, review.ValidRows);
        Assert.Single(review.Rejects);
        Assert.Equal(ImportErrorCodes.InvalidAbsenceNumber, review.Rejects[0].Code);
        Assert.Equal(15, review.Rejects[0].RowNumber);
        Assert.Equal("10", review.Rejects[0].Field);
    }

    [Fact]
    public async Task HalfBlankPairDaysBlankTakesStoredDays()
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.Add(CreateStudent(Code1));
        var absenceRepo = new FakeAbsenceRepo();
        absenceRepo.StoredAbsences.Add(CreateStoredAbsence(Code1, "10", AbsenceType.Justified, days: 2, hours: 7));

        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        // days is null (blank), hours is 10
        ImportRow[] rows = [MakeRow(1, Code1, "10", jDays: null, jHours: "10", uDays: null, uHours: null)];
        ImportReviewReport review = await validator.ValidateAsync(rows, FileName, Context);

        Assert.NotNull(review.AbsenceDiff);
        AbsenceChange change = review.AbsenceDiff.Changes.First(c => c.AbsenceType == AbsenceType.Justified);
        Assert.Equal(2, change.OldDays);
        Assert.Equal(7, change.OldHours);
        Assert.Equal(2, change.NewDays); // Retains stored 2 days!
        Assert.Equal(10, change.NewHours);
        Assert.Equal(AbsenceChangeKind.Changed, change.Kind);
    }

    [Fact]
    public async Task HalfBlankPairHoursBlankTakesStoredHours()
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.Add(CreateStudent(Code1));
        var absenceRepo = new FakeAbsenceRepo();
        absenceRepo.StoredAbsences.Add(CreateStoredAbsence(Code1, "10", AbsenceType.Justified, days: 1, hours: 4));

        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        // days is 5, hours is null (blank)
        ImportRow[] rows = [MakeRow(1, Code1, "10", jDays: "5", jHours: null, uDays: null, uHours: null)];
        ImportReviewReport review = await validator.ValidateAsync(rows, FileName, Context);

        Assert.NotNull(review.AbsenceDiff);
        AbsenceChange change = review.AbsenceDiff.Changes.First(c => c.AbsenceType == AbsenceType.Justified);
        Assert.Equal(1, change.OldDays);
        Assert.Equal(4, change.OldHours);
        Assert.Equal(5, change.NewDays);
        Assert.Equal(4, change.NewHours); // Retains stored 4 hours!
        Assert.Equal(AbsenceChangeKind.Changed, change.Kind);
    }

    [Fact]
    public async Task HalfBlankPairNoStoredRowDefaultsBlankToZero()
    {
        var studentRepo = new FakeStudentRepo();
        studentRepo.Rows.Add(CreateStudent(Code1));
        var absenceRepo = new FakeAbsenceRepo();
        var validator = new AbsencesValidator(studentRepo, absenceRepo);

        // No stored row: days is 3, hours is blank
        ImportRow[] rows = [MakeRow(1, Code1, "10", jDays: "3", jHours: null, uDays: null, uHours: null)];
        ImportReviewReport review = await validator.ValidateAsync(rows, FileName, Context);

        Assert.NotNull(review.AbsenceDiff);
        AbsenceChange change = review.AbsenceDiff.Changes.First(c => c.AbsenceType == AbsenceType.Justified);
        Assert.Null(change.OldDays);
        Assert.Null(change.OldHours);
        Assert.Equal(3, change.NewDays);
        Assert.Equal(0, change.NewHours); // Defaults to 0!
        Assert.Equal(AbsenceChangeKind.New, change.Kind);
    }

    [Fact]
    public async Task ValidateAsyncPopulatesTypedSectionMonthAndLayoutOnAbsenceDiff()
    {
        var validator = new AbsencesValidator(new FakeStudentRepo(), new FakeAbsenceRepo());
        ImportRow row = MakeRow(
            1,
            "UNKNOWN999",
            month: "10",
            section: "Row Section");

        foreach (string metadataLayout in new[] { "L1", "L2", "L3" })
        {
            var metadata = new Dictionary<string, string?>
            {
                ["section"] = "Metadata Section",
                ["absence.month"] = "9",
                ["absence.layout"] = metadataLayout,
            };

            ImportReviewReport review =
                await validator.ValidateAsync([row], "unrelated.xlsx", Context, metadata);
            AbsenceDiff diff = Assert.IsType<AbsenceDiff>(review.AbsenceDiff);

            Assert.Equal("Metadata Section", diff.Section);
            Assert.Equal("9", diff.Month);
            Assert.Equal(metadataLayout, diff.Layout);
            Assert.Single(review.Rejects);
        }

        (string FileName, string Layout, string RowMonth, string ExpectedMonth)[] fallbackCases =
        [
            ("export_abs_mois_10.xlsx", "L1", "10", "10"),
            ("export_abs_classe_guid_mois_10.xlsx", "L2", "10", "10"),
            ("export_abs_classe_guid_mois_.xlsx", "L3", "", "سنوي"),
            ("export_abs_etab_guid_mois_10.xlsx", "L4", "10", "10"),
            ("massar.xlsx", "Massar", "10", "10"),
        ];

        foreach ((string fileName, string layout, string rowMonth, string expectedMonth) in fallbackCases)
        {
            ImportRow rejectedRow = MakeRow(
                1,
                "UNKNOWN999",
                month: rowMonth,
                section: "Row Section");

            ImportReviewReport review =
                await validator.ValidateAsync([rejectedRow], fileName, Context);
            AbsenceDiff diff = Assert.IsType<AbsenceDiff>(review.AbsenceDiff);

            Assert.Equal("Row Section", diff.Section);
            Assert.Equal(expectedMonth, diff.Month);
            Assert.Equal(layout, diff.Layout);
            Assert.Single(review.Rejects);
        }

        // Real L3 yearly export sets absence.layout="L3", absence.month=null, and per-month rows ("9", "10").
        var realL3Metadata = new Dictionary<string, string?>
        {
            ["section"] = "Metadata Section",
            ["absence.month"] = null,
            ["absence.layout"] = "L3",
        };
        ImportReviewReport realL3Review = await validator.ValidateAsync(
        [
            MakeRow(1, "UNKNOWN999", month: "9", section: "Metadata Section"),
            MakeRow(2, "UNKNOWN999", month: "10", section: "Metadata Section"),
        ],
            "export_abs_classe_guid_mois_.xlsx",
            Context,
            realL3Metadata);
        AbsenceDiff realL3Diff = Assert.IsType<AbsenceDiff>(realL3Review.AbsenceDiff);
        Assert.Equal("Metadata Section", realL3Diff.Section);
        Assert.Equal("L3", realL3Diff.Layout);
        Assert.Equal("سنوي", realL3Diff.Month);
    }
}
