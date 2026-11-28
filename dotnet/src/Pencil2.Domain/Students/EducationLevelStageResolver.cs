using System.Globalization;
using System.Text.RegularExpressions;
using Pencil2.Domain.Grading;

namespace Pencil2.Domain.Students;

public static class EducationLevelStageResolver
{
    private static readonly Regex TrailingSectionNumber =
        new(@"[-_\s]?\d+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string? Resolve(
        string? cycleCode,
        string? sectionDerivedLevel,
        string? storedLevel,
        string? section)
    {
        string? resolved = Canonicalize(sectionDerivedLevel, cycleCode);
        if (resolved is not null)
        {
            return resolved;
        }

        resolved = Canonicalize(storedLevel, cycleCode);
        if (resolved is not null)
        {
            return resolved;
        }

        string? sectionLevel = string.IsNullOrWhiteSpace(section)
            ? null
            : TrailingSectionNumber.Replace(section.Trim(), string.Empty).Trim();
        return Canonicalize(sectionLevel, cycleCode);
    }

    public static string? ResolveFromSections(
        string? cycleCode,
        IReadOnlyDictionary<string, string>? sectionsDerived,
        string? section,
        string? storedLevel) =>
        Resolve(
            cycleCode,
            !string.IsNullOrWhiteSpace(section)
                && sectionsDerived is not null
                && sectionsDerived.TryGetValue(section, out string? derived)
                    ? derived
                    : null,
            storedLevel,
            section);

    public static string? Canonicalize(string? value, string? cycleCode = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string normalized = NormalizeArabic(value);
        string compact = normalized.Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();

        for (int level = 1; level <= 3; level++)
        {
            string digit = level.ToString(CultureInfo.InvariantCulture);
            if (compact.StartsWith($"{digit}APIC", StringComparison.Ordinal)
                || compact.StartsWith($"{digit}AC", StringComparison.Ordinal))
            {
                return $"{level}AC";
            }
        }

        if (IsCollegial(cycleCode))
        {
            for (int level = 1; level <= 3; level++)
            {
                string digit = level.ToString(CultureInfo.InvariantCulture);
                if (compact == digit || compact.StartsWith($"{digit}AC", StringComparison.Ordinal)
                    || compact.StartsWith($"{digit}APIC", StringComparison.Ordinal))
                {
                    return $"{level}AC";
                }
            }
        }

        if (IsPrimary(cycleCode))
        {
            for (int level = 1; level <= 6; level++)
            {
                string digit = level.ToString(CultureInfo.InvariantCulture);
                if (compact == digit || compact.StartsWith($"{digit}AP", StringComparison.Ordinal))
                {
                    return $"{level}AP";
                }
            }
        }

        if (normalized.Contains("اعدادي", StringComparison.Ordinal))
        {
            return OrdinalLevel(normalized, ["الاولى", "الاول"], "1AC")
                ?? OrdinalLevel(normalized, ["الثانية", "الثاني"], "2AC")
                ?? OrdinalLevel(normalized, ["الثالثة", "الثالث"], "3AC");
        }

        if (normalized.Contains("ابتداي", StringComparison.Ordinal)
            || normalized.Contains("ابتدائي", StringComparison.Ordinal))
        {
            return OrdinalLevel(normalized, ["الاولى", "الاول"], "1AP")
                ?? OrdinalLevel(normalized, ["الثانية", "الثاني"], "2AP")
                ?? OrdinalLevel(normalized, ["الثالثة", "الثالث"], "3AP")
                ?? OrdinalLevel(normalized, ["الرابعة", "الرابع"], "4AP")
                ?? OrdinalLevel(normalized, ["الخامسة", "الخامس"], "5AP")
                ?? OrdinalLevel(normalized, ["السادسة", "السادس"], "6AP");
        }

        if (IsQualifiant(cycleCode) || compact.StartsWith("TC", StringComparison.Ordinal)
            || compact.StartsWith("1BAC", StringComparison.Ordinal)
            || compact.StartsWith("2BAC", StringComparison.Ordinal)
            || normalized.Contains("باكالوريا", StringComparison.Ordinal)
            || normalized.Contains("بكالوريا", StringComparison.Ordinal))
        {
            if (compact.StartsWith("TC", StringComparison.Ordinal)
                || normalized.Contains("الجذع المشترك", StringComparison.Ordinal))
            {
                return "TC";
            }

            if (compact.StartsWith("1BAC", StringComparison.Ordinal)
                || (ContainsBaccalaureate(normalized)
                    && normalized.Contains("الاولى", StringComparison.Ordinal)))
            {
                return "1BAC";
            }

            if (compact.StartsWith("2BAC", StringComparison.Ordinal)
                || (ContainsBaccalaureate(normalized)
                    && normalized.Contains("الثانية", StringComparison.Ordinal)))
            {
                return "2BAC";
            }
        }

        return null;
    }

    private static bool ContainsBaccalaureate(string value) =>
        value.Contains("باكالوريا", StringComparison.Ordinal)
        || value.Contains("بكالوريا", StringComparison.Ordinal)
        || value.Contains("باك", StringComparison.Ordinal);

    private static string? OrdinalLevel(string value, string[] words, string key)
    {
        foreach (string word in words)
        {
            if (value.Contains(word, StringComparison.Ordinal))
            {
                return key;
            }
        }

        return null;
    }

    private static bool IsPrimary(string? cycle) =>
        cycle is not null && (cycle == CycleCodes.Primary
            || cycle.Equals("primaire", StringComparison.OrdinalIgnoreCase)
            || cycle.Equals("primary", StringComparison.OrdinalIgnoreCase));

    private static bool IsCollegial(string? cycle) =>
        cycle is not null && (cycle == CycleCodes.Collegial
            || cycle.Equals("collegial", StringComparison.OrdinalIgnoreCase));

    private static bool IsQualifiant(string? cycle) =>
        cycle is not null && (cycle == CycleCodes.Qualifiant
            || cycle.Equals("qualifiant", StringComparison.OrdinalIgnoreCase));

    private static string NormalizeArabic(string value)
    {
        Span<char> buffer = stackalloc char[value.Length];
        int length = 0;
        bool previousSpace = false;
        foreach (char ch in value.Trim())
        {
            char normalized = ch switch
            {
                >= '\u0660' and <= '\u0669' => (char)('0' + (ch - '\u0660')),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (ch - '\u06F0')),
                'أ' or 'إ' or 'آ' => 'ا',
                '\u064B' or '\u064C' or '\u064D' or '\u064E'
                    or '\u064F' or '\u0650' or '\u0651' or '\u0652' => '\0',
                _ => ch,
            };
            if (normalized == '\0')
            {
                continue;
            }

            bool space = char.IsWhiteSpace(normalized) || normalized is '-' or '_';
            if (space)
            {
                if (length > 0 && !previousSpace)
                {
                    buffer[length++] = ' ';
                }

                previousSpace = true;
                continue;
            }

            buffer[length++] = normalized;
            previousSpace = false;
        }

        return new string(buffer[..length]).Trim();
    }
}
