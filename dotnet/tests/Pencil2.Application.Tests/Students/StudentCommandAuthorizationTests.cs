using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Students;

/// <summary>
/// Task 9 + ADR 0004: every student write fails closed before touching the
/// repository. Every stored role now holds StudentsWrite, so the fail-closed
/// actors are retired slugs (<c>viewer</c>/<c>teacher</c>), which receive nothing.
/// </summary>
public sealed class StudentCommandAuthorizationTests
{
    private static readonly StudentCommandService Viewer = new(
        new ThrowingStudentRepository(),
        new StubActorProvider(new ActorContext(
            9, "C", new HashSet<string>(StringComparer.Ordinal) { "viewer" })),
        new StubUnitOfWork());

    private static CreateStudentRequest NewStudent() =>
        new("M1", "Name", null, null, null, null, "S1", null, null, "2025/2026", null, null);

    [Fact]
    public async Task EveryWriteMethodRejectsAViewer()
    {
        await AssertForbidden(() => Viewer.CreateAsync(NewStudent()));
        await AssertForbidden(() => Viewer.BulkUpsertAsync([NewStudent()]));
        await AssertForbidden(() => Viewer.UpdateAsync(
            1, new Dictionary<string, object?> { ["full_name"] = "New" }));
        await AssertForbidden(() => Viewer.DeleteAsync(1));
        await AssertForbidden(() => Viewer.DeleteByYearAsync("2025/2026"));
        await AssertForbidden(() => Viewer.UpdateStatusBulkAsync([(1, "active")]));
        await AssertForbidden(() => Viewer.AddMovementAsync(
            new AddMovementRequest("M1", "internal", "S1", "S2", "2025-10-01", null, "2025/2026")));
        await AssertForbidden(() => Viewer.SetDocumentStatusAsync("M1", "2025/2026", "cin", true));
        await AssertForbidden(() => Viewer.UpsertFilesBulkAsync(
            [new FileUpsertItem("M1", "2025/2026", "cin", true)]));
    }

    [Fact]
    public async Task RetiredTeacherRoleCannotCreateAStudent()
    {
        StudentCommandService teacher = new(
            new ThrowingStudentRepository(),
            new StubActorProvider(new ActorContext(
                9, "C", new HashSet<string>(StringComparer.Ordinal) { "teacher" })),
            new StubUnitOfWork());

        await AssertForbidden(() => teacher.CreateAsync(NewStudent()));
    }

    [Fact]
    public async Task MissingCycleDoesNotBypassTheRoleCheck()
    {
        StudentCommandService viewer = new(
            new ThrowingStudentRepository(),
            new StubActorProvider(new ActorContext(
                9, string.Empty, new HashSet<string>(StringComparer.Ordinal) { "viewer" })),
            new StubUnitOfWork());

        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(
            () => viewer.DeleteAsync(1));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
    }

    private static async Task AssertForbidden(Func<Task> action)
    {
        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(action);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    /// <summary>Any repository call is a bug once authorization has failed.</summary>
    private sealed class ThrowingStudentRepository : IStudentRepository
    {
        private static InvalidOperationException Unexpected() =>
            new("repository must not be called");

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
            string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<Student?> GetByCodeAsync(
            string code, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<IReadOnlyList<Student>> SearchAsync(
            string schoolYear, string cycleCode, string name, string className, string code,
            CancellationToken ct = default) =>
            throw Unexpected();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<BulkUpsertResult> UpsertBulkAsync(
            IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<int> UpdateFieldsAsync(
            long id, string cycleCode, IReadOnlyDictionary<string, object?> fields,
            CancellationToken ct = default) =>
            throw Unexpected();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<int> SoftDeleteByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<StudentsByStatusResult> GetByStatusAsync(
            string schoolYear, string cycleCode, string status, string section, string searchTerm,
            CancellationToken ct = default) =>
            throw Unexpected();
        public Task<int> UpdateStatusBulkAsync(
            IReadOnlyList<(long StudentId, string Status)> items, string cycleCode,
            CancellationToken ct = default) =>
            throw Unexpected();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
            string schoolYear, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<MovementStats> GetMovementStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<bool> ExistsInAnyCycleAsync(
            string studentCode, string schoolYear, CancellationToken ct = default) =>
            throw Unexpected();
        public Task InsertMovementAsync(
            StudentMovement movement, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<int> UpdateSectionAsync(
            long id, string cycleCode, string section, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<int> UpdateStatusAsync(
            long id, string cycleCode, StudentStatus status, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task SetDocumentStatusAsync(
            string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent,
            CancellationToken ct = default) =>
            throw Unexpected();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(
            IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<int> CountTotalAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw Unexpected();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) =>
            throw Unexpected();
    }
}
