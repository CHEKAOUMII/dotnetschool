// Real class rosters for teacher documents: sections of the document year/cycle
// plus pupil counts from the students table (all enrolment statuses, never the
// grade-record subset). The query is read-only and returns empty for a blank scope.
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfTeacherRosterQuery : ITeacherRosterQuery
{
    private readonly AmbientDbScope _db;

    public EfTeacherRosterQuery(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<TeacherRosterSection>> ListSectionsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        string year = (schoolYear ?? string.Empty).Trim();
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (year.Length == 0 || cycle.Length == 0)
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        var sections = await context.Sections.AsNoTracking()
            .Where(s => s.SchoolYear == year && s.CycleCode == cycle && s.IsActive && s.DeletedAt == null)
            .Select(s => new { s.SectionCode, s.LevelCode })
            .ToListAsync(ct).ConfigureAwait(false);
        var levels = await context.EducationLevels.AsNoTracking()
            .Where(l => l.CycleCode == cycle && l.DeletedAt == null)
            .Select(l => new { l.LevelCode, l.LabelAr })
            .ToListAsync(ct).ConfigureAwait(false);
        var pupils = await context.Students.AsNoTracking()
            .Where(s => s.SchoolYear == year && s.CycleCode == cycle
                && s.Section != null && s.Section != string.Empty)
            .GroupBy(s => s.Section!)
            .Select(g => new { Section = g.Key, Count = g.Count() })
            .ToDictionaryAsync(c => c.Section, c => c.Count, StringComparer.OrdinalIgnoreCase, ct)
            .ConfigureAwait(false);

        Dictionary<string, string?> sectionLevels = new(sections.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var section in sections)
        {
            sectionLevels.TryAdd(section.SectionCode, section.LevelCode);
        }

        Dictionary<string, string> labels = levels
            .GroupBy(l => l.LevelCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().LabelAr, StringComparer.OrdinalIgnoreCase);
        return BuildRoster(sectionLevels, labels, pupils);
    }

    private static List<TeacherRosterSection> BuildRoster(
        Dictionary<string, string?> sectionLevels,
        Dictionary<string, string> labels,
        Dictionary<string, int> pupils)
    {
        foreach (string code in pupils.Keys)
        {
            sectionLevels.TryAdd(code, null);
        }

        List<TeacherRosterSection> rows = new(sectionLevels.Count);
        foreach (var (code, level) in sectionLevels)
        {
            string? label = level is null ? null : labels.GetValueOrDefault(level, level);
            rows.Add(new TeacherRosterSection(code, level, label, pupils.GetValueOrDefault(code)));
        }

        return rows.OrderBy(row => row.LevelLabel ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(row => row.SectionCode, StringComparer.Ordinal).ToList();
    }
}
