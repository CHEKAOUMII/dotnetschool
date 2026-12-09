using Pencil2.Application.Levels;

namespace Pencil2.App.ImportCenter;

internal static class ImportBatchCoordinator
{
    public static T? ChooseActiveGroup<T>(
        IEnumerable<T> groups,
        Func<T, string> schoolYear,
        Func<T, string> cycleCode,
        Func<T, int> importableCount,
        string? contextSchoolYear,
        string? contextCycleCode) where T : class
    {
        var ranked = groups.Select(group => new
        {
            Group = group,
            Year = schoolYear(group),
            Cycle = cycleCode(group),
            Count = importableCount(group),
        }).ToList();

        return ranked.FirstOrDefault(group => MatchesDestination(
                group.Year, group.Cycle, contextSchoolYear, contextCycleCode))?.Group
            ?? ranked.OrderByDescending(group => group.Cycle.Length > 0 && group.Count > 0)
                .ThenByDescending(group => group.Count)
                .ThenBy(group => group.Year, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.Cycle, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()?.Group;
    }

    public static bool MatchesDestination(
        string schoolYear, string cycleCode, string? contextSchoolYear, string? contextCycleCode) =>
        cycleCode.Length > 0
        && ImportBatchPlanner.SameSchoolYear(schoolYear, contextSchoolYear)
        && EducationCycles.CyclesMatch(cycleCode, contextCycleCode);

    public static IEnumerable<(T Newest, IReadOnlyList<T> Duplicates)> FindDuplicates<T>(
        IEnumerable<T> items,
        Func<T, string?> key,
        Func<T, DateTime> timestamp,
        Func<T, string> path)
    {
        var groups = items.Select(item => (Item: item, Key: key(item)))
            .Where(entry => entry.Key is not null)
            .GroupBy(entry => entry.Key!, entry => entry.Item, StringComparer.Ordinal);

        foreach (var group in groups)
        {
            T[] ordered = group.OrderByDescending(timestamp)
                .ThenBy(path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (ordered.Length > 1)
            {
                yield return (ordered[0], ordered[1..]);
            }
        }
    }
}
