using System.Linq;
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
    Task<IReadOnlyList<AbsenceDto>> GetByStudentCodesAsync(
        IReadOnlyList<string> studentCodes, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(studentCodes);
        return DefaultGetByStudentCodesAsync(studentCodes, schoolYear, cycleCode, ct);
    }

    private async Task<IReadOnlyList<AbsenceDto>> DefaultGetByStudentCodesAsync(
        IReadOnlyList<string> studentCodes, string schoolYear, string cycleCode, CancellationToken ct)
    {
        List<AbsenceDto> results = [];
        foreach (string code in studentCodes)
        {
            IReadOnlyList<AbsenceDto> list = await GetByStudentCodeAsync(code, schoolYear, cycleCode, ct).ConfigureAwait(false);
            results.AddRange(list);
        }

        return results;
    }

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

    Task<AbsenceDto?> FindByIdAsync(long id, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default);
    Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default);
    Task<AbsenceStatsDto> GetStatsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
    Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
    async Task<AbsenceAnalyticsDto> GetAnalyticsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        AbsenceStatsDto stats = await GetStatsAsync(schoolYear, cycleCode, ct)
            .ConfigureAwait(false);
        IReadOnlyList<StudentAbsenceSummaryDto> summaries =
            await GetSummaryByStudentAsync(schoolYear, cycleCode, ct)
                .ConfigureAwait(false);
        return new AbsenceAnalyticsDto(
            stats,
            summaries.Select(summary => summary.TotalHours).ToList());
    }

    /// <summary>Distinct (student_code, month, absence_type) keys for the coverage guard.</summary>
    Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<MonthlyAbsenceImportResult> ApplyMonthlyBatchAsync(
        string schoolYear, string cycleCode, IReadOnlyList<MonthlyAbsenceWrite> writes, CancellationToken ct = default) =>
        throw new NotSupportedException();

    /// <summary>
    /// Acquires transaction-scoped month locks on PostgreSQL for the specified students before
    /// reading baseline daily/monthly absence rows (prevents lost updates under READ COMMITTED).
    /// No-op on SQLite and test doubles.
    /// </summary>
    Task AcquireMonthLocksAsync(
        string schoolYear, string month, IEnumerable<string> studentCodes, CancellationToken ct = default) =>
        Task.CompletedTask;

    Task<int> CountAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default) =>
        Task.FromResult(0);

    Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(
        string schoolYear, string cycleCode, string? section, DateOnly? targetDate, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AbsenceDay>>(Array.Empty<AbsenceDay>());
    async Task<IReadOnlyList<AbsenceDay>> ListDaysInRangeAsync(
        string schoolYear,
        string cycleCode,
        string? sectionCode,
        DateOnly startDate,
        DateOnly endDate,
        CancellationToken ct = default)
    {
        IReadOnlyList<AbsenceDay> all = await ListDaysAsync(schoolYear, cycleCode, sectionCode, null, ct).ConfigureAwait(false);
        return all.Where(d => d.AbsenceDate >= startDate && d.AbsenceDate <= endDate).ToList();
    }

    Task<IReadOnlyList<AbsenceDay>> GetDaysByStudentCodeAsync(
        string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AbsenceDay>>(Array.Empty<AbsenceDay>());

    Task<IReadOnlyList<AbsenceDay>> GetDaysByStudentCodesAsync(
        IReadOnlyList<string> studentCodes, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(studentCodes);
        return DefaultGetDaysByStudentCodesAsync(studentCodes, schoolYear, cycleCode, ct);
    }

    private async Task<IReadOnlyList<AbsenceDay>> DefaultGetDaysByStudentCodesAsync(
        IReadOnlyList<string> studentCodes, string schoolYear, string cycleCode, CancellationToken ct)
    {
        List<AbsenceDay> results = [];
        foreach (string code in studentCodes)
        {
            IReadOnlyList<AbsenceDay> list = await GetDaysByStudentCodeAsync(code, schoolYear, cycleCode, ct).ConfigureAwait(false);
            results.AddRange(list);
        }

        return results;
    }

    Task<int> SaveDailyAbsencesAsync(
        string schoolYear, string cycleCode, string section, DateOnly absenceDate,
        IReadOnlyList<AbsenceDay> dayRows, IReadOnlyList<string> deleteStudentCodes, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<ClassSessionStatus>> GetSessionStatusesAsync(
        string schoolYear, string cycleCode, string section, DateOnly sessionDate, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<ClassSessionStatus>>(Array.Empty<ClassSessionStatus>());

    Task SaveSessionStatusesAsync(
        string schoolYear, string cycleCode, string section, DateOnly sessionDate,
        IReadOnlyList<ClassSessionStatus> statuses, CancellationToken ct = default) =>
        throw new NotSupportedException();
}
