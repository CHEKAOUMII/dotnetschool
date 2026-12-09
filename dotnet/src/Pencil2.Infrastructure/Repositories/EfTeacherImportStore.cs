using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF implementation of the PPR import port. Every operation leases the ambient
/// context, so teacher, alias, affiliation, and pipeline audit writes share a unit.
/// </summary>
public sealed class EfTeacherImportStore : ITeacherImportStore
{
    private readonly AmbientDbScope _db;

    public EfTeacherImportStore(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<Teacher>> ListByYearAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string year = (schoolYear ?? string.Empty).Trim();
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.Teachers
            .AsNoTracking()
            .Where(teacher => teacher.SchoolYear == year)
            .OrderBy(teacher => teacher.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<int> AddAsync(Teacher teacher, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        await RefuseArchivedTeacherAsync(context, teacher.SchoolYear, teacher.Ppr, exceptId: 0, ct).ConfigureAwait(false);
        context.Teachers.Add(teacher);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return teacher.Id;
    }

    public async Task UpdateAsync(Teacher teacher, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Teacher? stored = await context.Teachers.AsNoTracking()
            .FirstOrDefaultAsync(row => row.Id == teacher.Id, ct).ConfigureAwait(false);
        if (stored?.ArchivedAt is DateTime archivedAt)
        {
            throw RosterArchiveException.ForTeacher(stored.Id, stored.Ppr, archivedAt);
        }

        await RefuseArchivedTeacherAsync(context, teacher.SchoolYear, teacher.Ppr, teacher.Id, ct).ConfigureAwait(false);
        context.Teachers.Update(teacher);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string year = (schoolYear ?? string.Empty).Trim();
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.TeacherAliases
            .AsNoTracking()
            .Where(alias => alias.SchoolYear == year)
            .OrderBy(alias => alias.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public Task UpsertAliasAsync(
        int teacherId,
        string schoolYear,
        string aliasName,
        string source,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(teacherId);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(aliasName);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        string alias = aliasName.Trim();
        string normalized = TeacherNameKey.NormalizeIdentityKey(alias);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("Alias must contain a normalizable name.", nameof(aliasName));
        }

        var request = new AliasUpsertRequest(
            teacherId, schoolYear.Trim(), alias, normalized, source);
        return UpsertAliasAsync(request, ct);
    }

    public async Task RetargetAliasAsync(
        int oldTeacherId,
        int newTeacherId,
        string schoolYear,
        string aliasName,
        string source,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(newTeacherId);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(aliasName);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        string alias = aliasName.Trim();
        string normalized = TeacherNameKey.NormalizeIdentityKey(alias);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("Alias must contain a normalizable name.", nameof(aliasName));
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        TeacherAlias? existing = await context.TeacherAliases.FirstOrDefaultAsync(
            row => (oldTeacherId > 0 ? row.TeacherId == oldTeacherId : true)
                && row.SchoolYear == schoolYear
                && row.AliasNormalized == normalized,
            ct).ConfigureAwait(false);

        if (existing is not null)
        {
            existing.TeacherId = newTeacherId;
            existing.AliasName = alias;
            existing.Source = source;
        }
        else
        {
            context.TeacherAliases.Add(new TeacherAlias
            {
                TeacherId = newTeacherId,
                SchoolYear = schoolYear.Trim(),
                AliasName = alias,
                AliasNormalized = normalized,
                Source = source,
                NormalizerVersion = 1,
            });
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private async Task UpsertAliasAsync(AliasUpsertRequest request, CancellationToken ct)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        TeacherAlias? existing = await FindAliasAsync(context, request, ct).ConfigureAwait(false);
        if (existing is null)
        {
            context.TeacherAliases.Add(CreateAlias(request));
        }
        else
        {
            UpdateImportedAlias(existing, request);
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static Task<TeacherAlias?> FindAliasAsync(
        Pencil2DbContext context, AliasUpsertRequest request, CancellationToken ct) =>
        context.TeacherAliases.FirstOrDefaultAsync(
            row => row.TeacherId == request.TeacherId
                && row.SchoolYear == request.SchoolYear
                && row.AliasNormalized == request.NormalizedName,
            ct);

    private static TeacherAlias CreateAlias(AliasUpsertRequest request) =>
        new()
        {
            TeacherId = request.TeacherId,
            SchoolYear = request.SchoolYear,
            AliasName = request.AliasName,
            AliasNormalized = request.NormalizedName,
            Source = request.Source,
            NormalizerVersion = LookupNormalizer.Version,
        };

    private static void UpdateImportedAlias(TeacherAlias existing, AliasUpsertRequest request)
    {
        if (existing.Source?.StartsWith("manual:", StringComparison.OrdinalIgnoreCase) == true)
        {
            return;
        }

        existing.AliasName = request.AliasName;
        existing.AliasNormalized = request.NormalizedName;
        existing.Source = request.Source;
        existing.NormalizerVersion = LookupNormalizer.Version;
    }

    private static async Task RefuseArchivedTeacherAsync(
        Pencil2DbContext context, string schoolYear, string? ppr, int exceptId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ppr))
        {
            return;
        }

        string normalized = ppr.Trim();
        Teacher? holder = await context.Teachers.AsNoTracking().FirstOrDefaultAsync(
            row => row.SchoolYear == schoolYear && row.Ppr == normalized && row.Id != exceptId && row.ArchivedAt != null,
            ct).ConfigureAwait(false);
        if (holder?.ArchivedAt is DateTime archivedAt)
        {
            throw RosterArchiveException.ForTeacher(holder.Id, holder.Ppr, archivedAt);
        }
    }

    private sealed record AliasUpsertRequest(
        int TeacherId, string SchoolYear, string AliasName, string NormalizedName, string Source);
}
