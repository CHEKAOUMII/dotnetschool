using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;

namespace Pencil2.UI.Text;

public readonly record struct MatchRange(int Start, int Length);

public enum MatchKind
{
    None,
    ExactIdentifier,
    IdentifierPrefix,
    IdentifierWordStart,
    IdentifierSubstring,
    IdentifierSubsequence,
    Exact,
    WordStart,
    Substring,
    Subsequence,
}

public sealed record ArabicTextMatch(
    string Text,
    string? SecondaryText,
    string? Identifier,
    int Score,
    MatchKind Kind,
    IReadOnlyList<MatchRange> MatchRanges,
    string? MatchedField = null,
    string? MatchedText = null)
{
    public string Label => Text;
    public string? LabelAr => Text;
    public string? LabelFr => SecondaryText;
    public string? Code => Identifier;
}

public sealed record RankedMatch<T>(
    T Item,
    int Score,
    MatchKind Kind,
    IReadOnlyList<MatchRange> MatchRanges,
    string MatchedField,
    string MatchedText);

public static class ArabicTextMatcher
{
    private static readonly char[] ArabicMarks =
    [
        '\u064B', '\u064C', '\u064D', '\u064E', '\u064F',
        '\u0650', '\u0651', '\u0652', '\u0653', '\u0654',
        '\u0655', '\u0656', '\u0657', '\u0658', '\u0659',
        '\u065A', '\u065B', '\u065C', '\u065D', '\u065E',
        '\u065F', '\u0670',
        '\u06D6', '\u06D7', '\u06D8', '\u06D9', '\u06DA',
        '\u06DB', '\u06DC', '\u06DD', '\u06DE', '\u06DF',
        '\u06E0', '\u06E1', '\u06E2', '\u06E3', '\u06E4',
        '\u06E5', '\u06E6', '\u06E7', '\u06E8', '\u06E9',
        '\u06EA', '\u06EB', '\u06EC', '\u06ED',
    ];

    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return NormalizeWithMap(text).Text;
    }

    public static bool IsMatch(string? query, params string?[] fields)
    {
        if (fields is null)
        {
            return false;
        }

        string normalizedQuery = Normalize(query);
        if (normalizedQuery.Length == 0)
        {
            return true;
        }

        foreach (string? field in fields)
        {
            if (!string.IsNullOrWhiteSpace(field)
                && EvaluateField(normalizedQuery, field, isIdentifier: false).Kind != MatchKind.None)
            {
                return true;
            }
        }

        return false;
    }

    public static int Score(
        string? query,
        string? primaryLabel,
        string? secondaryLabel = null,
        string? identifier = null) =>
        Rank(query, primaryLabel, secondaryLabel, identifier).Score;

    public static ArabicTextMatch Rank(
        string? query,
        string? primaryLabel,
        string? secondaryLabel = null,
        string? identifier = null)
    {
        string primary = primaryLabel?.Trim() ?? string.Empty;
        string secondary = secondaryLabel?.Trim() ?? string.Empty;
        string code = identifier?.Trim() ?? string.Empty;
        string normalizedQuery = Normalize(query);

        if (normalizedQuery.Length == 0)
        {
            return new ArabicTextMatch(
                primary,
                secondary.Length == 0 ? null : secondary,
                code.Length == 0 ? null : code,
                0,
                MatchKind.None,
                Array.Empty<MatchRange>());
        }

        FieldMatch? best = RankFields(normalizedQuery, primary, secondary, code);

        if (best is null)
        {
            return new ArabicTextMatch(
                primary,
                secondary.Length == 0 ? null : secondary,
                code.Length == 0 ? null : code,
                0,
                MatchKind.None,
                Array.Empty<MatchRange>());
        }

        return new ArabicTextMatch(
            primary,
            secondary.Length == 0 ? null : secondary,
            code.Length == 0 ? null : code,
            best.Score,
            best.Kind,
            best.Ranges,
            best.Field,
            best.Text);
    }

    public static IReadOnlyList<string> Rank(
        IEnumerable<string> candidates,
        string? query)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        IReadOnlyList<RankedMatch<string>> ranked = RankCandidates(
            candidates,
            query,
            candidate => candidate,
            candidate => null,
            candidate => candidate);

        return ranked.Select(match => match.Item).ToArray();
    }

    public static IReadOnlyList<RankedMatch<T>> Rank<T>(
        IEnumerable<T> candidates,
        string? query,
        Func<T, string?> primaryLabel,
        Func<T, string?>? secondaryLabel = null,
        Func<T, string?>? identifier = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(primaryLabel);
        return RankCandidates(candidates, query, primaryLabel, secondaryLabel, identifier);
    }

    public static IReadOnlyList<RankedMatch<T>> RankCandidates<T>(
        IEnumerable<T> candidates,
        string? query,
        Func<T, string?> primaryLabel,
        Func<T, string?>? secondaryLabel = null,
        Func<T, string?>? identifier = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(primaryLabel);

        string normalizedQuery = Normalize(query);
        List<(RankedMatch<T> Match, int Index)> ranked = [];
        int index = 0;

        foreach (T candidate in candidates)
        {
            string primary = primaryLabel(candidate)?.Trim() ?? string.Empty;
            string secondary = secondaryLabel?.Invoke(candidate)?.Trim() ?? string.Empty;
            string code = identifier?.Invoke(candidate)?.Trim() ?? string.Empty;

            if (normalizedQuery.Length == 0)
            {
                ranked.Add((
                    new RankedMatch<T>(
                        candidate,
                        0,
                        MatchKind.None,
                        Array.Empty<MatchRange>(),
                        string.Empty,
                        primary),
                    index++));
                continue;
            }

            FieldMatch? best = RankFields(normalizedQuery, primary, secondary, code);

            if (best is not null)
            {
                ranked.Add((
                    new RankedMatch<T>(
                        candidate,
                        best.Score,
                        best.Kind,
                        best.Ranges,
                        best.Field,
                        best.Text),
                    index));
            }

            index++;
        }

        return ranked
            .OrderByDescending(entry => entry.Match.Score)
            .ThenBy(entry => entry.Index)
            .Select(entry => entry.Match)
            .ToArray();
    }

    public static IReadOnlyList<MatchRange> FindMatchRanges(string? query, string? text)
    {
        if (string.IsNullOrWhiteSpace(query) || string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<MatchRange>();
        }

        string normalizedQuery = Normalize(query);
        if (normalizedQuery.Length == 0)
        {
            return Array.Empty<MatchRange>();
        }

        return EvaluateField(normalizedQuery, text, isIdentifier: false).Ranges;
    }

    private sealed record FieldMatch(
        int Score,
        MatchKind Kind,
        IReadOnlyList<MatchRange> Ranges,
        string Field,
        string Text);

    private static FieldMatch? RankFields(
        string normalizedQuery,
        string primary,
        string secondary,
        string identifier)
    {
        FieldMatch? best = null;
        if (identifier.Length > 0)
        {
            best = ChooseBetter(
                best,
                EvaluateField(normalizedQuery, identifier, isIdentifier: true),
                "identifier",
                identifier);
        }

        if (primary.Length > 0)
        {
            best = ChooseBetter(
                best,
                EvaluateField(normalizedQuery, primary, isIdentifier: false),
                "primary",
                primary);
        }

        if (secondary.Length > 0)
        {
            best = ChooseBetter(
                best,
                EvaluateField(normalizedQuery, secondary, isIdentifier: false),
                "secondary",
                secondary);
        }

        return best;
    }

    private static FieldMatch EvaluateField(
        string normalizedQuery,
        string originalText,
        bool isIdentifier)
    {
        (string Normalized, int[] Map) field = NormalizeWithMap(originalText);
        string normalizedText = field.Normalized;
        if (normalizedText.Length == 0)
        {
            return new FieldMatch(0, MatchKind.None, Array.Empty<MatchRange>(), isIdentifier ? "identifier" : "field", originalText);
        }

        if (normalizedText == normalizedQuery)
        {
            return new FieldMatch(
                isIdentifier ? 12000 : 9000,
                isIdentifier ? MatchKind.ExactIdentifier : MatchKind.Exact,
                MapRanges(field.Map, 0, normalizedText.Length),
                isIdentifier ? "identifier" : "field",
                originalText);
        }

        if (normalizedText.StartsWith(normalizedQuery, StringComparison.Ordinal))
        {
            return new FieldMatch(
                isIdentifier ? 11000 : 8000,
                isIdentifier ? MatchKind.IdentifierPrefix : MatchKind.WordStart,
                MapRanges(field.Map, 0, normalizedQuery.Length),
                isIdentifier ? "identifier" : "field",
                originalText);
        }

        int wordStart = FindWordStart(normalizedText, normalizedQuery);
        if (wordStart >= 0)
        {
            return new FieldMatch(
                isIdentifier ? 10500 : 8000,
                isIdentifier ? MatchKind.IdentifierWordStart : MatchKind.WordStart,
                MapRanges(field.Map, wordStart, normalizedQuery.Length),
                isIdentifier ? "identifier" : "field",
                originalText);
        }

        int substring = normalizedText.IndexOf(normalizedQuery, StringComparison.Ordinal);
        if (substring >= 0)
        {
            return new FieldMatch(
                isIdentifier ? 10000 : 7000,
                isIdentifier ? MatchKind.IdentifierSubstring : MatchKind.Substring,
                MapRanges(field.Map, substring, normalizedQuery.Length),
                isIdentifier ? "identifier" : "field",
                originalText);
        }

        IReadOnlyList<int> subsequence = FindSubsequence(normalizedText, normalizedQuery);
        if (subsequence.Count > 0)
        {
            IReadOnlyList<MatchRange> ranges = MapSubsequence(field.Map, subsequence);
            return new FieldMatch(
                isIdentifier ? 9000 : 6000,
                isIdentifier ? MatchKind.IdentifierSubsequence : MatchKind.Subsequence,
                ranges,
                isIdentifier ? "identifier" : "field",
                originalText);
        }

        return new FieldMatch(0, MatchKind.None, Array.Empty<MatchRange>(), isIdentifier ? "identifier" : "field", originalText);
    }

    private static FieldMatch? ChooseBetter(
        FieldMatch? current,
        FieldMatch candidate,
        string field,
        string text)
    {
        if (candidate.Kind == MatchKind.None)
        {
            return current;
        }

        if (current is null || candidate.Score > current.Score)
        {
            return candidate with { Field = field, Text = text };
        }

        if (candidate.Score == current.Score)
        {
            if (field == "identifier")
            {
                return candidate with { Field = field, Text = text };
            }

            if (field == "primary" && current.Field == "secondary")
            {
                return candidate with { Field = field, Text = text };
            }
        }

        return current;
    }

    private static int FindWordStart(string normalizedText, string normalizedQuery)
    {
        int start = 0;
        while (start <= normalizedText.Length - normalizedQuery.Length)
        {
            if (normalizedText.AsSpan(start).StartsWith(normalizedQuery, StringComparison.Ordinal)
                && (start == 0 || IsWordBoundary(normalizedText[start - 1])))
            {
                return start;
            }

            start++;
        }

        return -1;
    }

    private static bool IsWordBoundary(char c) =>
        char.IsWhiteSpace(c) ||
        c is '-' or '_' or '/' or '\\' or '.' or ',' or ':' or ';' or '(' or '[' or '{';

    private static IReadOnlyList<int> FindSubsequence(string normalizedText, string normalizedQuery)
    {
        List<int> positions = new(normalizedQuery.Length);
        int searchFrom = 0;
        foreach (char c in normalizedQuery)
        {
            int found = normalizedText.IndexOf(c, searchFrom);
            if (found < 0)
            {
                return Array.Empty<int>();
            }

            positions.Add(found);
            searchFrom = found + 1;
        }

        return positions;
    }

    private static (string Text, int[] Map) NormalizeWithMap(string text)
    {
        StringBuilder output = new(text.Length);
        List<int> map = new(text.Length);
        bool pendingSpace = false;

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsSurrogate(c))
            {
                continue;
            }

            if (c == '\u0640' || Array.IndexOf(ArabicMarks, c) >= 0)
            {
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (output.Length > 0)
                {
                    pendingSpace = true;
                }

                continue;
            }

            if (pendingSpace)
            {
                output.Append(' ');
                map.Add(i - 1);
                pendingSpace = false;
            }

            if (TryExpandLigature(c, out string? ligature) && ligature is not null)
            {
                foreach (char expanded in ligature)
                {
                    char normalized = NormalizeBase(expanded);
                    if (normalized == '\0')
                    {
                        continue;
                    }

                    output.Append(normalized);
                    map.Add(i);
                }

                continue;
            }

            string decomposed = c.ToString().Normalize(NormalizationForm.FormD);
            bool appended = false;
            foreach (char part in decomposed)
            {
                UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(part);
                if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark)
                {
                    continue;
                }

                char normalized = NormalizeBase(part);
                if (normalized == '\0')
                {
                    continue;
                }

                output.Append(normalized);
                map.Add(i);
                appended = true;
            }

            if (!appended)
            {
                char normalized = NormalizeBase(c);
                if (normalized != '\0')
                {
                    output.Append(normalized);
                    map.Add(i);
                }
            }
        }

        while (output.Length > 0 && output[output.Length - 1] == ' ')
        {
            output.Length--;
            map.RemoveAt(map.Count - 1);
        }

        return (output.ToString(), map.ToArray());
    }

    private static bool TryExpandLigature(char c, out string? ligature)
    {
        ligature = c switch
        {
            'æ' or 'Æ' => "ae",
            'œ' or 'Œ' => "oe",
            'ß' => "ss",
            'ø' or 'Ø' => "o",
            'ð' or 'Ð' => "d",
            'ł' or 'Ł' => "l",
            'đ' or 'Đ' => "d",
            _ => null,
        };
        return ligature is not null;
    }

    private static char NormalizeBase(char c) =>
        c switch
        {
            '\u0623' or '\u0625' or '\u0622' or '\u0671' or
            '\u0672' or '\u0673' or '\u0675' or '\u0678' => 'ا',
            '\u0624' => 'و',
            '\u0626' => 'ي',
            '\u0629' or '\u06C0' or '\u06C2' or '\u06C3' => 'ه',
            '\u0649' or '\u06CC' => 'ي',
            '\u0640' => '\0',
            >= '\u0660' and <= '\u0669' => (char)('0' + c - '\u0660'),
            >= '\u06F0' and <= '\u06F9' => (char)('0' + c - '\u06F0'),
            _ => char.ToLowerInvariant(c),
        };

    private static IReadOnlyList<MatchRange> MapRanges(int[] map, int start, int length)
    {
        if (map.Length == 0 || start < 0 || length <= 0)
        {
            return Array.Empty<MatchRange>();
        }

        int normalizedEnd = Math.Min(map.Length, start + length);
        if (start >= normalizedEnd)
        {
            return Array.Empty<MatchRange>();
        }

        List<int> positions = new(length);
        for (int i = start; i < normalizedEnd; i++)
        {
            positions.Add(map[i]);
        }

        return MergePositions(positions);
    }

    private static IReadOnlyList<MatchRange> MapSubsequence(int[] map, IReadOnlyList<int> normalizedPositions)
    {
        if (map.Length == 0 || normalizedPositions.Count == 0)
        {
            return Array.Empty<MatchRange>();
        }

        List<int> positions = new(normalizedPositions.Count);
        foreach (int position in normalizedPositions)
        {
            if (position >= 0 && position < map.Length)
            {
                positions.Add(map[position]);
            }
        }

        return MergePositions(positions);
    }

    private static IReadOnlyList<MatchRange> MergePositions(List<int> positions)
    {
        if (positions.Count == 0)
        {
            return Array.Empty<MatchRange>();
        }

        List<MatchRange> ranges = [];
        int rangeStart = positions[0];
        int previous = rangeStart;

        foreach (int position in positions.Skip(1))
        {
            if (position <= previous + 1)
            {
                previous = position;
                continue;
            }

            ranges.Add(new MatchRange(rangeStart, previous - rangeStart + 1));
            rangeStart = position;
            previous = position;
        }

        ranges.Add(new MatchRange(rangeStart, previous - rangeStart + 1));
        return ranges;
    }
}
