using Pencil2.Domain.Lookups;

namespace Pencil2.Application.ImportCenter.Fet;

/// <summary>
/// Provides read access to active sections and legacy section aliases for FET section mapping.
/// </summary>
public interface ISectionStore
{
    Task<IReadOnlyList<Section>> ListActiveByYearAndCycleAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default);

    Task<IReadOnlyList<SectionAlias>> ListAliasesByCycleAsync(
        string cycleCode,
        CancellationToken ct = default);
}
