using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Ppr;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter.Ppr;

public sealed class PprTeachersValidatorTests
{
    [Fact]
    public async Task RejectsMissingInvalidDuplicatePprAndMissingNames()
    {
        var validator = Validator();
        ImportReviewReport review = await validator.ValidateAsync(
            new[]
            {
                Row(1, null, "Missing PPR"),
                Row(2, "1234", "Invalid PPR"),
                Row(3, "12345", "Valid"),
                Row(4, "12345", "Duplicate"),
                Row(5, "54321", fullName: null, fullNameFr: null),
            },
            "teachers.xml",
            Context());

        Assert.Equal(5, review.TotalRows);
        Assert.Equal(1, review.ValidRows);
        Assert.True(review.CanCommit);
        Assert.Contains(review.Rejects, reject => reject.RowNumber == 1 && reject.Code == "PPR_MISSING");
        Assert.Contains(review.Rejects, reject => reject.RowNumber == 2 && reject.Code == "PPR_INVALID");
        Assert.Contains(review.Rejects, reject => reject.RowNumber == 4 && reject.Code == "PPR_DUPLICATE");
        Assert.Contains(review.Rejects, reject => reject.RowNumber == 5 && reject.Code == "TEACHER_NAME_MISSING");
    }

    [Fact]
    public async Task EmitsCycleFunctionServiceSchoolAndDateWarnings()
    {
        var affiliations = new FakeAffiliationRepository(CycleCodes.Collegial);
        var validator = new PprTeachersValidator(new FakeTeacherRepository(), affiliations);
        ImportReviewReport review = await validator.ValidateAsync(
            new[]
            {
                Row(1, "12345", "Teacher") with
                {
                    Values = Values(
                        ("cycle_codes", $"{CycleCodes.Collegial},{CycleCodes.Qualifiant},X99"),
                        ("unknown_cycle_codes", "7Z"),
                        ("function_code", "E001"),
                        ("has_service", "false"),
                        ("last_etab", "OTHER"),
                        ("hire_date_raw", "2500-08-18")),
                },
                Row(2, "54321", "Another") with
                {
                    Values = Values(("cycle_codes", null), ("function_code", " ")),
                },
            },
            "teachers.xml",
            Context(),
            new Dictionary<string, string?> { ["school_code"] = "10401E" });

        Assert.Contains(review.Warnings, warning => warning.RowNumber == 1 && warning.Code == "PPR_CYCLE_UNKNOWN");
        Assert.Contains(review.Warnings, warning => warning.RowNumber == 1 && warning.Code == "PPR_CYCLE_NOT_IN_INSTITUTION");
        Assert.Contains(review.Warnings, warning => warning.RowNumber == 1 && warning.Code == "PPR_TEACHER_NO_SERVICE");
        Assert.Contains(review.Warnings, warning => warning.RowNumber == 1 && warning.Code == "PPR_OTHER_SCHOOL");
        Assert.Contains(review.Warnings, warning => warning.RowNumber == 1 && warning.Code == "PPR_DATE_OUT_OF_RANGE");
        Assert.Contains(review.Warnings, warning => warning.RowNumber == 2 && warning.Code == "PPR_CYCLE_EMPTY");
        Assert.Contains(review.Warnings, warning => warning.RowNumber == 2 && warning.Code == "PPR_FUNCTION_EMPTY");
        Assert.Contains(affiliations.CheckedCycles, cycleCode => cycleCode == CycleCodes.Qualifiant);
    }

    [Fact]
    public async Task ProducesDeterministicReadOnlyDiffAndMissingStoredTeacherWarnings()
    {
        var teachers = new FakeTeacherRepository(
            StoredTeacher(1, "11111", "Unchanged"),
            StoredTeacher(2, "22222", "Old Name"),
            StoredTeacher(3, "33333", "Not In File"),
            StoredTeacher(4, "44444", "Manual", source: "manual"));
        var validator = Validator(teachers);
        ImportRow[] rows =
        [
            Row(1, "11111", "Unchanged"),
            Row(2, "22222", "Updated Name"),
            Row(3, "55555", "New Teacher"),
        ];
        var metadata = new Dictionary<string, string?> { ["school_code"] = "10401E" };

        ImportReviewReport first = await validator.ValidateAsync(
            rows, "teachers.xml", Context(), metadata);
        ImportReviewReport second = await validator.ValidateAsync(
            rows, "teachers.xml", Context(), metadata);

        PprTeacherSummary diff = Assert.IsType<PprTeacherSummary>(first.PprSummary);
        Assert.Equal(1, diff.New);
        Assert.Equal(1, diff.Changed);
        Assert.Equal(1, diff.Unchanged);
        Assert.Contains(first.Warnings, warning =>
            warning.RowNumber == 0
            && warning.Code == "PPR_NOT_IN_FILE"
            && warning.Detail!.Contains("33333", StringComparison.Ordinal));
        Assert.DoesNotContain(first.Warnings, warning =>
            warning.Code == "PPR_NOT_IN_FILE"
            && warning.Detail!.Contains("44444", StringComparison.Ordinal));
        Assert.Equal(first.Warnings, second.Warnings);
        Assert.Equal(first.ValidRows, second.ValidRows);
        Assert.Equal(first.PprSummary, second.PprSummary);
        Assert.Equal(2, teachers.ListCalls);
    }

