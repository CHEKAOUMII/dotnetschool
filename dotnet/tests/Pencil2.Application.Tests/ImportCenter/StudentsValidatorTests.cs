using Pencil2.Application.ImportCenter;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.ImportCenter;

public sealed class StudentsValidatorTests
{
    private sealed class FakeStudentRepo : IStudentRepository
    {
        public Dictionary<string, string> CodeCycles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<CodeIndexEntry> CurrentCycleCodes { get; } = new();

        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(CodeCycles);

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
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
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
        var context = new ImportContext("2025/2026", "college", "INST1", 1);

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
        var context = new ImportContext("2025/2026", "college", "INST1", 1);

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
        var context = new ImportContext("2025/2026", "college", "INST1", 1);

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
}
