using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter;

/// <summary>Import persistence port for timetable JSON documents scoped to a school year and cycle.</summary>
public interface ITimetableDataStore
{
    Task<TimetableDataRow?> GetAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task UpsertAsync(
        string schoolYear, string cycleCode, string json, CancellationToken ct = default);

    Task DeleteAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
}
