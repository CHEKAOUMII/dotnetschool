// Aliases engine: NameResolver port of Electron js/name-resolver.js.
// Steps 1-5 (exact, swapped, stripped, transliterated, fuzzy) are synchronous;
// step 6 (alias-table lookup) takes pre-loaded alias rows instead of calling
// window.api, so it stays pure and testable.
//
// NOTE: Arabic code points below use integer literals because the authoring
// path cannot emit backslash-u escapes. Ranges mirror the JS regexes:
// diacritics U+0610-U+061A and U+064B-U+065F, kept block U+0600-U+06FF.
using System.Text;
using System.Text.RegularExpressions;
using Pencil2.Application.Auth;
using Pencil2.Domain.Lookups;

namespace Pencil2.Application.Aliases;

/// <summary>Candidate record searched by the resolver.</summary>
public sealed record NameCandidate(int? Id, string Name);

/// <summary>Pre-normalized alias row: alias_normalized to canonical candidate id.</summary>
public sealed record NameAlias(string AliasNormalized, int CanonicalId);

/// <summary>One entry of a multi-candidate fuzzy verdict.</summary>
public sealed record FuzzyCandidateMatch(int? CandidateId, double Confidence, string Name);

/// <summary>
/// Verdict of <see cref="NameResolver.Resolve"/>. Multi-candidate fuzzy verdicts
/// carry <see cref="Candidates"/> with a null <see cref="CandidateId"/>; every
/// other multi-free verdict leaves <see cref="Candidates"/> null.
/// </summary>
public sealed record NameMatch(
    int? CandidateId,
    double Confidence,
    string MatchType,
    string? NormalizedName,
    bool NeedsReview,
    IReadOnlyList<FuzzyCandidateMatch>? Candidates);

/// <summary>Match-type verdicts, mirroring the JS string literals.</summary>
public static class NameMatchTypes
{
    public const string Exact = "exact";
    public const string Swapped = "swapped";
    public const string Stripped = "stripped";
    public const string Transliterated = "transliterated";
    public const string Fuzzy = "fuzzy";
    public const string Unmatched = "unmatched";
    public const string Alias = "alias";
}

public sealed class NameResolver
{
    private static readonly List<string> Titles = new()
    {
        "الأستاذ", "الأستاذة", "أستاذ", "أستاذة",
        "م", "د", "دكتور", "دكتورة",
        "mr", "mme", "mme.", "mr.", "pr", "pr.", "m.",
    };

    private static readonly List<string> NormalizedTitles = NormalizeTitles();

    private static readonly Dictionary<char, string> LatinSkeletonMap = new()
    {
        ['ا'] = "a", ['ب'] = "b", ['ت'] = "t", ['ث'] = "th", ['ج'] = "j",
        ['ح'] = "h", ['خ'] = "kh", ['د'] = "d", ['ذ'] = "dh", ['ر'] = "r",
        ['ز'] = "z", ['س'] = "s", ['ش'] = "sh", ['ص'] = "s", ['ض'] = "d",
        ['ط'] = "t", ['ظ'] = "z", ['ع'] = "", ['غ'] = "gh", ['ف'] = "f",
        ['ق'] = "q", ['ك'] = "k", ['ل'] = "l", ['م'] = "m", ['ن'] = "n",
        ['ه'] = "h", ['و'] = "w", ['ي'] = "y",
    };

    private readonly List<NameCandidate> _candidates;
    private readonly List<(NameCandidate Candidate, string Normalized)> _normalized;

    public NameResolver(IEnumerable<NameCandidate>? candidates)
    {
        List<NameCandidate> kept = new();
        if (candidates is not null)
        {
            foreach (NameCandidate candidate in candidates)
            {
                if (candidate is not null && candidate.Name.Length > 0)
                {
                    kept.Add(candidate);
                }
            }
        }

        _candidates = kept;
        List<(NameCandidate Candidate, string Normalized)> normalized = new(kept.Count);
        foreach (NameCandidate candidate in kept)
        {
            normalized.Add((candidate, NormalizeName(candidate.Name)));
        }

        _normalized = normalized;
    }

