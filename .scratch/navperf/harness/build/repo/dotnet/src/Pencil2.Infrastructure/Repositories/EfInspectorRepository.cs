// Staff-section rebuild plan §4.2: EF adapter for the inspectors port. Live rows via
// the global soft-delete filter; the audit interceptor records creates/updates/deletes.
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfInspectorRepository : IInspectorRepository
{
    private readonly AmbientDbScope _db;

    public EfInspectorRepository(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public Task<IReadOnlyList<Inspector>> ListAsync(string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        using DbContextLease lease = _db.Lease();
        return ListCoreAsync(lease.Context, schoolYear, ct);
    }

    private static async Task<IReadOnlyList<Inspector>> ListCoreAsync(
        Pencil2DbContext context, string schoolYear, CancellationToken ct)
    {
        List<Inspector> rows = await context.Inspectors.AsNoTracking()
            .Where(i => i.SchoolYear == schoolYear)
            .OrderBy(i => i.LastName).ThenBy(i => i.FirstName).ThenBy(i => i.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        return rows;
    }

    public async Task<InspectorStats> GetStatsAsync(string schoolYear, DateOnly today, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        using DbContextLease lease = _db.Lease();
        string monthPrefix = today.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
        var rows = lease.Context.Inspectors.AsNoTracking().Where(i => i.SchoolYear == schoolYear);
        int total = await rows.CountAsync(ct).ConfigureAwait(false);
        int active = await rows.CountAsync(i => i.Status == "نشط", ct).ConfigureAwait(false);
        int specialties = await rows
            .Where(i => i.Specialty != null && i.Specialty != "")
            .Select(i => i.Specialty).Distinct().CountAsync(ct).ConfigureAwait(false);
        int visits = await lease.Context.Inspectors.AsNoTracking()
            .Where(i => i.SchoolYear == schoolYear
                && i.LastVisitDate != null
                && i.LastVisitDate.StartsWith(monthPrefix))
            .CountAsync(ct).ConfigureAwait(false);
        return new InspectorStats(total, active, specialties, visits);
    }

    public Task<Inspector?> GetAsync(int id, CancellationToken ct = default)
    {
        using DbContextLease lease = _db.Lease();
        return lease.Context.Inspectors.AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == id, ct);
    }

    public async Task<IReadOnlyList<string>> GetSpecialtiesAsync(string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        using DbContextLease lease = _db.Lease();
        List<string> rows = await lease.Context.Inspectors.AsNoTracking()
            .Where(i => i.SchoolYear == schoolYear && i.Specialty != null && i.Specialty != "")
            .Select(i => i.Specialty).Distinct().OrderBy(s => s).ToListAsync(ct).ConfigureAwait(false);
        return rows;
    }

    public async Task AddAsync(Inspector inspector, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inspector);
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        context.Inspectors.Add(inspector);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task UpdateAsync(Inspector inspector, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inspector);
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Inspector? stored = await context.Inspectors.FirstOrDefaultAsync(i => i.Id == inspector.Id, ct)
            .ConfigureAwait(false);
        if (stored is null)
        {
            return;
        }

        // Update whitelist (§5.3): names, specialty, phone, email, status, last_visit_date, notes.
        stored.LastName = inspector.LastName;
        stored.FirstName = inspector.FirstName;
        stored.Specialty = inspector.Specialty;
        stored.Phone = inspector.Phone;
        stored.Email = inspector.Email;
        stored.Status = inspector.Status;
        stored.LastVisitDate = inspector.LastVisitDate;
        stored.Notes = inspector.Notes;
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Inspector? stored = await context.Inspectors.FirstOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false);
        if (stored is null)
        {
            return;
        }

        context.Inspectors.Remove(stored);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
