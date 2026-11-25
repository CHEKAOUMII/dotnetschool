using Microsoft.EntityFrameworkCore;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF Core implementation of <see cref="ISectionStore"/> backed by <c>sections</c> and <c>section_aliases</c>.
/// </summary>
public sealed class EfSectionStore : ISectionStore
{
    private readonly AmbientDbScope _db;

    public EfSectionStore(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<Section>> ListActiveByYearAndCycleAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        string year = (schoolYear ?? string.Empty).Trim();
        string cycle = (cycleCode ?? string.Empty).Trim();

        await using DbContextLease lease = _db.Lease();
        return await lease.Context.Sections
            .AsNoTracking()
            .Where(s => s.SchoolYear == year && s.CycleCode == cycle && s.IsActive && s.DeletedAt == null)
            .OrderBy(s => s.SectionCode)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SectionAlias>> ListAliasesByCycleAsync(
        string cycleCode,
        CancellationToken ct = default)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();

        await using DbContextLease lease = _db.Lease();
        return await lease.Context.SectionAliases
            .AsNoTracking()
            .Where(a => a.CycleCode == cycle && a.DeletedAt == null)
            .OrderBy(a => a.NormalizedAlias)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }
}