    [Fact]
    public async Task NormalizesStoredAndIncomingPprAcrossWhitespaceDigitsAndCase()
    {
        Assert.Equal("AB12345", PprNormalizer.Normalize(" ab١٢٣٤٥ "));
        Assert.Null(PprNormalizer.NormalizeOptional("   "));

        var teachers = new FakeTeacherRepository(
            StoredTeacher(1, " ١٢٣٤٥ ", "Stored Teacher"));
        var validator = Validator(teachers);
        ImportRow[] rows =
        [
            Row(1, "12345", "Updated Stored Teacher"),
            Row(2, "99999", "New Teacher"),
            Row(3, " ٩٩٩٩٩ ", "Duplicate Arabic Digits"),
        ];

        ImportReviewReport review = await validator.ValidateAsync(rows, "teachers.xml", Context());

        PprTeacherSummary diff = Assert.IsType<PprTeacherSummary>(review.PprSummary);
        Assert.Equal(1, diff.New);
        Assert.Equal(1, diff.Changed);
        Assert.Equal(0, diff.Unchanged);
        Assert.Contains(review.Rejects, reject => reject.RowNumber == 3 && reject.Code == "PPR_DUPLICATE");
    }

    [Fact]
    public async Task RejectsPprThatMatchesMultipleStoredTeachersAndKeepsUnambiguousRows()
    {
        var teachers = new FakeTeacherRepository(
            StoredTeacher(1, "١٢٣٤٥", "First Teacher"),
            StoredTeacher(2, "12345", "Second Teacher"),
            StoredTeacher(3, "99999", "Unrelated Teacher"));
        ImportRow[] rows = [Row(1, "12345", "Ambiguous"), Row(2, "99999", "Updated")];

        ImportReviewReport review = await Validator(teachers).ValidateAsync(rows, "teachers.xml", Context());

        Assert.Equal(1, review.ValidRows);
        Assert.True(review.CanCommit);
        RowReject reject = Assert.Single(review.Rejects);
        Assert.Equal(1, reject.RowNumber);
        Assert.Equal("PPR_STORED_CONFLICT", reject.Code);
        Assert.Equal(1, Assert.IsType<PprTeacherSummary>(review.PprSummary).Changed);
    }

    [Fact]
    public async Task FrenchOnlyNameIsAcceptedAndAbsentArabicNameIsNotAChange()
    {
        Teacher stored = StoredTeacher(1, "12345", "الاسم العربي الموثوق");
        stored.FullNameFr = "Old French";
        var validator = Validator(new FakeTeacherRepository(stored));

        ImportReviewReport sameFrench = await validator.ValidateAsync(
            new[] { Row(1, "12345", fullName: null, fullNameFr: "Old French") },
            "teachers.xml",
            Context());
        Assert.Equal(1, sameFrench.ValidRows);
        Assert.DoesNotContain(sameFrench.Rejects, reject => reject.Code == "TEACHER_NAME_MISSING");
        PprTeacherSummary unchangedDiff = Assert.IsType<PprTeacherSummary>(sameFrench.PprSummary);
        Assert.Equal(0, unchangedDiff.Changed);
        Assert.Equal(1, unchangedDiff.Unchanged);

        ImportReviewReport newFrench = await validator.ValidateAsync(
            new[] { Row(1, "12345", fullName: null, fullNameFr: "New French") },
            "teachers.xml",
            Context());
        PprTeacherSummary changedDiff = Assert.IsType<PprTeacherSummary>(newFrench.PprSummary);
        Assert.Equal(1, changedDiff.Changed);
        Assert.Equal(0, changedDiff.Unchanged);
    }

    [Fact]
    public async Task CycleAliasesAndConfiguredCustomCodesAreRecognized()
    {
        var affiliations = new FakeAffiliationRepository(CycleCodes.Collegial, "C");
        var validator = new PprTeachersValidator(new FakeTeacherRepository(), affiliations);
        ImportRow row = new(
            1,
            Values(
                ("ppr", "12345"),
                ("full_name", "Teacher"),
                ("cycle_codes", "2A,C,3A"),
                ("function_code", "A001")));

        ImportReviewReport review = await validator.ValidateAsync(
            new[] { row }, "teachers.xml", Context());

        Assert.DoesNotContain(review.Warnings, warning => warning.Code == "PPR_CYCLE_UNKNOWN");
        Assert.DoesNotContain(review.Warnings, warning => warning.Code == "PPR_CYCLE_EMPTY");
        Assert.Single(review.Warnings, warning => warning.Code == "PPR_CYCLE_NOT_IN_INSTITUTION");
        Assert.Contains(CycleCodes.Qualifiant, affiliations.CheckedCycles);
        Assert.Contains("C", affiliations.CheckedCycles);
    }

