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
        Pencil2DbContext context = lease.Context;        var sections = await context.Sections.AsNoTracking()
            .Where(s => s.SchoolYear == year && s.CycleCode == cycle && s.IsActive && s.DeletedAt == null)
            .Select(s => new { s.SectionCode, s.LevelCode })
            .ToListAsync(ct).ConfigureAwait(false);
        var levels = await context.EducationLevels.AsNoTracking()
            .Where(l => l.CycleCode == cycle && l.DeletedAt == null)
            .Select(l => new { l.LevelCode, l.LabelAr })
            .ToListAsync(ct).ConfigureAwait(false);
        var counts = await context.Students.AsNoTracking()
            .Where(s => s.SchoolYear == year && s.CycleCode == cycle
                && s.Section != null && s.Section != string.Empty)
            .GroupBy(s => s.Section!)
            .Select(g => new { Section = g.Key, Count = g.Count() })
            .ToListAsync(ct).ConfigureAwait(false);        Dictionary<string, int> pupils = counts.ToDictionary(
            c => c.Section, c => c.Count, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> labels = levels
            .GroupBy(l => l.LevelCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().LabelAr, StringComparer.OrdinalIgnoreCase);
        HashSet<string> codes = new(sections.Select(s => s.SectionCode), StringComparer.OrdinalIgnoreCase);
        codes.UnionWith(pupils.Keys);
        List<TeacherRosterSection> rows = [];
        foreach (string code in codes)
        {
            string? levelCode = sections
                .FirstOrDefault(s => string.Equals(s.SectionCode, code, StringComparison.OrdinalIgnoreCase))?.LevelCode;
            string? label = levelCode is not null && labels.TryGetValue(levelCode, out string? found)
                ? found : levelCode;
            rows.Add(new TeacherRosterSection(code, levelCode, label, pupils.GetValueOrDefault(code)));
        }
        return rows.OrderBy(r => r.LevelLabel ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(r => r.SectionCode, StringComparer.Ordinal).ToList();
    }
}