    /// <summary>
    /// Canonical lookup normalization; delegates to
    /// <see cref="LookupNormalizer.Normalize"/> (step 0 convergence).
    /// </summary>
    public static string NormalizeName(string? value) => LookupNormalizer.Normalize(value);

    /// <summary>
    /// Remove honorific titles as standalone tokens. The input is always an
    /// already-normalized string, so the only possible whitespace is U+0020 and
    /// an explicit space class matches the JS whitespace class exactly here.
    /// </summary>
    public static string StripTitles(string normalized)
    {
        string result = normalized;
        foreach (string title in NormalizedTitles)
        {
            if (title.Length == 0)
            {
                continue;
            }

            string pattern = "(^| )" + Regex.Escape(title) + "( |$)";
            result = Regex.Replace(result, pattern, " ");
        }

        return CollapseWhitespace(result);
    }

    /// <summary>Classic full-matrix Levenshtein distance over UTF-16 code units.</summary>
    public static int LevenshteinDistance(string a, string b)
    {
        int lengthA = a.Length;
        int lengthB = b.Length;
        int[,] table = new int[lengthA + 1, lengthB + 1];
        for (int i = 0; i <= lengthA; i++)
        {
            table[i, 0] = i;
        }

        for (int j = 0; j <= lengthB; j++)
        {
            table[0, j] = j;
        }

        for (int i = 1; i <= lengthA; i++)
        {
            for (int j = 1; j <= lengthB; j++)
            {
                table[i, j] = a[i - 1] == b[j - 1]
                    ? table[i - 1, j - 1]
                    : 1 + Math.Min(Math.Min(table[i - 1, j], table[i, j - 1]), table[i - 1, j - 1]);
            }
        }

        return table[lengthA, lengthB];
    }

    /// <summary>Similarity in [0,1]: 1 minus normalized Levenshtein distance.</summary>
    public static double Similarity(string a, string b)
    {
        if (a.Length == 0 && b.Length == 0)
        {
            return 1.0;
        }

        if (a.Length == 0 || b.Length == 0)
        {
            return 0.0;
        }

        int distance = LevenshteinDistance(a, b);
        return 1.0 - (double)distance / (double)Math.Max(a.Length, b.Length);
    }

    /// <summary>Arabic-to-Latin phonetic skeleton for transliteration comparison.</summary>
    public static string LatinSkeleton(string normalized)
    {
        StringBuilder skeleton = new(normalized.Length);
        foreach (char ch in normalized)
        {
            if (LatinSkeletonMap.TryGetValue(ch, out string? mapped))
            {
                skeleton.Append(mapped);
            }
            else
            {
                skeleton.Append(ch);
            }
        }

        return CollapseWhitespace(skeleton.ToString());
    }

    /// <summary>
    /// Synchronous resolution: steps 1-5 only (no alias table). Fuzzy matches
    /// never auto-apply by default (analysis §4): pass
    /// <paramref name="allowFuzzy"/> to opt in per caller — opt-in callers
    /// treat fuzzy verdicts as suggestions, never as auto-applied matches.
    /// </summary>
    [ReadOnlyOperation]
    public NameMatch Resolve(string? rawName, bool allowFuzzy = false)
    {
        if (string.IsNullOrEmpty(rawName))
        {
            return new NameMatch(null, 0.0, NameMatchTypes.Unmatched, null, true, null);
        }

        string norm = NormalizeName(rawName);

        foreach ((NameCandidate candidate, string normalized) in _normalized)
        {
            if (string.Equals(normalized, norm, StringComparison.Ordinal))
            {
                return new NameMatch(candidate.Id, 1.0, NameMatchTypes.Exact, candidate.Name, false, null);
            }
        }

        string[] parts = norm.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2)
        {
            string swapped = string.Concat(parts[1], " ", parts[0]);
            foreach ((NameCandidate candidate, string normalized) in _normalized)
            {
                if (string.Equals(normalized, swapped, StringComparison.Ordinal))
                {
                    return new NameMatch(candidate.Id, 0.97, NameMatchTypes.Swapped, candidate.Name, false, null);
                }
            }
        }