    [Fact]
    public async Task InstitutionCycleChecksRunOncePerDistinctCodePerValidation()
    {
        var affiliations = new FakeAffiliationRepository(CycleCodes.Collegial, CycleCodes.Qualifiant);
        var validator = new PprTeachersValidator(new FakeTeacherRepository(), affiliations);
        ImportRow[] rows =
        [
            Row(1, "11111", "One") with
            {
                Values = Values(
                    ("ppr", "11111"), ("full_name", "One"),
                    ("cycle_codes", "2A,3A"), ("function_code", "A001")),
            },
            Row(2, "22222", "Two") with
            {
                Values = Values(
                    ("ppr", "22222"), ("full_name", "Two"),
                    ("cycle_codes", "secondary_collegial,secondary_qualifiant"), ("function_code", "A001")),
            },
            Row(3, "33333", "Three") with
            {
                Values = Values(
                    ("ppr", "33333"), ("full_name", "Three"),
                    ("cycle_codes", "2a,3a"), ("function_code", "A001")),
            },
        ];

        await validator.ValidateAsync(rows, "teachers.xml", Context());

        Assert.Equal(1, affiliations.CheckedCycles.Count(cycle => cycle == CycleCodes.Collegial));
        Assert.Equal(1, affiliations.CheckedCycles.Count(cycle => cycle == CycleCodes.Qualifiant));
    }

    private static PprTeachersValidator Validator(FakeTeacherRepository? teachers = null) =>
        new(teachers ?? new FakeTeacherRepository(), new FakeAffiliationRepository(CycleCodes.Collegial));

    private static ImportContext Context() =>
        new("2025/2026", "10401E", CycleCodes.Collegial, 1);

    private static ImportRow Row(
        int rowNumber,
        string? ppr,
        string? fullName,
        string? fullNameFr = "Nom Français")
    {
        var values = Values(
            ("ppr", ppr),
            ("full_name", fullName),
            ("full_name_fr", fullNameFr),
            ("cycle_codes", CycleCodes.Collegial),
            ("function_code", "A001"));
        return new ImportRow(rowNumber, values);
    }

    private static Dictionary<string, string?> Values(params (string Key, string? Value)[] pairs) =>
        pairs.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

    private static Teacher StoredTeacher(
        int id,
        string ppr,
        string fullName,
        string source = "agent_xml") =>
        new()
        {
            Id = id,
            SchoolYear = "2025/2026",
            Ppr = ppr,
            FullName = fullName,
            FullNameFr = "Nom Français",
            FunctionCode = "A001",
            ScopeType = "institution_wide",
            Source = source,
            Active = true,
        };

    private sealed class FakeTeacherRepository(params Teacher[] records) : ITeacherRepository
    {
        private readonly IReadOnlyList<Teacher> _records = records;

        public int ListCalls { get; private set; }

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default)
        {
            ListCalls++;
            return _records.Where(teacher => teacher.SchoolYear == schoolYear).ToArray();
        }

        public Teacher? Find(int id, CancellationToken ct = default) =>
            _records.FirstOrDefault(teacher => teacher.Id == id);

        public int Add(Teacher teacher, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void Update(Teacher teacher, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void SoftDelete(int id, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private sealed class FakeAffiliationRepository(params string[] institutionCycles) : IAffiliationRepository
    {
        private readonly HashSet<string> _institutionCycles =
            new(institutionCycles, StringComparer.OrdinalIgnoreCase);

        public List<string> CheckedCycles { get; } = new();

        public Task<TeacherCycleAffiliation?> FindAsync(
            int teacherId,
            string schoolYear,
            string cycleCode,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<TeacherCycleAffiliation>> ListForTeacherAsync(
            int teacherId,
            string schoolYear,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<Teacher?> FindTeacherAsync(int teacherId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> IsKnownCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(CycleCodes.IsKnown(cycleCode));

        public Task<bool> IsInstitutionCycleAsync(string cycleCode, CancellationToken ct = default)
        {
            CheckedCycles.Add(cycleCode);
            return Task.FromResult(_institutionCycles.Contains(cycleCode));
        }

        public Task UpsertAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteManualAsync(
            int teacherId,
            string schoolYear,
            string cycleCode,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task AuditAsync(
            string kind,
            int teacherId,
            string schoolYear,
            string source,
            IReadOnlyList<string> cycles,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
