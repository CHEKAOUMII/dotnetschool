// Step 0 (docs/database-lookups-analysis.md §5): the ONE canonical lookup normalizer.
// Converges NameResolver.NormalizeName, TeacherKeyResolver.NormalizeName, and
// ArabicText.Normalize into a single function used by writers, queries, and the
// audit harness. Timetable group-suffix stripping (SectionNameNormalizer) and
// teacher definite-article stripping stay as separate operations on top of this.
using System.Globalization;
using System.Text;

namespace Pencil2.Domain.Lookups;

/// <summary>
/// Canonical text normalizer for every lookup-bound value (person names, section
/// codes, subject names, level codes) from both feeds: Electron text and Attadbir
/// (<c>matiere</c>/<c>classe</c>/<c>prof</c>).
/// Lowercases, strips Arabic diacritics (U+0610-U+061A, U+064B-U+065F, U+0670)
/// and tatweel, folds alef variants (incl. wasla U+0671) to bare alef, taa
/// marbuta to heh, alef maqsura to yeh, folds Arabic-Indic digits to ASCII,
/// keeps Arabic + Latin + digits + whitespace, maps every other character to a
/// space, and collapses whitespace. Null-safe: null or empty yields empty.
/// </summary>
/// <remarks>
/// Normalizer versioning pattern (columns land in later steps): every persisted
/// normalized column gets a sibling integer version column stamped with
/// <see cref="Version"/> at write time (e.g. <c>alias_normalized TEXT</c> plus
/// <c>normalizer_version INTEGER</c>); readers recompute the normalized value
/// whenever the stored version differs from <see cref="Version"/>.
/// </remarks>
public static class LookupNormalizer
{
    /// <summary>
    /// Current normalizer version. Bump when <see cref="Normalize"/> changes
    /// behavior and recompute every stamped normalized column (see remarks).
    /// </summary>
    public const int Version = 1;

    /// <summary>
    /// Canonical normalization; null or empty input yields empty. Collapses whitespace
    /// to one space. Importer comparison keys use <c>ImportNormalizer.NormalizeKey</c>,
    /// which drops all whitespace by design; do not substitute one for the other.
    /// </summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        string lowered = value.ToLower(CultureInfo.InvariantCulture);
        StringBuilder kept = new(lowered.Length);
        foreach (char ch in lowered)
        {
            int code = ch;
            if ((code >= 0x0610 && code <= 0x061A) || (code >= 0x064B && code <= 0x065F) || code == 0x0670)
            {
                continue;
            }

            if (code == 0x0640)
            {
                continue;
            }

            int mapped = code;
            if (code == 0x0622 || code == 0x0623 || code == 0x0625 || code == 0x0671)
            {
                mapped = 0x0627;
            }
            else if (code == 0x0629)
            {
                mapped = 0x0647;
            }
            else if (code == 0x0649)
            {
                mapped = 0x064A;
            }
            else if (code >= 0x0660 && code <= 0x0669)
            {
                mapped = '0' + (code - 0x0660);
            }

            if ((mapped >= 0x0600 && mapped <= 0x06FF)
                || (mapped >= 'a' && mapped <= 'z')
                || (mapped >= '0' && mapped <= '9')
                || IsJsWhitespace(mapped))
            {
                kept.Append((char)mapped);
            }
            else
            {
                kept.Append(' ');
            }
        }

        return CollapseWhitespace(kept.ToString());
    }

    /// <summary>JS whitespace class, no unicode flag: ASCII blanks plus the listed Unicode spaces.</summary>
    public static bool IsJsWhitespace(int code)
    {
        if (code == 0x0009 || code == 0x000A || code == 0x000B || code == 0x000C || code == 0x000D || code == 0x0020)
        {
            return true;
        }

        if (code == 0x00A0 || code == 0x1680 || code == 0x2028 || code == 0x2029
            || code == 0x202F || code == 0x205F || code == 0x3000 || code == 0xFEFF)
        {
            return true;
        }

        return code >= 0x2000 && code <= 0x200A;
    }

    public static string CollapseWhitespace(string value)
    {
        StringBuilder collapsed = new(value.Length);
        bool pendingSpace = false;
        bool hasContent = false;
        foreach (char ch in value)
        {
            if (IsJsWhitespace(ch))
            {
                if (hasContent)
                {
                    pendingSpace = true;
                }

                continue;
            }

            if (pendingSpace)
            {
                collapsed.Append(' ');
                pendingSpace = false;
            }

            collapsed.Append(ch);
            hasContent = true;
        }

        return collapsed.ToString();
    }
}
