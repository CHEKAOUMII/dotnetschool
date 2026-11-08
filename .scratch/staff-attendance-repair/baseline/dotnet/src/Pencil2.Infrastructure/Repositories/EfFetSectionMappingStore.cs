using Microsoft.EntityFrameworkCore;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF Core implementation of <see cref="IFetSectionMappingStore"/> backed by <c>fet_section_mappings</c>.
/// Writes go through tracked entities in the ambient unit of work so the closed-year
/// backstop, concurrency and audit invariants apply, matching the other lookup stores.
/// </summary>
public sealed class EfFetSectionMappingStore : IFetSectionMappingStore
{
    private readonly AmbientDbScope _db;

    public EfFetSectionMappingStore(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<FetSectionMapping>> ListByYearAndCycleAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        ValidateScope(schoolYear, cycleCode, out string year, out string cycle);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        // Materialize the whole scoped set (bounded by the number of FET source names);
        // the caller resolves mappings in memory and any schema problem fails visibly.
        return await db.FetSectionMappings
            .AsNoTracking()
            .Where(mapping => mapping.SchoolYear == year && mapping.CycleCode == cycle)
            .OrderBy(mapping => mapping.SourceName)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task UpsertAsync(
        string schoolYear,
        string cycleCode,
        string sourceName,
        string sectionCode,
        CancellationToken ct = default)
    {
        ValidateScope(schoolYear, cycleCode, out string year, out string cycle);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionCode);

        string source = sourceName.Trim();
        // Codes are stored as upper-invariant canonical section codes.
        string code = sectionCode.Trim().ToUpperInvariant();

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;

        // Global soft-delete filter hides soft-deleted rows; a new row may then be
        // inserted without clashing with the partial unique index (deleted_at IS NULL).
        FetSectionMapping? existing = await db.FetSectionMappings
            .FirstOrDefaultAsync(
                mapping => mapping.SchoolYear == year
                    && mapping.CycleCode == cycle
                    && mapping.SourceName == source,
                ct)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            existing.SectionCode = code;
            // UpdatedAt is stamped by the context on SaveChanges.
        }
        else
        {
            db.FetSectionMappings.Add(new FetSectionMapping
            {
                SchoolYear = year,
                CycleCode = cycle,
                SourceName = source,
                SectionCode = code,
            });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static void ValidateScope(
        string schoolYear,
        string cycleCode,
        out string year,
        out string cycle)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        year = schoolYear.Trim();
        cycle = cycleCode.Trim();
    }
}
