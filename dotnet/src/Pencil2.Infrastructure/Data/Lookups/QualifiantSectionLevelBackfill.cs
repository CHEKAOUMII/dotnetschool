using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Levels;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;

namespace Pencil2.Infrastructure.Data.Lookups;

/// <summary>
/// Idempotently repairs current-year qualifiant sections and student rows whose
/// level collapsed to a coarse fallback (TC / 1BAC / 2BAC) when the section code
/// identifies a specific track (e.g. 1BACSH-1, 2BACSH-1).
/// </summary>
public static class QualifiantSectionLevelBackfill
{
    public static async Task<int> RunAsync(
        Pencil2DbContext db,
        string? currentSchoolYear,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (string.IsNullOrWhiteSpace(currentSchoolYear))
        {
            return 0;
        }

        string year = currentSchoolYear.Trim();
        List<Section> sections = await db.Sections
            .Where(s => s.CycleCode == CycleCodes.Qualifiant
                && s.SchoolYear == year
                && s.LevelCode != null)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        List<Section> candidates = sections
            .Where(s => QualifiantLevels.IsCoarseLevelCode(s.LevelCode))
            .ToList();
        if (candidates.Count == 0)
        {
            return 0;
        }

        List<EducationLevel> levels = await db.EducationLevels.IgnoreQueryFilters()
            .Where(l => l.CycleCode == CycleCodes.Qualifiant && !l.IsWildcard)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        Dictionary<string, EducationLevel> levelsByCode = levels
            .GroupBy(l => l.LevelCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        HashSet<string> candidateCodes = candidates
            .Select(s => s.SectionCode)
            .ToHashSet(StringComparer.Ordinal);
        List<Student> students = await db.Students
            .Where(s => s.CycleCode == CycleCodes.Qualifiant
                && s.SchoolYear == year
                && s.Section != null
                && candidateCodes.Contains(s.Section))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        ILookup<string, Student> studentsBySection = students
            .Where(s => !string.IsNullOrWhiteSpace(s.Section))
            .ToLookup(s => s.Section!, StringComparer.Ordinal);

        int updatedSections = 0;
        bool changed = false;

        foreach (Section section in candidates)
        {
            if (!QualifiantLevels.TryMatchSpecificTrack(
                    section.SectionCode, out string targetCode, out string targetLabel))
            {
                continue;
            }

            List<Student> sectionStudents = studentsBySection[section.SectionCode].ToList();
            bool hasDifferentSpecificLevel = sectionStudents.Any(s =>
                !string.IsNullOrWhiteSpace(s.Level)
                && !QualifiantLevels.IsCoarseLevelLabel(s.Level)
                && !string.Equals(s.Level.Trim(), targetLabel, StringComparison.Ordinal));
            if (hasDifferentSpecificLevel)
            {
                continue;
            }

            if (!levelsByCode.TryGetValue(targetCode, out EducationLevel? targetLevel))
            {
                targetLevel = new EducationLevel
                {
                    LevelCode = targetCode,
                    CycleCode = CycleCodes.Qualifiant,
                    LabelAr = targetLabel,
                    SortOrder = 99,
                    IsActive = true,
                    Source = RuleSource.Custom,
                };
                db.EducationLevels.Add(targetLevel);
                levelsByCode[targetCode] = targetLevel;
            }
            else if (targetLevel.DeletedAt.HasValue)
            {
                targetLevel.DeletedAt = null;
                targetLevel.IsActive = true;
            }

            section.LevelCode = targetLevel.LevelCode;
            updatedSections++;
            changed = true;

            foreach (Student student in sectionStudents)
            {
                if (string.IsNullOrWhiteSpace(student.Level)
                    || QualifiantLevels.IsCoarseLevelLabel(student.Level))
                {
                    student.Level = targetLabel;
                }
            }
        }

        if (changed)
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return updatedSections;
    }
}
