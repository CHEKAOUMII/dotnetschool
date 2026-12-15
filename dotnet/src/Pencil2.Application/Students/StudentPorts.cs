// M1 Students — application ports (repository + export seam).
// Channel mapping (main/ipc/students.js, main/ipc/schoolOps.js):
//   students:getAll/getCodesByYear/getByCode/search/list -> queries
//   students:add/addBulk/update/delete/deleteByYear/updateStatusBulk/getByStatus -> commands/queries
//   studentFiles:getByYear/upsert/upsertBulk/setDocumentStatus -> files commands/queries
//   studentMovements:getAll/add/getStats -> movement commands/queries
// Role policy lives in Pencil2.Application.Auth.AccessPolicy; repositories trust the
// cycle already authorized and resolved by the calling service.

using System.Globalization;
using Pencil2.Application.Levels;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

/// <summary>
/// Student aggregate persistence. All operations are implicitly scoped to
/// (<paramref name="schoolYear"/>, <paramref name="cycleCode"/>); implementations must
/// never read or write another cycle's rows. Deletes are soft (DeletedAt + audit).
/// </summary>
public interface IStudentRepository
{
    Task<IReadOnlyList<StudentHistoricalEnrollment>> ListPriorEnrollmentsByCodesAsync(
        IReadOnlyCollection<string> codes,
        string beforeSchoolYear,
        string cycleCode,
        CancellationToken ct = default) => throw new NotSupportedException();

    Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
        string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default);

    Task<IReadOnlyList<Student>> ListByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    async Task<IReadOnlyList<StudentDashboardRow>> ListDashboardRowsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        var rows = await ListByYearAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        return rows.Select(StudentDashboardRow.FromStudent).ToArray();
    }

    /// <summary>Display names for requested codes in the live, unarchived roster.</summary>
    async Task<IReadOnlyList<(string Code, string Name)>> ListDisplayNamesAsync(
        IReadOnlyCollection<string> codes, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        var requested = new HashSet<string>(codes, StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<Student> roster = await ListByYearAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        return roster.Where(student => student.ArchivedAt is null && requested.Contains(student.Code))
            .Select(student => (student.Code, student.FullName))
            .ToArray();
    }

    Task<IReadOnlyList<Student>> GetActiveCodesAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<Student?> GetByCodeAsync(
        string code, string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<IReadOnlyList<Student>> ListEnrollmentsByCodeAsync(
        string code, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();

    Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default);

    /// <summary>
    /// Data school years for student record ids in one education cycle.
    /// Ids outside 1..int.MaxValue are ignored. Missing ids are omitted.
    /// Archived records are included so the year guard still sees them;
    /// soft-deleted records stay excluded by the store's live filter.
    /// </summary>
    async Task<IReadOnlyList<StudentRecordYear>> ListRecordYearsByIdsAsync(
        IReadOnlyCollection<long> studentIds, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(studentIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        List<StudentRecordYear> years = [];
        foreach (long id in studentIds.Where(id => id > 0 && id <= int.MaxValue).Distinct())
        {
            Student? student = await GetByIdAsync(id, cycleCode, ct).ConfigureAwait(false);
            if (student is not null)
            {
                years.Add(new StudentRecordYear(id, student.SchoolYear));
            }
        }

        return years;
    }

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

    Task<int> UpdateFieldsAsync(
        long id, string cycleCode, IReadOnlyDictionary<string, object?> fields,
        DateTime? expectedUpdatedAt,
        CancellationToken ct = default) => UpdateFieldsAsync(id, cycleCode, fields, ct);

    /// <summary>Soft delete: sets DeletedAt (audit interceptor writes the audit row).</summary>
    /// <returns>Number of rows soft-deleted (0 or 1).</returns>
    Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default);

    /// <summary>
    /// Year clear: soft-deletes the cycle's students for the year plus their dependent
    /// rows (grades, absences, correspondence, files, movements, profile data),
    /// following deleted students by id — never by year alone. The caller wraps this
    /// in <see cref="Data.IUnitOfWork"/>; future ported modules must contribute their
    /// own cascades through that same unit so the clear stays atomic.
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
    /// Live codes for a year mapped to their owning cycle, used to tell
    /// "belongs to another cycle" apart from "does not exist" during imports.
    /// Soft-deleted rows are excluded so a cleared year can be re-imported.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
        string schoolYear, CancellationToken ct = default);

    /// <summary>
    /// Live cycle ownership for only the requested student codes. Normal callers should
    /// prefer this overload so Massar duplicate checks do not load the year's full index.
    /// </summary>
    async Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
        string schoolYear, IReadOnlyCollection<string> studentCodes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(studentCodes);
        IReadOnlyDictionary<string, string> all = await ListCodeCyclesAsync(schoolYear, ct).ConfigureAwait(false);
        var requested = new HashSet<string>(studentCodes.Where(code => !string.IsNullOrWhiteSpace(code)),
            StringComparer.OrdinalIgnoreCase);
        return all.Where(pair => requested.Contains(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
    }

    async Task<IReadOnlySet<string>> FindCodesInOtherCyclesAsync(
        string schoolYear, string cycleCode, IReadOnlyCollection<string> studentCodes, CancellationToken ct = default)
    {
        IReadOnlyDictionary<string, string> matches = await ListCodeCyclesAsync(schoolYear, studentCodes, ct)
            .ConfigureAwait(false);
        return matches.Where(pair => !EducationCycles.CyclesMatch(pair.Value, cycleCode))
            .Select(pair => pair.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when the code exists in the year under any cycle. Used to distinguish
    /// "foreign cycle" from "unknown" during movement writes.
    /// </summary>
    Task<bool> ExistsInAnyCycleAsync(
        string studentCode, string schoolYear, CancellationToken ct = default);

    // Movements.

    Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<MovementStats> GetMovementStatsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <summary>
    /// Serializes competing movement writes for one student record. Implementations on
    /// PostgreSQL acquire the transaction-scoped per-student-record advisory lock; other
    /// providers default to a no-op. Must be called inside the unit of work, before the
    /// student record or its movements are read for a movement write. The default keeps
    /// remote/desktop adapters compiling unchanged (the server applies the real lock).
    /// </summary>
    Task AcquireStudentMovementLockAsync(
        long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Live movements of one student record, scoped by data school year and education
    /// cycle. The default reconstructs them from <see cref="ListMovementsAsync"/> so
    /// existing adapters keep working; the EF store overrides it with a scoped query.
    /// </summary>
    async Task<IReadOnlyList<StudentMovement>> ListMovementsByStudentAsync(
        long studentId, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        IReadOnlyList<StudentMovementRow> rows = await ListMovementsAsync(schoolYear, cycleCode, ct)
            .ConfigureAwait(false);
        return rows
            .Where(row => row.StudentId == studentId)
            .Select(row => new StudentMovement
            {
                Id = checked((int)row.Id),
                StudentId = checked((int)row.StudentId),
                MovementType = MovementTypeCodes.Parse(row.MovementType),
                FromSection = row.FromSection,
                ToSection = row.ToSection,
                MovementDate = DateOnly.ParseExact(row.MovementDate, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                Notes = row.Notes,
                SchoolYear = row.SchoolYear,
                CycleCode = cycleCode,
            })
            .ToArray();
    }

    /// <summary>
    /// Inserts one movement row. The caller resolves and stamps StudentId/CycleCode
    /// first and applies the movement's student side-effects in the same unit.
    /// </summary>
    Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default);

    /// <summary>Sets a student's section and creates/restores the sections FK row.</summary>
    /// <returns>Number of rows updated (0 or 1).</returns>
    Task<int> UpdateSectionAsync(
        long id, string cycleCode, string section, CancellationToken ct = default);

    /// <summary>Sets a student's status (movement departure/arrival side-effect).</summary>
    /// <returns>Number of rows updated (0 or 1).</returns>
    Task<int> UpdateStatusAsync(
        long id, string cycleCode, StudentStatus status, CancellationToken ct = default);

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

/// <summary>Data school year of one student record in the queried education cycle.</summary>
public sealed record StudentRecordYear(long StudentId, string SchoolYear);

public sealed record StudentHistoricalEnrollment(
    string Code,
    string SchoolYear,
    string? Section,
    string Level,
    StudentStatus Status);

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
