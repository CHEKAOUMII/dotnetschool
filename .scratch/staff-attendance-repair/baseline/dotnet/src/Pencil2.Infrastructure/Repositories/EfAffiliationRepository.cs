using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF implementation of <see cref="IAffiliationRepository"/>. Ministry/manual
/// rows live in teacher_cycle_affiliations (not soft-deletable), so manual removal
/// is a real DELETE; the operation is audited explicitly by <see cref="AuditAsync"/>
/// in the same unit of work as the row write.
/// </summary>
public sealed class EfAffiliationRepository : IAffiliationRepository
{
    private readonly AmbientDbScope _db;

    public EfAffiliationRepository(
        IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<TeacherCycleAffiliation?> FindAsync(
        int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.TeacherCycleAffiliations
            .AsNoTracking()
            .FirstOrDefaultAsync(
                a => a.TeacherId == teacherId
                    && a.SchoolYear == schoolYear
                    && a.CycleCode == cycleCode,
                ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TeacherCycleAffiliation>> ListForTeacherAsync(
        int teacherId, string schoolYear, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.TeacherCycleAffiliations
            .AsNoTracking()
            .Where(a => a.TeacherId == teacherId && a.SchoolYear == schoolYear)
            .OrderBy(a => a.CycleCode)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<Teacher?> FindTeacherAsync(int teacherId, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.Teachers
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == teacherId, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Known cycles include soft-deleted masters (D-C): a previously-used cycle
    /// stays a valid target for an existing affiliation, while institution
    /// availability below requires a live, active row.
    /// </summary>
    public async Task<bool> IsKnownCycleAsync(string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.Cycles
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(c => c.Code == cycleCode, ct)
            .ConfigureAwait(false);
    }

    public async Task<bool> IsInstitutionCycleAsync(string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.Cycles
            .AsNoTracking()
            .AnyAsync(c => c.Code == cycleCode && c.IsActive, ct)
            .ConfigureAwait(false);
    }

    public async Task UpsertAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(affiliation);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        TeacherCycleAffiliation? row = null;
        if (affiliation.Id > 0)
        {
            row = await context.TeacherCycleAffiliations
                .FirstOrDefaultAsync(a => a.Id == affiliation.Id, ct)
                .ConfigureAwait(false);
        }

        row ??= await context.TeacherCycleAffiliations
            .FirstOrDefaultAsync(
                a => a.TeacherId == affiliation.TeacherId
                    && a.SchoolYear == affiliation.SchoolYear
                    && a.CycleCode == affiliation.CycleCode,
                ct)
            .ConfigureAwait(false);

        if (row is null)
        {
            context.TeacherCycleAffiliations.Add(affiliation);
        }
        else
        {
            row.TeacherId = affiliation.TeacherId;
            row.SchoolYear = affiliation.SchoolYear;
            row.CycleCode = affiliation.CycleCode;
            row.Source = affiliation.Source;
            row.IsActive = affiliation.IsActive;
            row.Reason = affiliation.Reason;
            row.Note = affiliation.Note;
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteManualAsync(
        int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        TeacherCycleAffiliation? row = await context.TeacherCycleAffiliations
            .FirstOrDefaultAsync(
                a => a.TeacherId == teacherId
                    && a.SchoolYear == schoolYear
                    && a.CycleCode == cycleCode,
                ct)
            .ConfigureAwait(false);
        if (row is null)
        {
            return;
        }

        context.TeacherCycleAffiliations.Remove(row);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task AuditAsync(
        string kind, int teacherId, string schoolYear, string source,
        IReadOnlyList<string> cycles, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cycles);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        var summary = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["schoolYear"] = schoolYear,
            ["source"] = source,
            ["cycles"] = cycles,
        };
        context.AuditLog.Add(new AuditLogEntry
        {
            UtcAt = context.UtcNow,
            ActorUserId = context.CurrentUser.UserId,
            Action = AuditAction.Updated,
            EntityType = "TeacherCycleAffiliation",
            EntityId = teacherId.ToString(CultureInfo.InvariantCulture),
            CycleCode = cycles.Count == 1 ? cycles[0] : null,
            BeforeJson = null,
            AfterJson = JsonSerializer.Serialize(summary),
            Reason = kind,
        });
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
