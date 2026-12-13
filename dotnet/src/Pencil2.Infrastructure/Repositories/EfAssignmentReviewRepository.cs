// M6 teachers-list gap: EF adapter for the teaching-assignment review queue.
// Leases the ambient unit-of-work context (same policy as the other repositories)
// and never writes outside the review decision columns.

using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed partial class EfAssignmentReviewRepository : IAssignmentReviewRepository
{
    private readonly AmbientDbScope _db;

    public EfAssignmentReviewRepository(
        IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<AssignmentReviewRow>> ListForTeacherAsync(
        int teacherId, string schoolYear, CancellationToken ct = default)
    {
        using DbContextLease lease = _db.Lease();
        return await (from assignment in lease.Context.Set<TeacherTeachingAssignment>().AsNoTracking()
                      join teacher in lease.Context.Teachers.AsNoTracking()
                          on assignment.TeacherId equals teacher.Id
                      where assignment.TeacherId == teacherId
                          && assignment.SchoolYear == schoolYear
                      orderby assignment.CycleCode, assignment.LevelCode, assignment.Section,
                          assignment.SubjectCode
                      select new AssignmentReviewRow(assignment, teacher.FullName))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AssignmentReviewRow>> ListReviewQueueAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using DbContextLease lease = _db.Lease();
        return await (from assignment in lease.Context.Set<TeacherTeachingAssignment>().AsNoTracking()
                      join teacher in lease.Context.Teachers.AsNoTracking()
                          on assignment.TeacherId equals teacher.Id
                      where assignment.SchoolYear == schoolYear
                          && assignment.CycleCode == cycleCode
                          && assignment.Confidence == AssignmentConfidence.ReviewRequired
                          && assignment.IsActive
                      orderby teacher.FullName, assignment.LevelCode, assignment.Section,
                          assignment.SubjectCode
                      select new AssignmentReviewRow(assignment, teacher.FullName))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<AssignmentReviewRow?> FindAsync(int id, CancellationToken ct = default)
    {
        using DbContextLease lease = _db.Lease();
        return await (from assignment in lease.Context.Set<TeacherTeachingAssignment>().AsNoTracking()
                      join teacher in lease.Context.Teachers.AsNoTracking()
                          on assignment.TeacherId equals teacher.Id
                      where assignment.Id == id
                      select new AssignmentReviewRow(assignment, teacher.FullName))
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    public async Task UpdateDecisionAsync(
        int id,
        string cycleCode,
        string confidence,
        string decisionSource,
        int? decidedByUserId,
        string decidedAt,
        bool isActive,
        CancellationToken ct = default)
    {
        using DbContextLease lease = _db.Lease();
        TeacherTeachingAssignment? row = await lease.Context
            .Set<TeacherTeachingAssignment>()
            .FirstOrDefaultAsync(assignment => assignment.Id == id, ct).ConfigureAwait(false);
        if (row is null)
        {
            return;
        }

        row.CycleCode = cycleCode;
        row.Confidence = confidence;
        row.DecisionSource = decisionSource;
        row.DecidedByUserId = decidedByUserId;
        row.DecidedAt = decidedAt;
        row.IsActive = isActive;
        await lease.Context.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
