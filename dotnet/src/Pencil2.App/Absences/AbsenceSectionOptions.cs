namespace Pencil2.App.Absences;

internal static class AbsenceSectionOptions
{
    internal const string AllLevels = "جميع المستويات";
    internal const string AllSections = "كل الأقسام";

    internal static IEnumerable<string> Levels(IEnumerable<(string Section, string? Level)> sections) =>
        sections.Select(entry => entry.Level?.Trim())
            .OfType<string>()
            .Where(level => level.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Prepend(AllLevels);

    internal static IEnumerable<string> Sections(
        IEnumerable<(string Section, string? Level)> sections, string? level) =>
        sections.Where(entry => string.IsNullOrWhiteSpace(level) || level == AllLevels
                || string.Equals(entry.Level?.Trim(), level, StringComparison.OrdinalIgnoreCase))
            .Select(entry => entry.Section)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
}
