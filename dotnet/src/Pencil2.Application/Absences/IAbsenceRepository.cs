using Pencil2.Domain.Absences;

namespace Pencil2.Application.Absences;

/// <summary>
/// Persistence port for absences. Implemented by Infrastructure (EF). Every
/// operation is async and leases the ambient unit-of-work context (or a
/// short-lived one outside a unit); all queries are scoped to
/// (schoolYear, cycleCode) and soft-deleted rows are excluded.
/// </summary>
public interface IAbsenceRepository
{
    Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
    Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(
        long studentId, string schoolYear, string cycleCode, CancellationToken ct = default);
    Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
        string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default);
    Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(
        string section, string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <returns>1 when applied, 0 when the stored row's cycle drifted (upsert guard → skip).</returns>
    Task<int> UpsertAsync(Absence row, CancellationToken ct = default);

    /// <summary>
    /// Applies a batch in one context/save. Returns one result per input row in
    /// order; false means the row was skipped by the cycle guard. The default
    /// implementation keeps test doubles and alternate implementations correct
    /// without forcing them to add batching.
    /// </summary>
    async Task<IReadOnlyList<bool>> UpsertBatchAsync(
        IReadOnlyList<Absence> rows, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        bool[] applied = new bool[rows.Count];
        for (int i = 0; i < rows.Count; i++)
        {
            applied[i] = await UpsertAsync(rows[i], ct).ConfigureAwait(false) > 0;
        }

        return applied;
    }

    Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default);
    Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default);
    Task<AbsenceStatsDto> GetStatsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
    Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <summary>Distinct (student_code, month, absence_type) keys for the coverage guard.</summary>
    Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
}
