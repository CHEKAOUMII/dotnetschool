using System.Text.RegularExpressions;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter.Fet;

internal static class FetTimetableRowRules
{
    private static readonly Regex SubgroupSuffix = new(
        @":G[0-9]+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> DayNames = new(StringComparer.Ordinal)
    {
        "الأحد",
        "الاثنين",
        "الثلاثاء",
        "الأربعاء",
        "الخميس",
        "الجمعة",
        "السبت",
    };

    public static bool IsKnownDay(string day) => DayNames.Contains(day);

    public static bool IsSupportedPosition(string period, string slot)
    {
        string normalizedPeriod = period.ToLowerInvariant();
        string normalizedSlot = slot.ToUpperInvariant();
        return normalizedSlot.Length == 2
            && normalizedSlot[0] == 'H'
            && normalizedSlot[1] is >= '1' and <= '8'
            && (normalizedPeriod is "morning" or "afternoon");
    }

    public static bool IsInSessionCycle(ImportRow row, string sessionCycle)
    {
        string classCycle = ReadText(row, "class_cycle");
        return !CycleCodes.IsKnown(classCycle)
            || string.Equals(classCycle, sessionCycle, StringComparison.OrdinalIgnoreCase);
    }

    public static IEnumerable<string> ExtractClasses(ImportRow row)
    {
        string allSets = ReadText(row, "students_all");
        IEnumerable<string> classNames = allSets.Length == 0
            ? []
            : allSets
                .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(studentSet => SubgroupSuffix.Replace(studentSet, string.Empty));

        return classNames
            .Append(SubgroupSuffix.Replace(ReadText(row, "class"), string.Empty))
            .Where(text => text.Length > 0);
    }

    public static string ReadText(ImportRow row, string key) =>
        row.Values.TryGetValue(key, out string? text) ? text?.Trim() ?? string.Empty : string.Empty;
}
