using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter;

/// <summary>Import persistence port for timetable JSON documents scoped to a school year and cycle.</summary>
public interface ITimetableDataStore
{
    Task<TimetableDataRow?> GetAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(
        string schoolYear, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TimetableDataRow>>(Array.Empty<TimetableDataRow>());

    async Task<IReadOnlyList<TimetableDataRow>> ListByYearAndCycleAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default) =>
        (await ListByYearAsync(schoolYear, ct).ConfigureAwait(false))
            .Where(row =>
                string.Equals(row.SchoolYear, schoolYear, StringComparison.Ordinal)
                && string.Equals(row.CycleCode, cycleCode, StringComparison.OrdinalIgnoreCase))
            .ToArray();

    Task UpsertAsync(
        string schoolYear,
        string cycleCode,
        string json,
        CancellationToken ct = default);

    Task UpsertAsync(
        string schoolYear,
        string cycleCode,
        string json,
        int? expectedRevision,
        string? expectedGenerationId = null,
        string? policyJson = null,
        string? newGenerationId = null,
        CancellationToken ct = default) =>
        UpsertAsync(schoolYear, cycleCode, json, ct);

    Task DeleteAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
}
