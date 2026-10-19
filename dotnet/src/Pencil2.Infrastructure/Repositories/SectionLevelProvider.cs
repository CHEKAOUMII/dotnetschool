// Production ISectionLevelProvider: section -> level map from the sections
// table (FK-backed truth for read-time level derivation). Registered in
// AppComposition; StudentListQueryService falls back to the stored level when
// the provider is absent or a section has no row.
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Students;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class SectionLevelProvider : ISectionLevelProvider
{
    private readonly IDbContextFactory<Pencil2DbContext> _factory;

    public SectionLevelProvider(IDbContextFactory<Pencil2DbContext> factory)
    {
        _factory = factory;
    }

    public async Task<IReadOnlyDictionary<string, string>> GetLevelsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        List<(string SectionCode, string LevelCode)> rows = await context.Sections
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.LevelCode != null)
            .Select(s => new ValueTuple<string, string>(s.SectionCode, s.LevelCode!))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return StudentListFiltering.SectionLevelMapFromSections(rows);
    }
}
