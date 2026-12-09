using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Grades;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

internal readonly record struct EligibleTeacherMatch(
    Teacher Teacher,
    TeacherCycleAffiliation Affiliation);

internal static class TeacherCycleEligibilityQueries
{
    internal static IQueryable<Teacher> QueryActiveAffiliatedTeachers(
        Pencil2DbContext context,
        string schoolYear,
        string cycleCode)
    {
        ArgumentNullException.ThrowIfNull(context);
        string year = (schoolYear ?? string.Empty).Trim();
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (year.Length == 0 || cycle.Length == 0)
        {
            return context.Teachers.AsNoTracking().Where(_ => false);
        }

        return context.Teachers
            .AsNoTracking()
            .Where(t =>
                t.SchoolYear == year
                && t.Active
                && t.ArchivedAt == null
                && context.TeacherCycleAffiliations.Any(a =>
                    a.TeacherId == t.Id
                    && a.SchoolYear == year
                    && a.CycleCode == cycle
                    && a.IsActive))
            .OrderBy(t => t.FullName)
            .ThenBy(t => t.Id);
    }

    internal static async Task<List<EligibleTeacherOption>> ListEligibleTeacherOptionsAsync(
        Pencil2DbContext context,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        string year = (schoolYear ?? string.Empty).Trim();
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (year.Length == 0 || cycle.Length == 0)
        {
            return [];
        }

        return await (
            from teacher in context.Teachers.AsNoTracking()
            join affiliation in context.TeacherCycleAffiliations.AsNoTracking()
                on new { TeacherId = teacher.Id, teacher.SchoolYear }
                equals new { affiliation.TeacherId, affiliation.SchoolYear }
            where teacher.SchoolYear == year
                && teacher.Active
                && teacher.ArchivedAt == null
                && affiliation.CycleCode == cycle
                && affiliation.IsActive
            orderby teacher.FullName, teacher.Id
            select new EligibleTeacherOption(
                teacher.Id,
                teacher.FullName,
                teacher.SpecialtySubject ?? teacher.Subject,
                year,
                cycle,
                affiliation.Id))
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    internal static async Task<(Teacher? Teacher, TeacherCycleAffiliation? Affiliation)> InspectTeacherEligibilityAsync(
        Pencil2DbContext context,
        int teacherId,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        string year = (schoolYear ?? string.Empty).Trim();
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (teacherId <= 0 || year.Length == 0 || cycle.Length == 0)
        {
            return (null, null);
        }

        Teacher? teacher = await context.Teachers
            .AsNoTracking()
            .SingleOrDefaultAsync(
                t => t.Id == teacherId && t.SchoolYear == year && t.Active && t.ArchivedAt == null,
                ct)
            .ConfigureAwait(false);
        if (teacher is null)
        {
            return (null, null);
        }

        TeacherCycleAffiliation? affiliation = await context.TeacherCycleAffiliations
            .AsNoTracking()
            .SingleOrDefaultAsync(
                a => a.TeacherId == teacher.Id
                    && a.SchoolYear == year
                    && a.CycleCode == cycle
                    && a.IsActive,
                ct)
            .ConfigureAwait(false);

        return (teacher, affiliation);
    }

    internal static async Task<EligibleTeacherMatch?> FindActiveAffiliatedTeacherAsync(
        Pencil2DbContext context,
        int teacherId,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        (Teacher? teacher, TeacherCycleAffiliation? affiliation) =
            await InspectTeacherEligibilityAsync(context, teacherId, schoolYear, cycleCode, ct)
                .ConfigureAwait(false);

        return teacher is not null && affiliation is not null
            ? new EligibleTeacherMatch(teacher, affiliation)
            : null;
    }
}
