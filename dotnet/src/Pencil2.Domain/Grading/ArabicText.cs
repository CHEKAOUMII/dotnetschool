// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Normalization mirrors _normalizeArabic in js/cc-rules.js.
using System.Text;

namespace Pencil2.Domain.Grading;

/// <summary>Arabic text normalization for subject-name comparison.</summary>
public static class ArabicText
{
    /// <summary>
    /// Strips diacritics, normalizes alef/hamza/taa/kashida, collapses whitespace.
    /// </summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Trim().Length);
        foreach (char ch in value.Trim())
        {
            if (ch is >= 'ً' and <= 'ٟ' or 'ٰ')
            {
                continue; // tashkeel + superscript alef
            }

            builder.Append(ch switch
            {
                'آ' or 'أ' or 'إ' or 'ٱ' => 'ا',
                'ة' => 'ه',
                'ى' => 'ي',
                'ـ' => '\0',
                _ => ch,
            });
        }

        string collapsed = builder.ToString().Replace("\0", string.Empty);
        return string.Join(" ", collapsed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public static string NormalizeKey(string? value) => Normalize(value).ToLowerInvariant();
}
