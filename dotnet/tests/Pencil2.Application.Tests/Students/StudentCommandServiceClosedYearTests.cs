using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

/// <summary>
/// Verifies that <see cref="StudentCommandService"/> enforces the closed-year rule (D-SA11, Task 8)
/// via <see cref="IAcademicWriteGuard"/> on all write operations.
/// </summary>
public sealed class StudentCommandServiceClosedYearTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string ActorCycle = CycleCodes.Collegial;

    private static readonly ActorContext Principal =
        new(10, ActorCycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeStudentRepository : IStudentRepository
    {
        public List<Student> Inserted { get; } = [];
        public List<StudentMovement> Movements { get; } = [];
        public Student? StudentById { get; set; }

        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(StudentById);

        public Task<Student?> GetByCodeAsync(
            string code, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            return Task.FromResult<Student?>(new Student
            {
                Id = 42,
                Code = code,
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                FullName = "Test Student",
            });
        }

        public Task<long> InsertAsync(Student student, CancellationToken ct = default)
        {
            Inserted.Add(student);
            return Task.FromResult(student.Id > 0 ? student.Id : 100L);
        }

        public Task<BulkUpsertResult> UpsertBulkAsync(
            IReadOnlyList<StudentBulkUpsert> rows, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(new BulkUpsertResult(rows.Count, []));

        public IReadOnlyDictionary<string, object?>? LastUpdatedFields { get; private set; }

        public Task<int> UpdateFieldsAsync(
            long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default)
        {
            LastUpdatedFields = fields;
            return Task.FromResult(1);
        }

        public Task<int> SoftDeleteByIdAsync(
            long id, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(1);

        public Task<int> SoftDeleteByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(1);

        public Task<int> UpdateStatusBulkAsync(
            IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(items.Count);

        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default)
        {
            movement.Id = Movements.Select(m => m.Id).DefaultIfEmpty(0).Max() + 1;
            Movements.Add(movement);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<StudentMovement>> ListMovementsByStudentAsync(
            long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StudentMovement>>(
                Movements.Where(m => m.StudentId == studentId).ToList());

        public Task<int> UpdateSectionAsync(
            long studentId, string cycleCode, string toSection, CancellationToken ct = default) =>
            Task.FromResult(1);

        public Task<int> UpdateStatusAsync(
            long studentId, string cycleCode, StudentStatus status, CancellationToken ct = default) =>
            Task.FromResult(1);

        public Task SetDocumentStatusAsync(
            string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<FilesBulkResult> UpsertFilesBulkAsync(
            IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(new FilesBulkResult(items.Count, []));

        public Task<bool> ExistsInAnyCycleAsync(string code, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
            string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<Student>> SearchAsync(
            string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<StudentsByStatusResult> GetByStatusAsync(
            string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
            string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<MovementStats> GetMovementStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<int> CountTotalAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(
            CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private static (StudentCommandService Service, FakeStudentRepository Repo) CreateService()
    {
        var repo = new FakeStudentRepository();
        var actor = new StubActorProvider(Principal);
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var service = new StudentCommandService(repo, actor, new StubUnitOfWork(), guard);
        return (service, repo);
    }

    [Fact]
    public async Task CreateAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, repo) = CreateService();

        var closedRequest = new CreateStudentRequest("C1", "Closed Student", null, null, null, null, null, null, null, ClosedYear, null, null);
        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.CreateAsync(closedRequest));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.Inserted);

        var activeRequest = new CreateStudentRequest("A1", "Active Student", null, null, null, null, null, null, null, ActiveYear, null, null);
        long id = await service.CreateAsync(activeRequest);
        Assert.True(id > 0);
        Assert.Single(repo.Inserted);
    }

    [Fact]
    public async Task BulkUpsertAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, _) = CreateService();

        var closedItems = new[]
        {
            new CreateStudentRequest("C1", "Closed One", null, null, null, null, null, null, null, ClosedYear, null, null),
        };
        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.BulkUpsertAsync(closedItems));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);

        var activeItems = new[]
        {
            new CreateStudentRequest("A1", "Active One", null, null, null, null, null, null, null, ActiveYear, null, null),
        };
        BulkUpsertResult result = await service.BulkUpsertAsync(activeItems);
        Assert.Equal(1, result.Applied);
    }

    [Fact]
    public async Task UpdateAsyncRefusesUpdatingExistingStudentInClosedYear()
    {
        var (service, repo) = CreateService();
        repo.StudentById = new Student
        {
            Id = 1,
            Code = "S1",
            SchoolYear = ClosedYear,
            CycleCode = ActorCycle,
        };

        var fields = new Dictionary<string, object?> { ["full_name"] = "Updated Name" };
        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UpdateAsync(1, fields));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
    }

    [Fact]
    public async Task UpdateAsyncIgnoresImmutableSchoolYearField()
    {
        var (service, repo) = CreateService();
        repo.StudentById = new Student
        {
            Id = 2,
            Code = "S2",
            SchoolYear = ActiveYear,
            CycleCode = ActorCycle,
        };

        var onlySchoolYear = new Dictionary<string, object?> { ["school_year"] = ClosedYear };
        var (successOnly, errorOnly, updatedOnly) = await service.UpdateAsync(2, onlySchoolYear);
        Assert.False(successOnly);
        Assert.Equal("لا توجد حقول صالحة للتحديث.", errorOnly);
        Assert.Equal(0, updatedOnly);
        Assert.Null(repo.LastUpdatedFields);

        var mixedFields = new Dictionary<string, object?>
        {
            ["school_year"] = ClosedYear,
            ["full_name"] = "Updated Name",
        };
        var (successMixed, errorMixed, updatedMixed) = await service.UpdateAsync(2, mixedFields);
        Assert.True(successMixed);
        Assert.Null(errorMixed);
        Assert.Equal(1, updatedMixed);
        Assert.NotNull(repo.LastUpdatedFields);
        Assert.False(repo.LastUpdatedFields.ContainsKey("school_year"));
        Assert.Equal("Updated Name", repo.LastUpdatedFields["full_name"]);
    }

    [Fact]
    public async Task UpdateAsyncAcceptsActiveYearStudentUpdate()
    {
        var (service, repo) = CreateService();
        repo.StudentById = new Student
        {
            Id = 3,
            Code = "S3",
            SchoolYear = ActiveYear,
            CycleCode = ActorCycle,
        };

        var fields = new Dictionary<string, object?> { ["full_name"] = "Active Name" };
        var (success, error, updated) = await service.UpdateAsync(3, fields);
        Assert.True(success);
        Assert.Null(error);
        Assert.Equal(1, updated);
    }

    [Fact]
    public async Task DeleteAsyncRefusesDeletingExistingStudentInClosedYear()
    {
        var (service, repo) = CreateService();
        repo.StudentById = new Student
        {
            Id = 4,
            Code = "S4",
            SchoolYear = ClosedYear,
            CycleCode = ActorCycle,
        };

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.DeleteAsync(4));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
    }

    [Fact]
    public async Task DeleteAsyncAcceptsActiveYearStudentDelete()
    {
        var (service, repo) = CreateService();
        repo.StudentById = new Student
        {
            Id = 5,
            Code = "S5",
            SchoolYear = ActiveYear,
            CycleCode = ActorCycle,
        };

        var (success, error, deleted) = await service.DeleteAsync(5);
        Assert.True(success);
        Assert.Null(error);
        Assert.Equal(1, deleted);
    }

    [Fact]
    public async Task DeleteByYearAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, _) = CreateService();

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.DeleteByYearAsync(ClosedYear));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);

        int count = await service.DeleteByYearAsync(ActiveYear);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task AddMovementAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, repo) = CreateService();
        // The under-lock re-read resolves the same record GetByCodeAsync synthesized.
        repo.StudentById = new Student
        {
            Id = 42,
            Code = "S1",
            SchoolYear = ActiveYear,
            CycleCode = ActorCycle,
            FullName = "Test Student",
        };

        var closedMovement = new AddMovementRequest("S1", "internal", "S1", "S2", "2025-10-01", null, ClosedYear);
        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.AddMovementAsync(closedMovement));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(repo.Movements);

        var activeMovement = new AddMovementRequest("S1", "internal", "S1", "S2", "2026-10-01", null, ActiveYear);
        await service.AddMovementAsync(activeMovement);
        Assert.Single(repo.Movements);
    }

    [Fact]
    public async Task SetDocumentStatusAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, _) = CreateService();

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SetDocumentStatusAsync("S1", ClosedYear, "cin", true));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);

        await service.SetDocumentStatusAsync("S1", ActiveYear, "cin", true);
    }

    [Fact]
    public async Task UpsertFilesBulkAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, _) = CreateService();

        var closedFiles = new[] { new FileUpsertItem("S1", ClosedYear, "cin", true) };
        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.UpsertFilesBulkAsync(closedFiles));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);

        var activeFiles = new[] { new FileUpsertItem("S1", ActiveYear, "cin", true) };
        FilesBulkResult result = await service.UpsertFilesBulkAsync(activeFiles);
        Assert.Equal(1, result.Applied);
    }
}
