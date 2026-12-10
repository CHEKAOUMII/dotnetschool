using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF implementation of <see cref="ITeacherRepository"/>. The application port is
/// synchronous (the teachers page historically wraps calls in Task.Run), so each
/// operation leases the ambient context. Writes block on the async save pipeline
/// so the PostgreSQL year-lock and post-lock re-read in
/// <see cref="Pencil2DbContext.SaveChangesAsync(bool, CancellationToken)"/> apply
/// inside the write transaction (DB-01). Reads are no-tracking; the global filter
/// hides soft-deleted rows and the audit interceptor records creates/updates/deletes.
/// </summary>
public sealed class EfTeacherRepository : ITeacherRepository
{
    private readonly AmbientDbScope _db;

    public EfTeacherRepository(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        return lease.Context.Teachers
            .AsNoTracking()
            .Where(t => t.SchoolYear == schoolYear && t.ArchivedAt == null)
            .OrderBy(t => t.FullName)
            .ThenBy(t => t.Id)
            .ToList();
    }

    public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        return TeacherCycleEligibilityQueries
            .QueryActiveAffiliatedTeachers(lease.Context, schoolYear, cycleCode)
            .ToList();
    }

    public Teacher? Find(int id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        return lease.Context.Teachers
            .AsNoTracking()
            .FirstOrDefault(t => t.Id == id);
    }

    public int Add(Teacher teacher, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        ThrowIfArchivedPpr(context, teacher.SchoolYear, teacher.Ppr, exceptId: 0);
        context.Teachers.Add(teacher);
        TeacherPprConstraint.SaveChangesAsync(context, ct).GetAwaiter().GetResult();
        return teacher.Id;
    }

    public void Update(Teacher teacher, CancellationToken ct = default) =>
        Update(teacher, null, ct);

    public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Teacher? stored = context.Teachers.AsNoTracking().FirstOrDefault(row => row.Id == teacher.Id);
        if (stored?.ArchivedAt is DateTime archivedAt)
        {
            throw RosterArchiveException.ForTeacher(stored.Id, stored.Ppr, archivedAt);
        }

        ThrowIfArchivedPpr(context, teacher.SchoolYear, teacher.Ppr, teacher.Id);
        context.Teachers.Update(teacher);
        if (expectedUpdatedAt.HasValue)
        {
            context.Entry(teacher).Property(t => t.UpdatedAt).OriginalValue = expectedUpdatedAt.Value;
        }

        TeacherPprConstraint.SaveChangesAsync(context, ct).GetAwaiter().GetResult();
    }

    public void SoftDelete(int id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Teacher? teacher = context.Teachers.FirstOrDefault(t => t.Id == id);
        if (teacher is null)
        {
            return;
        }

        // The audit interceptor converts Remove into deleted_at/updated_at and
        // appends the Deleted audit row in the same save.
        context.Teachers.Remove(teacher);
        context.SaveChangesAsync(ct).GetAwaiter().GetResult();
    }

    public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<Teacher> rows = context.Teachers
            .Where(t => t.SchoolYear == schoolYear)
            .ToList();
        if (rows.Count == 0)
        {
            return 0;
        }

        context.Teachers.RemoveRange(rows);
        context.SaveChangesAsync(ct).GetAwaiter().GetResult();
        return rows.Count;
    }

    private static void ThrowIfArchivedPpr(Pencil2DbContext context, string schoolYear, string? ppr, int exceptId)
    {
        if (string.IsNullOrWhiteSpace(ppr))
        {
            return;
        }

        string normalized = ppr.Trim();
        Teacher? holder = context.Teachers.AsNoTracking().FirstOrDefault(row =>
            row.SchoolYear == schoolYear && row.Ppr == normalized && row.Id != exceptId && row.ArchivedAt != null);
        if (holder?.ArchivedAt is DateTime archivedAt)
        {
            throw RosterArchiveException.ForTeacher(holder.Id, holder.Ppr, archivedAt);
        }
    }
}
