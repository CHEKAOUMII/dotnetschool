using Pencil2.Domain.Lookups;

namespace Pencil2.Application.ImportCenter.Fet;

/// <summary>
/// Scoped persistence store for annual FET section mappings.
/// </summary>
public interface IFetSectionMappingStore
{
    Task<IReadOnlyList<FetSectionMapping>> ListByYearAndCycleAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default);

    Task UpsertAsync(
        string schoolYear,
        string cycleCode,
        string sourceName,
        string sectionCode,
        CancellationToken ct = default);
}
