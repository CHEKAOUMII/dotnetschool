using Microsoft.EntityFrameworkCore;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF Core implementation of <see cref="ISubjectAliasStore"/> backed by <c>subject_aliases</c>.
/// </summary>
public sealed class EfSubjectAliasStore : ISubjectAliasStore
{
    private readonly AmbientDbScope _db;

    public EfSubjectAliasStore(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<SubjectAlias>> ListByCycleAsync(
        string cycleCode,
        CancellationToken ct = default)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.SubjectAliases
            .AsNoTracking()
            .Where(alias => alias.CycleCode == cycle)
            .OrderBy(alias => alias.RawAlias)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task UpsertAsync(
        string cycleCode,
        string rawAlias,
        string subjectCode,
        string source = "manual:fet",
        CancellationToken ct = default)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();
        string raw = (rawAlias ?? string.Empty).Trim();
        string code = (subjectCode ?? string.Empty).Trim();
        string normalized = LookupNormalizer.Normalize(raw);

        if (string.IsNullOrEmpty(cycle) || string.IsNullOrEmpty(normalized) || string.IsNullOrEmpty(code))
        {
            return;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        bool subjectExists = context.ChangeTracker.Entries<EducationSubject>()
                .Any(e => string.Equals(e.Entity.SubjectCode, code, StringComparison.Ordinal))
            || await context.EducationSubjects
                .IgnoreQueryFilters()
                .AnyAsync(s => s.SubjectCode == code, ct)
                .ConfigureAwait(false);

        if (!subjectExists)
        {
            string labelAr = SubjectCatalog.GetLabel(code) ?? code;
            context.EducationSubjects.Add(new EducationSubject
            {
                SubjectCode = code,
                LabelAr = labelAr,
                SortOrder = 999,
                IsActive = true,
                Source = RuleSource.Custom,
            });
        }

        SubjectAlias? existing = await context.SubjectAliases
            .FirstOrDefaultAsync(alias => alias.CycleCode == cycle && alias.NormalizedAlias == normalized, ct)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            existing.SubjectCode = code;
            existing.RawAlias = raw;
            existing.Source = source;
            existing.NormalizerVersion = LookupNormalizer.Version;
            context.SubjectAliases.Update(existing);
        }
        else
        {
            SubjectAlias alias = new()
            {
                CycleCode = cycle,
                RawAlias = raw,
                NormalizedAlias = normalized,
                SubjectCode = code,
                Source = source,
                NormalizerVersion = LookupNormalizer.Version,
            };
            context.SubjectAliases.Add(alias);
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
