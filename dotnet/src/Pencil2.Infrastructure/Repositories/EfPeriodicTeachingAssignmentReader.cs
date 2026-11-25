using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF Core implementation of <see cref="IPeriodicTeachingAssignmentReader"/> over
/// <c>teacher_teaching_assignments</c> and <c>teachers</c>.
/// </summary>
public sealed class EfPeriodicTeachingAssignmentReader : IPeriodicTeachingAssignmentReader
{
    private static readonly StringComparer ArabicComparer =
        StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), ignoreCase: true);

    private readonly AmbientDbScope _db;

    public EfPeriodicTeachingAssignmentReader(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<PeriodicTeachingAssignmentOption>> ListActiveByYearAndCycleAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        string year = (schoolYear ?? string.Empty).Trim();
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (year.Length == 0 || cycle.Length == 0)
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        var rawRows = await (from assignment in lease.Context.Set<TeacherTeachingAssignment>().AsNoTracking()
                             join teacher in lease.Context.Teachers.AsNoTracking()
                                 on new { assignment.TeacherId, assignment.SchoolYear }
                                 equals new { TeacherId = teacher.Id, teacher.SchoolYear }
                             where assignment.SchoolYear == year
                                 && assignment.CycleCode == cycle
                                 && assignment.IsActive
                                 && assignment.Confidence != AssignmentConfidence.Rejected
                                 && teacher.Active
                             select new
                             {
                                 assignment.Id,
                                 assignment.TeacherId,
                                 teacher.FullName,
                                 teacher.Ppr,
                                 assignment.Section,
                                 assignment.LevelCode,
                                 assignment.SubjectCode,
                                 assignment.SubjectLabel,
                                 assignment.Confidence,
                             })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return rawRows
            .Where(row => !string.IsNullOrWhiteSpace(row.Section))
            .Select(row =>
            {
                string? subjectCode = TrimOrNull(row.SubjectCode)
                    ?? SubjectCatalog.ResolveCode(row.SubjectLabel);
                string subjectLabel = TrimOrNull(row.SubjectLabel)
                    ?? SubjectCatalog.GetLabel(subjectCode)
                    ?? subjectCode
                    ?? string.Empty;

                return new PeriodicTeachingAssignmentOption(
                    row.Id,
                    row.TeacherId,
                    row.FullName.Trim(),
                    TrimOrNull(row.Ppr),
                    row.Section!.Trim(),
                    TrimOrNull(row.LevelCode),
                    subjectCode,
                    subjectLabel,
                    row.Confidence);
            })
            .Where(option => !SubjectCatalog.IsNonExamSubject(option.SubjectCode))
            .OrderBy(option => option.Section, ArabicComparer)
            .ThenBy(option => option.SubjectLabel, ArabicComparer)
            .ThenBy(option => option.TeacherName, ArabicComparer)
            .ThenBy(option => option.AssignmentId)
            .ToList();
    }

    private static string? TrimOrNull(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}
