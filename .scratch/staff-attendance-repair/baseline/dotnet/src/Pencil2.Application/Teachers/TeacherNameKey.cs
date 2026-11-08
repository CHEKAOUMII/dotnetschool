using System.Text.RegularExpressions;
using Pencil2.Application.ImportCenter;

namespace Pencil2.Application.Teachers;

/// <summary>Stable, order-independent identity keys for teacher names.</summary>
public static class TeacherNameKey
{
    private static readonly string[] Titles =
    [
        "الأستاذ", "الأستاذة", "أستاذ", "أستاذة",
        "م", "د", "دكتور", "دكتورة",
        "mr", "mme", "pr", "m",
    ];

    private static readonly Regex TokenSeparators = new(
        @"[^a-z0-9\u0600-\u06FF]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> NormalizedTitles = Titles
        .SelectMany(TokenizeName)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Removes standalone honorific tokens at the beginning of a name and returns
    /// the remaining folded tokens separated by spaces.
    /// </summary>
    public static string StripTitlePrefix(string? name)
    {
        string[] tokens = TokenizeName(name).ToArray();
        int firstNameToken = 0;
        while (firstNameToken < tokens.Length && NormalizedTitles.Contains(tokens[firstNameToken]))
        {
            firstNameToken++;
        }

        return string.Join(' ', tokens.Skip(firstNameToken));
    }

    /// <summary>Splits folded name text into Arabic or ASCII alphanumeric tokens.</summary>
    public static IReadOnlyList<string> TokenizeName(string? name)
    {
        string folded = ImportNormalizer.FoldArabic(name).ToLowerInvariant();
        return TokenSeparators.Split(folded)
            .Where(token => token.Length > 0)
            .ToArray();
    }

    /// <summary>True when the token is a known standalone title prefix.</summary>
    public static bool IsTitleToken(string? token)
    {
        string[] tokens = TokenizeName(token).ToArray();
        return tokens.Length == 1 && NormalizedTitles.Contains(tokens[0]);
    }

    /// <summary>
    /// Builds exact-comparison variants: the canonical sorted key, the written
    /// token order, and its reverse. No tokens are concatenated or guessed.
    /// </summary>
    public static IReadOnlyList<string> BuildNameVariants(string? name)
    {
        string[] tokens = TokenizeName(StripTitlePrefix(name)).ToArray();
        if (tokens.Length == 0)
        {
            return [];
        }

        var variants = new List<string>(3)
        {
            NormalizeIdentityKey(string.Join(' ', tokens)),
            string.Join(' ', tokens),
            string.Join(' ', tokens.Reverse()),
        };
        return variants.Distinct(StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Folds Arabic spelling and compares the remaining tokens in ordinally
    /// sorted order, so reversed first/last names share a key.
    /// </summary>
    public static string NormalizeIdentityKey(string? name)
    {
        string[] tokens = TokenizeName(StripTitlePrefix(name)).ToArray();
        Array.Sort(tokens, StringComparer.Ordinal);
        return string.Join(' ', tokens);
    }
}
