using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

internal sealed class EfRosterArchiveStore(AmbientDbScope db) : IRosterArchiveStore
{
    public async Task<RosterArchivePage> ListStudentsAsync(
        string schoolYear, string cycleCode, RosterListScope scope, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        IQueryable<Student> query = lease.Context.Students.AsNoTracking()
            .Where(student => student.SchoolYear == schoolYear && student.CycleCode == cycleCode);
        query = scope == RosterListScope.Archived
            ? query.Where(student => student.ArchivedAt != null)
            : query.Where(student => student.ArchivedAt == null);
        List<RosterArchiveCandidate> students = await ProjectStudents(
                query.OrderBy(student => student.FullName).ThenBy(student => student.Id))
            .ToListAsync(ct).ConfigureAwait(false);
        return new RosterArchivePage(true, students);
    }

    public async Task<RosterArchivePage> ListTeachersAsync(
        string schoolYear, string cycleCode, RosterListScope scope, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        Pencil2DbContext context = lease.Context;
        IQueryable<int> affiliated = context.TeacherCycleAffiliations
            .Where(row => row.SchoolYear == schoolYear && row.CycleCode == cycleCode)
            .Select(row => row.TeacherId);
        IQueryable<Teacher> query = context.Teachers.AsNoTracking()
            .Where(teacher => teacher.SchoolYear == schoolYear && affiliated.Contains(teacher.Id));
        query = scope == RosterListScope.Archived
            ? query.Where(teacher => teacher.ArchivedAt != null)
            : query.Where(teacher => teacher.ArchivedAt == null);
        List<RosterArchiveCandidate> teachers = await query
            .OrderBy(teacher => teacher.FullName).ThenBy(teacher => teacher.Id)
            .Select(teacher => new RosterArchiveCandidate(
                teacher.Id,
                RosterSubject.Teacher,
                teacher.FullName,
                teacher.Ppr,
                teacher.SchoolYear,
                cycleCode,
                teacher.ArchivedAt,
                teacher.Active))
            .ToListAsync(ct).ConfigureAwait(false);
        return new RosterArchivePage(true, teachers);
    }

    public async Task<RosterArchiveCandidate?> FindStudentByCodeAsync(
        string code, string schoolYear, string cycleCode, CancellationToken ct)
    {
        await using DbContextLease lease = db.Lease();
        IQueryable<Student> query = lease.Context.Students.AsNoTracking()
            .Where(row => row.Code == code
                && row.SchoolYear == schoolYear
                && row.CycleCode == cycleCode
                && row.ArchivedAt != null);
        return await ProjectStudents(query).FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    private static IQueryable<RosterArchiveCandidate> ProjectStudents(IQueryable<Student> students) =>
        students.Select(student => new RosterArchiveCandidate(
            student.Id,
            RosterSubject.Student,
            student.FullName,
            student.Code,
            student.SchoolYear,
            student.CycleCode,
            student.ArchivedAt,
            IsActive(student.Status)));

    // The value converter trims legacy stored codes before this comparison.
    private static bool IsActive(StudentStatus status) => status == StudentStatus.Active;

    public Task<RosterArchiveResult> ArchiveStudentAsync(
        RosterArchiveRequest request, DateTime archivedAt, long? actorUserId, CancellationToken ct) =>
        ArchiveAsync(request, archivedAt, student: true, ct);

    public Task<RosterArchiveResult> ArchiveTeacherAsync(
        RosterArchiveRequest request, DateTime archivedAt, long? actorUserId, CancellationToken ct) =>
        ArchiveAsync(request, archivedAt, student: false, ct);

    private async Task<RosterArchiveResult> ArchiveAsync(
        RosterArchiveRequest request, DateTime archivedAt, bool student, CancellationToken ct)
    {
        if (request.Id <= 0 || request.Id > int.MaxValue)
        {
            return new RosterArchiveResult(RosterArchiveStatus.NotFound, request.Id, null, null);
        }

        int id = (int)request.Id;
        await using DbContextLease lease = db.Lease();
        Pencil2DbContext context = lease.Context;
        if (student)
        {
            Student? row = await context.Students.FirstOrDefaultAsync(
                item => item.Id == id && item.SchoolYear == request.SchoolYear && item.CycleCode == request.CycleCode,
                ct).ConfigureAwait(false);
            if (row is null)
            {
                return new RosterArchiveResult(RosterArchiveStatus.NotFound, request.Id, null, null);
            }

            return await StampAsync(context, row, row.ArchivedAt, row.UpdatedAt, archivedAt, request, () => row.ArchivedAt = archivedAt, ct)
                .ConfigureAwait(false);
        }

        Teacher? teacher = await context.Teachers.FirstOrDefaultAsync(
            item => item.Id == id && item.SchoolYear == request.SchoolYear, ct).ConfigureAwait(false);
        if (teacher is null)
        {
            return new RosterArchiveResult(RosterArchiveStatus.NotFound, request.Id, null, null);
        }

        bool affiliated = await context.TeacherCycleAffiliations.AnyAsync(
            row => row.TeacherId == id && row.SchoolYear == request.SchoolYear && row.CycleCode == request.CycleCode,
            ct).ConfigureAwait(false);
        if (!affiliated)
        {
            return new RosterArchiveResult(RosterArchiveStatus.NotFound, request.Id, null, null);
        }

        return await StampAsync(
            context,
            teacher,
            teacher.ArchivedAt,
            teacher.UpdatedAt,
            archivedAt,
            request,
            () => teacher.ArchivedAt = archivedAt,
            ct).ConfigureAwait(false);
    }

    private static async Task<RosterArchiveResult> StampAsync(
        Pencil2DbContext context,
        object row,
        DateTime? alreadyArchived,
        DateTime updatedAt,
        DateTime archivedAt,
        RosterArchiveRequest request,
        Action stamp,
        CancellationToken ct)
    {
        if (alreadyArchived.HasValue)
        {
            return new RosterArchiveResult(RosterArchiveStatus.AlreadyArchived, request.Id, alreadyArchived, updatedAt);
        }

        if (request.ExpectedUpdatedAt is DateTime expected && expected != updatedAt)
        {
            return new RosterArchiveResult(RosterArchiveStatus.Conflict, request.Id, null, updatedAt);
        }

        stamp();
        if (request.ExpectedUpdatedAt is DateTime token)
        {
            context.Entry(row).Property(nameof(Student.UpdatedAt)).OriginalValue = token;
        }

        try
        {
            using (AuditSaveChangesInterceptor.WithReason("أرشفة"))
            using (AuditSaveChangesInterceptor.WithCycle(request.CycleCode))
            {
                await context.SaveChangesAsync(ct).ConfigureAwait(false);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            return new RosterArchiveResult(RosterArchiveStatus.Conflict, request.Id, null, updatedAt);
        }

        return new RosterArchiveResult(RosterArchiveStatus.Archived, request.Id, archivedAt, archivedAt);
    }
}
