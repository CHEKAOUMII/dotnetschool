// M1 Students — application ports (repository + actor context + export seam).
// Channel mapping (main/ipc/students.js, main/ipc/schoolOps.js):
//   students:getAll/getCodesByYear/getByCode/search/list -> queries
//   students:add/addBulk/update/delete/deleteByYear/updateStatusBulk/getByStatus -> commands/queries
//   studentFiles:getByYear/upsert/upsertBulk/setDocumentStatus -> files commands/queries
//   studentMovements:getAll/add/getStats -> movement commands/queries
// Role policy: reads need an authenticated session; writes need any stored role
// except 'viewer' (Electron: WRITE_ROLES = ALLOWED_ROLES minus viewer).

using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

/// <summary>
/// Caller-resolved security context. The cycle is resolved from the session in the
/// host (Electron: resolveCycleForRequest in main) and passed in explicitly —
/// handlers never accept a cycle from renderer input and never guess one.
/// </summary>
/// <param name="UserId">Authenticated user id.</param>
/// <param name="CycleCode">Session education cycle (must be a supported cycle).</param>
/// <param name="Roles">Stored role slugs of the session user.</param>
public sealed record ActorContext(long UserId, string CycleCode, IReadOnlySet<string> Roles)
{
    public const string ViewerRole = "viewer";

    public string RequireCycle()
    {
        if (string.IsNullOrWhiteSpace(CycleCode))
        {
            throw new StudentValidationException("السلك التعليمي غير محدد لهذه العملية");
        }

        return CycleCode.Trim();
    }

    public void RequireWriteRole()
    {
        bool onlyViewer = Roles.Count == 1
            && Roles.Any(r => string.Equals(r, ViewerRole, StringComparison.OrdinalIgnoreCase));
        if (Roles.Count == 0 || onlyViewer)
        {
            throw new UnauthorizedAccessException("This operation requires a non-viewer role.");
        }
    }

    public void RequireAdmin()
    {
        if (!Roles.Any(r => string.Equals(
                r, Pencil2.Application.Auth.Roles.Admin, StringComparison.OrdinalIgnoreCase)))
        {
            throw new UnauthorizedAccessException("This operation requires the admin role.");
        }
    }
}

/// <summary>
/// Student aggregate persistence. All operations are implicitly scoped to
/// (<paramref name="schoolYear"/>, <paramref name="cycleCode"/>); implementations must
/// never read or write another cycle's rows. Deletes are soft (DeletedAt + audit).
/// </summary>
public interface IStudentRepository
{
    Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
        string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default);

    Task<IReadOnlyList<Student>> ListByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<IReadOnlyList<Student>> GetActiveCodesAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<Student?> GetByCodeAsync(
        string code, string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default);

    Task<IReadOnlyList<Student>> SearchAsync(
        string schoolYear, string cycleCode, string name, string className, string code,
        CancellationToken ct = default);

    /// <returns>New row id.</returns>
    Task<long> InsertAsync(Student student, CancellationToken ct = default);

    /// <summary>
    /// Bulk upsert mirroring addBulk: conflict on (code, school_year) updates in place
    /// only when the existing row belongs to <paramref name="cycleCode"/>; status is
    /// updated only when the item provides one; level/school_name keep existing values
    /// on blank input; cross-cycle codes are reported as skipped, never overwritten.
    /// </summary>
    Task<BulkUpsertResult> UpsertBulkAsync(
        IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default);

    /// <returns>Number of rows updated (0 or 1).</returns>
    Task<int> UpdateFieldsAsync(
        long id, string cycleCode, IReadOnlyDictionary<string, object?> fields,
        CancellationToken ct = default);

    /// <summary>Soft delete: sets DeletedAt (audit interceptor writes the audit row).</summary>
    /// <returns>Number of rows soft-deleted (0 or 1).</returns>
    Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default);

    /// <summary>
    /// Year clear: soft-deletes the cycle's students for the year plus their dependent
    /// rows (grades, absences, correspondence, files, movements, profile data),
    /// following deleted students by id — never by year alone.
    /// </summary>
    /// <returns>Number of students soft-deleted.</returns>
    Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<StudentsByStatusResult> GetByStatusAsync(
        string schoolYear, string cycleCode, string status, string section, string searchTerm,
        CancellationToken ct = default);

    /// <summary>
    /// Bulk status update. Invalid ids and invalid statuses are skipped silently
    /// (Electron: continue); returns the number of rows updated.
    /// </summary>
    Task<int> UpdateStatusBulkAsync(
        IReadOnlyList<(long StudentId, string Status)> items, string cycleCode,
        CancellationToken ct = default);

    Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <summary>
    /// Codes for a year in ANY cycle — codes only, never rows — used to tell
    /// "belongs to another cycle" apart from "does not exist" during imports.
    /// </summary>
    Task<IReadOnlySet<string>> ListCodesAnyCycleAsync(string schoolYear, CancellationToken ct = default);

    // Movements.

    Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<MovementStats> GetMovementStatsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <summary>
    /// Inserts the movement and applies Electron's side-effects atomically:
    /// internal + to_section -> student.section; departure/dropout -> status
    /// 'inactive' (PQ-1); arrival -> status 'active'. All side-effects cycle-guarded.
    /// </summary>
    Task AddMovementAsync(
        StudentMovement movement, string studentCode, CancellationToken ct = default);

    // Files.

    Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <summary>
    /// Single doc upsert. Unknown student code throws; foreign-cycle owner throws
    /// (single-row writes fail loudly, mirroring upsertOne).
    /// </summary>
    Task SetDocumentStatusAsync(
        string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent,
        CancellationToken ct = default);

    /// <summary>
    /// Bulk doc upsert: unknown codes throw (aborting the batch); foreign-cycle rows
    /// are reported and skipped (mirroring upsertBulk).
    /// </summary>
    Task<FilesBulkResult> UpsertFilesBulkAsync(
        IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default);

    // Catalog / stats lookups (filter-manager dropdowns).

    Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default);
    Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
    Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
    Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <summary>
    /// Distinct non-empty school years across all non-deleted students in any cycle.
    /// </summary>
    Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default);
}

/// <summary>
/// Status-sheet Excel export (ClosedXML adapter lives in Infrastructure/Reporting,
/// owned by the timetable/exams/reporting package). Sheet: «الوضعية الدراسية».
/// </summary>
public interface IStudentStatusExcelExporter
{
    Task ExportAsync(
        IReadOnlyList<StudentWithStatus> rows, StatusSummary summary, string filePath,
        CancellationToken ct = default);
}
