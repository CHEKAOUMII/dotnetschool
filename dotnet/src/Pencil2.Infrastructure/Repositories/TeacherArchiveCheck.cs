using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

internal sealed record TeacherArchiveCheck(int Id, string? Ppr, DateTime? ArchivedAt)
{
    public static IQueryable<TeacherArchiveCheck> ById(Pencil2DbContext context, int id) =>
        Project(context.Teachers.Where(row => row.Id == id));

    public static IQueryable<TeacherArchiveCheck>? ByPpr(Pencil2DbContext context, Teacher teacher, int exceptId)
    {
        if (string.IsNullOrWhiteSpace(teacher.Ppr))
        {
            return null;
        }

        string normalized = teacher.Ppr.Trim();
        string schoolYear = teacher.SchoolYear;
        return Project(context.Teachers.Where(row => row.SchoolYear == schoolYear
            && row.Ppr == normalized && row.Id != exceptId && row.ArchivedAt != null));
    }

    public void ThrowIfArchived()
    {
        if (ArchivedAt is DateTime archivedAt)
        {
            throw RosterArchiveException.ForTeacher(Id, Ppr, archivedAt);
        }
    }

    private static IQueryable<TeacherArchiveCheck> Project(IQueryable<Teacher> teachers) =>
        teachers.AsNoTracking().Select(row => new TeacherArchiveCheck(row.Id, row.Ppr, row.ArchivedAt));
}