        string stripped = StripTitles(norm);
        if (stripped.Length > 0 && !string.Equals(stripped, norm, StringComparison.Ordinal))
        {
            NameResolver inner = new(_candidates);
            NameMatch innerMatch = inner.Resolve(stripped, allowFuzzy);
            if (string.Equals(innerMatch.MatchType, NameMatchTypes.Exact, StringComparison.Ordinal)
                || string.Equals(innerMatch.MatchType, NameMatchTypes.Swapped, StringComparison.Ordinal))
            {
                return innerMatch with
                {
                    Confidence = Math.Min(innerMatch.Confidence, 0.93),
                    MatchType = NameMatchTypes.Stripped,
                };
            }
        }

        string inputSkeleton = LatinSkeleton(norm);
        foreach ((NameCandidate candidate, string normalized) in _normalized)
        {
            string candidateSkeleton = LatinSkeleton(normalized);
            if (inputSkeleton.Length > 0
                && candidateSkeleton.Length > 0
                && Similarity(inputSkeleton, candidateSkeleton) >= 0.88)
            {
                return new NameMatch(candidate.Id, 0.88, NameMatchTypes.Transliterated, candidate.Name, false, null);
            }
        }

        if (allowFuzzy)
        {
            List<(NameCandidate Candidate, double Score)> scored = new();
            foreach ((NameCandidate candidate, string normalized) in _normalized)
            {
                double score = Similarity(norm, normalized);
                if (score >= 0.85)
                {
                    scored.Add((candidate, score));
                }
            }

            List<(NameCandidate Candidate, double Score)> ordered = scored.OrderByDescending(e => e.Score).ToList();
            if (ordered.Count == 1)
            {
                return new NameMatch(
                    ordered[0].Candidate.Id,
                    ordered[0].Score,
                    NameMatchTypes.Fuzzy,
                    ordered[0].Candidate.Name,
                    false,
                    null);
            }

            if (ordered.Count > 1)
            {
                List<FuzzyCandidateMatch> fuzzy = new(ordered.Count);
                foreach ((NameCandidate candidate, double score) in ordered)
                {
                    fuzzy.Add(new FuzzyCandidateMatch(candidate.Id, score, candidate.Name));
                }

                return new NameMatch(null, 0.0, NameMatchTypes.Fuzzy, null, true, fuzzy);
            }
        }

        return new NameMatch(null, 0.0, NameMatchTypes.Unmatched, null, true, null);
    }

    /// <summary>
    /// Step 6: alias-table lookup over caller-supplied rows, falling back to
    /// <see cref="Resolve"/>. The JS original fetches the rows from the DB.
    /// <paramref name="allowFuzzy"/> is forwarded to the <see cref="Resolve"/>
    /// fallback (default off, per analysis §4).
    /// </summary>
    [ReadOnlyOperation]
    public NameMatch ResolveWithAliases(string? rawName, IEnumerable<NameAlias>? aliases, bool allowFuzzy = false)
    {
        if (aliases is not null)
        {
            string normInput = NormalizeName(rawName);
            foreach (NameAlias alias in aliases)
            {
                if (alias is null)
                {
                    continue;
                }

                if (string.Equals(alias.AliasNormalized, normInput, StringComparison.Ordinal))
                {
                    string displayName = rawName ?? string.Empty;
                    foreach (NameCandidate candidate in _candidates)
                    {
                        if (candidate is not null && candidate.Id == alias.CanonicalId)
                        {
                            displayName = candidate.Name.Length == 0 ? displayName : candidate.Name;
                            break;
                        }
                    }

                    return new NameMatch(alias.CanonicalId, 1.0, NameMatchTypes.Alias, displayName, false, null);
                }
            }
        }

        return Resolve(rawName, allowFuzzy);
    }

    private static List<string> NormalizeTitles()
    {
        List<string> normalized = new(Titles.Count);
        foreach (string title in Titles)
        {
            normalized.Add(NormalizeName(title));
        }

        return normalized;
    }

    /// <summary>JS whitespace class, no unicode flag: ASCII blanks plus the listed Unicode spaces.</summary>
    private static bool IsJsWhitespace(int code) => LookupNormalizer.IsJsWhitespace(code);

    private static string CollapseWhitespace(string value) => LookupNormalizer.CollapseWhitespace(value);
}
