using Pencil2.Application.ImportCenter;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class StudentsValidatorTests
{
    private sealed class FakeStudentRepo : IStudentRepository
    {
        public Dictionary<string, string> CodeCycles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> RequestedCodeCycleLookups { get; } = new();
        public List<CodeIndexEntry> CurrentCycleCodes { get; } = new();
        public List<IReadOnlyList<StudentBulkUpsert>> UpsertCalls { get; } = new();

        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(CodeCycles);

        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
            string schoolYear, IReadOnlyCollection<string> studentCodes, CancellationToken ct = default)
        {
            RequestedCodeCycleLookups.AddRange(studentCodes);
            return Task.FromResult<IReadOnlyDictionary<string, string>>(
                CodeCycles.Where(pair => studentCodes.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase));
        }

        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CodeIndexEntry>>(CurrentCycleCodes);

        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default)
        {
            UpsertCalls.Add(items);
            return Task.FromResult(new BulkUpsertResult(items.Count, Array.Empty<SkippedRow>()));
        }
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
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

    [Fact]
    public async Task ValidateAsyncValidRowsPassesWithNoRejects()
    {
        var repo = new FakeStudentRepo();
        var validator = new StudentsValidator(repo);
        var context = new ImportContext("2025/2026", "INST1", "college", 1);

        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?>
            {
                ["code"] = "G140130899",
                ["full_name"] = "آدم المعاون",
                ["level"] = "1APIC"
            }),
            new(2, new Dictionary<string, string?>
            {
                ["code"] = "G163076207",
                ["first_name"] = "عبد اللطيف",
                ["family_name"] = "الرفاعي",
                ["level"] = "1APIC"
            })
        };

        var report = await validator.ValidateAsync(rows, "test.csv", context);

        Assert.Equal(2, report.TotalRows);
        Assert.Equal(2, report.ValidRows);
        Assert.Empty(report.Rejects);
        Assert.True(report.CanCommit);
    }

    [Fact]
    public async Task ValidateAsyncMissingCodeOrInvalidFormatGeneratesReject()
    {
        var repo = new FakeStudentRepo();
        var validator = new StudentsValidator(repo);
        var context = new ImportContext("2025/2026", "INST1", "college", 1);

        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?>
            {
                ["code"] = "",
                ["full_name"] = "تلميذ بدون رمز",
                ["level"] = "1APIC"
            }),
            new(2, new Dictionary<string, string?>
            {
                ["code"] = "!@#$",
                ["full_name"] = "رمز غير صالح",
                ["level"] = "1APIC"
            })
        };

        var report = await validator.ValidateAsync(rows, "test.csv", context);

        Assert.Equal(2, report.Rejects.Count);
        Assert.Equal("STUDENT_CODE_MISSING", report.Rejects[0].Code);
        Assert.Equal("INVALID_STUDENT_CODE", report.Rejects[1].Code);
        Assert.Equal(0, report.ValidRows);
    }

    [Fact]
    public async Task ValidateAsyncDuplicateCodeInFileRejectsDuplicateRow()
    {
        var repo = new FakeStudentRepo();
        var validator = new StudentsValidator(repo);
        var context = new ImportContext("2025/2026", "INST1", "college", 1);

        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?>
            {
                ["code"] = "G140130899",
                ["full_name"] = "آدم الأول",
                ["level"] = "1APIC"
            }),
            new(2, new Dictionary<string, string?>
            {
                ["code"] = "G140130899",
                ["full_name"] = "آدم المكرر",
                ["level"] = "1APIC"
            })
        };

        var report = await validator.ValidateAsync(rows, "test.csv", context);

        Assert.Equal(1, report.ValidRows);
        Assert.Single(report.Rejects);
        Assert.Equal("DUPLICATE_STUDENT_CODE", report.Rejects[0].Code);
        Assert.Equal(2, report.Rejects[0].RowNumber);
    }

    [Fact]
    public async Task ValidateAsyncCrossCycleConflictRejectsRow()
    {
        var repo = new FakeStudentRepo();
        repo.CodeCycles["G140130899"] = "secondary"; // exists in another cycle
        var validator = new StudentsValidator(repo);
        var context = new ImportContext(SchoolYear: "2025/2026", InstitutionCode: "college", CycleCode: "college", ActorUserId: 1);

        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?>
            {
                ["code"] = "G140130899",
                ["full_name"] = "تلميذ مسجل في سلك آخر",
                ["level"] = "1APIC"
            })
        };

        var report = await validator.ValidateAsync(rows, "test.csv", context);

        Assert.Equal(0, report.ValidRows);
        Assert.Single(report.Rejects);
        Assert.Equal("CYCLE_MISMATCH", report.Rejects[0].Code);
    }

    [Fact]
    public async Task Neon03MassarDuplicateLookupUsesOnlySyntheticSourceCodes()
    {
        var repo = new FakeStudentRepo();
        repo.CodeCycles["G140130899"] = "secondary";
        repo.CodeCycles["UNRELATED-PRIVATE-CODE"] = "qualifiant";
        var validator = new StudentsValidator(repo);
        var context = new ImportContext("2025/2026", "INST1", "college", 1);
        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?>
            {
                ["code"] = "G140130899",
                ["full_name"] = "تلميذ اصطناعي",
                ["level"] = "1APIC",
            }),
            new(2, new Dictionary<string, string?>
            {
                ["code"] = "G163076207",
                ["full_name"] = "تلميذ اصطناعي ثان",
                ["level"] = "1APIC",
            }),
        };

        await validator.ValidateAsync(rows, "neon-03-synthetic.xlsx", context);

        Assert.Equal(
            ["G140130899", "G163076207"],
            repo.RequestedCodeCycleLookups.Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("UNRELATED-PRIVATE-CODE", repo.RequestedCodeCycleLookups);
    }

    [Fact]
    public async Task ValidateAsyncCodeInTheDestinationCycleIsNotAMismatch()
    {
        var repo = new FakeStudentRepo();
        repo.CodeCycles["G140130899"] = "college";
        var validator = new StudentsValidator(repo);
        var context = new ImportContext(SchoolYear: "2025/2026", InstitutionCode: "INST1", CycleCode: "college", ActorUserId: 1);

        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?>
            {
                ["code"] = "G140130899",
                ["full_name"] = "تلميذ في نفس السلك",
                ["level"] = "1APIC"
            })
        };

        var report = await validator.ValidateAsync(rows, "test.csv", context);

        Assert.Equal(1, report.ValidRows);
        Assert.Empty(report.Rejects);
    }

    [Fact]
    public async Task ValidateAsyncRejectsStudentWithReplacementCharacterInName()
    {
        var repo = new FakeStudentRepo();
        var validator = new StudentsValidator(repo);
        var context = new ImportContext(SchoolYear: "2025/2026", InstitutionCode: "INST1", CycleCode: "college", ActorUserId: 1);

        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?>
            {
                ["code"] = "G140130899",
                ["full_name"] = "محمد \uFFFD أحمد",
                ["level"] = "1APIC",
            }),
        };

        var report = await validator.ValidateAsync(rows, "test.csv", context);

        Assert.False(report.CanCommit);
        var reject = Assert.Single(report.Rejects);
        Assert.Equal("INVALID_STUDENT_NAME", reject.Code);
    }

    [Fact]
    public async Task MixedRosterExcludesForeignCycleAndBuildsDestinationCoverage()
    {
        var repo = new FakeStudentRepo();
        var validator = new StudentsValidator(repo);
        var context = new ImportContext(
            "2026/2027", "INST1", CycleCodes.Collegial, 1);
        var rows = new List<ImportRow>
        {
            new(10, new Dictionary<string, string?>
            {
                ["code"] = "C202600101",
                ["full_name"] = "تلميذ إعدادي",
                ["level"] = "1AC",
                ["section"] = "1AC-1",
                ["__sheet"] = "Collegial",
                ["__source_row"] = "5",
            }),
            new(11, new Dictionary<string, string?>
            {
                ["code"] = "Q202600101",
                ["full_name"] = "تلميذ تأهيلي",
                ["level"] = "1BAC",
                ["section"] = "1BAC-1",
                ["__sheet"] = "Qualifiant",
                ["__source_row"] = "8",
            }),
            new(12, new Dictionary<string, string?>
            {
                ["code"] = "C202600102",
                ["full_name"] = "تلميذ من ورقة قسم",
                ["level"] = "2AC",
                ["section"] = "Sheet display title",
                ["__section_from_sheet_name"] = "true",
            }),
        };

        ImportReviewReport report =
            await validator.ValidateAsync(rows, "mixed.xlsx", context);

        Assert.Equal(3, report.TotalRows);
        Assert.Equal(2, report.ValidRows);
        Assert.Empty(report.Rejects);
        StudentRosterCycleExclusion exclusion =
            Assert.Single(Assert.IsType<StudentRosterScopeSummary>(
                report.StudentRosterScope).ExcludedCycles);
        Assert.Equal(CycleCodes.Qualifiant, exclusion.CycleCode);
        Assert.Equal(1, exclusion.RowCount);
        Assert.Equal(1, exclusion.SectionCount);
        StudentRosterCoverage coverage = Assert.IsType<StudentRosterCoverage>(
            report.StudentCoverage);
        Assert.Equal(
            ["C202600101", "C202600102", "Q202600101"],
            coverage.FileCodes.Order(StringComparer.Ordinal));
        Assert.Equal(["1ac1"], coverage.CoveredSections);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConflictingCycleAssignmentRejectsEveryOccurrenceRegardlessOfOrder(
        bool reverse)
    {
        var repo = new FakeStudentRepo();
        var validator = new StudentsValidator(repo);
        var context = new ImportContext(
            "2026/2027", "INST1", CycleCodes.Collegial, 1);
        ImportRow collegial = new(41, new Dictionary<string, string?>
        {
            ["code"] = "G140130899",
            ["full_name"] = "الرمز المتعارض",
            ["level"] = "1AC",
            ["section"] = "1AC-1",
            ["__sheet"] = "Collegial",
            ["__source_row"] = "6",
        });
        ImportRow qualifiant = new(42, new Dictionary<string, string?>
        {
            ["code"] = "g140130899",
            ["full_name"] = "الرمز المتعارض",
            ["level"] = "1BAC",
            ["section"] = "1BAC-1",
            ["__sheet"] = "Qualifiant",
            ["__source_row"] = "9",
        });
        ImportRow[] rows = reverse
            ? [qualifiant, collegial]
            : [collegial, qualifiant];

        ImportReviewReport report =
            await validator.ValidateAsync(rows, "conflict.xlsx", context);

        Assert.Equal(0, report.ValidRows);
        Assert.All(report.Rejects, reject =>
        {
            Assert.Equal(ImportErrorCodes.CycleMismatch, reject.Code);
            Assert.Contains(CycleCodes.Collegial, reject.Detail);
            Assert.Contains(CycleCodes.Qualifiant, reject.Detail);
        });
        Assert.Equal(2, report.Rejects.Count);
        Assert.Contains(report.Rejects, reject =>
            reject.RowNumber == 41
            && reject.Detail!.Contains("Collegial")
            && reject.Detail.Contains('6'));
        Assert.Contains(report.Rejects, reject =>
            reject.RowNumber == 42
            && reject.Detail!.Contains("Qualifiant")
            && reject.Detail.Contains('9'));
    }

    [Fact]
    public async Task FreshValidationCarriesDestinationScopePayload()
    {
        var repo = new FakeStudentRepo();
        var validator = new StudentsValidator(repo);
        var context = new ImportContext(
            "2026/2027", "INST1", CycleCodes.Collegial, 1);
        var rows = new List<ImportRow>
        {
            new(10, StudentValues("C202600101", "1AC-1", "1AC")),
            new(11, StudentValues("Q202600101", "1BAC-1", "1BAC")),
            new(12, StudentValues("C202600102", "2AC-1", "2AC")),
        };

        ImportReviewReport report =
            await validator.ValidateAsync(rows, "mixed.xlsx", context);

        IScopedValidationPayload payload =
            Assert.IsAssignableFrom<IScopedValidationPayload>(report.ValidationPayload);
        Assert.Equal<int>([10, 12], payload.InScopeRowNumbers.OrderBy(n => n));
        Assert.Equal(2, report.ValidRows);
    }

    [Fact]
    public async Task StudentsCommitterRechecksCycleEligibilityForDirectCalls()
    {
        var repo = new FakeStudentRepo();
        var committer = new StudentsCommitter(repo);
        var context = new ImportContext(
            "2026/2027", "INST1", CycleCodes.Collegial, 1);
        var rows = new List<ImportRow>
        {
            new(1, StudentValues("C202600101", "1AC-1", "1AC")),
            new(2, StudentValues("Q202600101", "1BAC-1", "1BAC")),
            new(3, StudentValues("U202600101", "unmapped section", "unmapped level")),
            new(4, StudentValues("X202600101", "1AC-1", "1BAC")),
        };
        var review = new ImportReviewReport(
            ImportKind.MassarStudents,
            "direct.xlsx",
            rows.Count,
            1,
            [],
            [],
            true);

        ImportCommitResult result =
            await committer.CommitAsync(rows, review, context);

        IReadOnlyList<StudentBulkUpsert> call =
            Assert.Single(repo.UpsertCalls);
        Assert.Equal("C202600101", Assert.Single(call).Student.Code);
        Assert.Equal(1, result.CommittedRows);
        Assert.Equal(0, result.SkippedRows);
        Assert.Equal(ImportSaveState.FullySaved, result.SaveState);
    }

    private static Dictionary<string, string?> StudentValues(
        string code,
        string section,
        string level) => new()
        {
            ["code"] = code,
            ["full_name"] = "تلميذ",
            ["section"] = section,
            ["level"] = level,
        };
}
