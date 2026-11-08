using System.Globalization;
using System.Text;
using Pencil2.Application.ImportCenter;

namespace Pencil2.Application.ImportCenter.Fet;

/// <summary>
/// Arabic-aware phonetic and token similarity for suggestion ranking.
/// Suggestions never become automatic matches (fail-closed principle).
/// </summary>
public static class ArabicNameSimilarity
{
    private const double PrefixScale = 0.1;
    private const int MaxPrefixLength = 4;

    /// <summary>
    /// Computes similarity score between two names or subject titles in [0.0, 1.0].
    /// Alias for <see cref="Compute(string?, string?)"/>.
    /// </summary>
    public static double Score(string? a, string? b) => Compute(a, b);

    /// <summary>
    /// Computes similarity score in [0.0, 1.0] between two names or subject titles.
    /// Returns the maximum of full-text Jaro-Winkler and token-set similarity.
    /// </summary>
    public static double Compute(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) && string.IsNullOrWhiteSpace(b))
        {
            return 1.0;
        }

        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
        {
            return 0.0;
        }

        string normA = Normalize(a);
        string normB = Normalize(b);

        if (normA.Length == 0 && normB.Length == 0)
        {
            return 1.0;
        }

        if (normA.Length == 0 || normB.Length == 0)
        {
            return 0.0;
        }

        if (string.Equals(normA, normB, StringComparison.Ordinal))
        {
            return 1.0;
        }

        double fullJaroWinkler = JaroWinkler(normA, normB);
        double tokenSetScore = ComputeTokenSetSimilarity(normA, normB);

        return Math.Max(fullJaroWinkler, tokenSetScore);
    }

    /// <summary>
    /// Normalizes text for comparison:
    /// - Arabic/Indic digits converted to Latin
    /// - Strips diacritics (tashkeel), tatweel, and Latin accents
    /// - Unifies hamzas: أ إ آ ٱ -> ا, ؤ -> و, ئ -> ي
    /// - ة -> ه, ى -> ي
    /// - Strips digits, symbols, and punctuation
    /// - Collapses whitespace and strips leading «ال» from tokens
    /// </summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string latinDigits = ImportNormalizer.ToLatinDigits(value);
        string decomposed = latinDigits.Normalize(NormalizationForm.FormD);

        StringBuilder sb = new(decomposed.Length);
        foreach (char ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            int code = ch;
            if (code == 0x0640) // tatweel
            {
                continue;
            }

            // Letter unification
            char mapped = code switch
            {
                0x0622 or 0x0623 or 0x0625 or 0x0671 => 'ا', // أ إ آ ٱ -> ا
                0x0624 => 'و',                               // ؤ -> و
                0x0626 or 0x0649 => 'ي',                     // ئ ى -> ي
                0x0629 => 'ه',                               // ة -> ه
                _ => ch,
            };

            // Keep Arabic letters, Latin letters (lowercased), or space
            char lower = char.ToLowerInvariant(mapped);
            if ((lower >= '؀' && lower <= 'ۿ') || (lower >= 'a' && lower <= 'z'))
            {
                sb.Append(lower);
            }
            else
            {
                sb.Append(' ');
            }
        }

        string[] rawTokens = sb.ToString()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

        List<string> processed = new(rawTokens.Length);
        foreach (string token in rawTokens)
        {
            string t = token;
            // Strip leading "ال" (0x0627, 0x0644) when length > 2
            if (t.Length > 2 && t.StartsWith("ال", StringComparison.Ordinal))
            {
                t = t.Substring(2);
            }

            if (t.Length > 0)
            {
                processed.Add(t);
            }
        }

        return string.Join(" ", processed);
    }

    /// <summary>
    /// Computes Token-Set similarity: order-independent matching.
    /// Handles reversed token orders (e.g., "دمسيري أحمد" vs "أحمد دمسيري").
    /// </summary>
    private static double ComputeTokenSetSimilarity(string normA, string normB)
    {
        string[] tokensA = normA.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] tokensB = normB.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (tokensA.Length == 0 || tokensB.Length == 0)
        {
            return 0.0;
        }

        // Sorted tokens comparison (handles swapped first and last names)
        string sortedA = string.Join(" ", tokensA.OrderBy(t => t, StringComparer.Ordinal));
        string sortedB = string.Join(" ", tokensB.OrderBy(t => t, StringComparer.Ordinal));

        if (string.Equals(sortedA, sortedB, StringComparison.Ordinal))
        {
            return 1.0;
        }

        return JaroWinkler(sortedA, sortedB);
    }

    /// <summary>
    /// Jaro-Winkler string distance algorithm.
    /// </summary>
    public static double JaroWinkler(string s1, string s2)
    {
        if (string.Equals(s1, s2, StringComparison.Ordinal))
        {
            return 1.0;
        }

        if (s1.Length == 0 || s2.Length == 0)
        {
            return 0.0;
        }

        int maxDist = (Math.Max(s1.Length, s2.Length) / 2) - 1;
        if (maxDist < 0)
        {
            maxDist = 0;
        }

        bool[] matched1 = new bool[s1.Length];
        bool[] matched2 = new bool[s2.Length];
        int matches = 0;

        for (int i = 0; i < s1.Length; i++)
        {
            int start = Math.Max(0, i - maxDist);
            int end = Math.Min(i + maxDist + 1, s2.Length);

            for (int j = start; j < end; j++)
            {
                if (matched2[j] || s1[i] != s2[j])
                {
                    continue;
                }

                matched1[i] = true;
                matched2[j] = true;
                matches++;
                break;
            }
        }

        if (matches == 0)
        {
            return 0.0;
        }

        // Count transpositions
        int transpositions = 0;
        int k = 0;
        for (int i = 0; i < s1.Length; i++)
        {
            if (!matched1[i])
            {
                continue;
            }

            while (!matched2[k])
            {
                k++;
            }

            if (s1[i] != s2[k])
            {
                transpositions++;
            }

            k++;
        }

        double jaro = ((matches / (double)s1.Length) +
                       (matches / (double)s2.Length) +
                       ((matches - (transpositions / 2.0)) / matches)) / 3.0;

        // Common prefix length up to MaxPrefixLength
        int prefix = 0;
        int maxPrefix = Math.Min(MaxPrefixLength, Math.Min(s1.Length, s2.Length));
        for (int i = 0; i < maxPrefix; i++)
        {
            if (s1[i] == s2[i])
            {
                prefix++;
            }
            else
            {
                break;
            }
        }

        double jaroWinkler = jaro + (prefix * PrefixScale * (1.0 - jaro));
        return Math.Clamp(jaroWinkler, 0.0, 1.0);
    }
}
