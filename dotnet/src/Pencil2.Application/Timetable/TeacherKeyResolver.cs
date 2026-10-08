// M7: teacher-key resolution, ported from js/shared/timetable-utils.js
// (ttResolveTeacherKeys). Phases: 1) by ID -> 2) exact name -> 3) normalized
// (diacritics/articles stripped) -> 4) partial substring. First phase with any
// hit wins; results are distinct keys.
using System.Globalization;

namespace Pencil2.Application.Timetable;

public sealed record StoredTeacherEntry(
    string Key,
    int? TeacherId,
    string TeacherName,
    string DisplayName,
    string SourceName,
    string SourceDisplayName);

public static class TeacherKeyResolver
{
    public static IReadOnlyList<string> ResolveKeys(
        IEnumerable<StoredTeacherEntry> entries,
        int? teacherId,
        string? teacherName)
    {
        var list = entries.Where(e => !string.IsNullOrWhiteSpace(e.Key)).ToList();
        string targetName = (teacherName ?? string.Empty).Trim();
        if (teacherId is null or 0 && targetName.Length == 0)
        {
            return Array.Empty<string>();
        }

        if (teacherId is not null and not 0)
        {
            var byId = list.Where(e => e.TeacherId == teacherId).Select(e => e.Key).Distinct().ToList();
            if (byId.Count > 0)
            {
                return byId;
            }
        }

        if (targetName.Length == 0)
        {
            return Array.Empty<string>();
        }

        var exact = list.Where(e => Fields(e).Any(f => f == targetName))
            .Select(e => e.Key).Distinct().ToList();
        if (exact.Count > 0)
        {
            return exact;
        }

        string normalizedTarget = NormalizeName(targetName);
        var normalized = list.Where(e => Fields(e).Any(f => NormalizeName(f) == normalizedTarget))
            .Select(e => e.Key).Distinct().ToList();
        if (normalized.Count > 0)
        {
            return normalized;
        }

        return list.Where(e => Fields(e).Any(f =>
                f.Contains(targetName, StringComparison.OrdinalIgnoreCase)
                || NormalizeName(f).Contains(normalizedTarget, StringComparison.Ordinal)))
            .Select(e => e.Key).Distinct().ToList();
    }

    private static IEnumerable<string> Fields(StoredTeacherEntry e)
    {
        yield return e.TeacherName.Trim();
        yield return e.DisplayName.Trim();
        yield return e.SourceDisplayName.Trim();
        yield return e.SourceName.Trim();
        yield return e.Key.Replace("tafwij:", string.Empty, StringComparison.Ordinal).Replace('_', ' ').Trim();
    }

    /// <summary>
    /// Mirrors ttNormalizeName: underscores to spaces, strip Arabic diacritics
    /// (U+064B-U+065F, U+0670) and the definite article, collapse whitespace.
    /// </summary>
    public static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        string s = name.Replace('_', ' ');
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (char ch in s)
        {
            if ((ch >= '\u064B' && ch <= '\u065F') || ch == '\u0670')
            {
                continue;
            }

            sb.Append(ch);
        }

        // Strip definite article occurrences the way /\bال/g does for Arabic text.
        s = sb.ToString().Replace(" ال", " ", StringComparison.Ordinal);
        if (s.StartsWith("ال", StringComparison.Ordinal))
        {
            s = s.Substring(2);
        }

        return string.Join(" ", s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .ToLower(CultureInfo.InvariantCulture);
    }
}
