using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

public sealed class StudentCommandStatusValidationTests
{
    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeStudentRepository : IStudentRepository
    {
        public IReadOnlyDictionary<string, object?>? LastUpdates { get; private set; }

        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default)
        {
            return Task.FromResult<Student?>(new Student
            {
                Id = (int)id,
                Code = "S1",
                FullName = "Student One",
                SchoolYear = "2025/2026",
                Status = StudentStatus.Active,
            });
        }

        public Task<int> UpdateFieldsAsync(
            long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) =>
            UpdateFieldsAsync(id, cycleCode, fields, null, ct);

        public Task<int> UpdateFieldsAsync(
            long id,
            string cycleCode,
            IReadOnlyDictionary<string, object?> fields,
            DateTime? expectedUpdatedAt,
            CancellationToken ct = default)
        {
            LastUpdates = fields;
            return Task.FromResult(1);
        }

        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> rows, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long studentId, string cycleCode, string toSection, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long studentId, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string code, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private static (StudentCommandService Service, FakeStudentRepository Repo) CreateService()
    {
        FakeStudentRepository repo = new();
        ActorContext actor = new(1, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Principal });
        // The fake student belongs to 2025/2026, so the injected clock must sit
        // inside that year; otherwise the current-year guard runs before the
        // status validation under test.
        var clock = new FixedTestClock(new DateTimeOffset(2025, 10, 24, 9, 0, 0, TimeSpan.Zero));
        StudentCommandService service = new(repo, new StubActorProvider(actor), new StubUnitOfWork(), clock: clock);
        return (service, repo);
    }

    [Fact]
    public async Task UpdateStatusWithInactiveOrInvalidCodeReturnsInvalidStatusFailure()
    {
        var (service, repo) = CreateService();

        var (successInactive, errorInactive, updatedInactive) = await service.UpdateAsync(
            1, new Dictionary<string, object?> { ["status"] = "inactive" });

        Assert.False(successInactive);
        Assert.Equal("وضعية التلميذ غير صالحة.", errorInactive);
        Assert.Equal(0, updatedInactive);
        Assert.Null(repo.LastUpdates);

        var (successInvalid, errorInvalid, updatedInvalid) = await service.UpdateAsync(
            1, new Dictionary<string, object?> { ["status"] = "unknown_status" });

        Assert.False(successInvalid);
        Assert.Equal("وضعية التلميذ غير صالحة.", errorInvalid);
        Assert.Equal(0, updatedInvalid);
        Assert.Null(repo.LastUpdates);

        var (successValid, errorValid, updatedValid) = await service.UpdateAsync(
            1, new Dictionary<string, object?> { ["status"] = "dropout" });

        Assert.True(successValid);
        Assert.Null(errorValid);
        Assert.Equal(1, updatedValid);
        Assert.NotNull(repo.LastUpdates);
        Assert.Equal("dropout", repo.LastUpdates["status"]);
    }
}
