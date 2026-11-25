using Pencil2.Application.Grading;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;

namespace Pencil2.Application.ImportCenter.Fet;

/// <summary>
/// Resolution result for a raw FET subject string.
/// </summary>
public sealed record FetSubjectResolution(
    string? SubjectCode,
    string MatchStatus,
    string? SuggestedCode = null,
    string? Method = null)
{
    /// <summary>
    /// True when the subject is matched deterministically (catalog, alias, or manual).
    /// Suggestions never count as matched.
    /// </summary>
    public bool IsMatched => SubjectCode is not null
        && MatchStatus is "catalog" or "alias" or "manual";
}

/// <summary>
/// Deterministic FET subject matching. Pure function; suggestions never become automatic matches.
/// </summary>
public static class FetSubjectResolver
{
    private const double SuggestionThreshold = 0.6;

    private static readonly Dictionary<string, string> ShorthandSuggestions = new(StringComparer.Ordinal)
    {
        ["علوم"] = "EARTH_SCIENCES",
        ["العلوم"] = "EARTH_SCIENCES",
        ["علوم الحياه والارض"] = "EARTH_SCIENCES",
        ["فيزياء"] = "PHYSICS_CHEMISTRY",
        ["الفيزياء"] = "PHYSICS_CHEMISTRY",
        ["اعلاميات"] = "COMPUTER_SCIENCE",
        ["الاعلاميات"] = "COMPUTER_SCIENCE",
    };

    /// <summary>
    /// Resolves a subject name and optional raw code according to the 6-step spec (§4).
    /// </summary>
    public static FetSubjectResolution Resolve(
        string? subject,
        string? subjectRawCode,
        IReadOnlyCollection<SubjectAlias>? aliases,
        IReadOnlyCollection<string>? preferredSubjectCodes = null)
    {
        string rawCode = subjectRawCode?.Trim() ?? string.Empty;
        if (rawCode.Length > 0 && IsNumericCode(rawCode))
        {
            string? k5 = NotesCcSubjectResolver.ResolveK5(rawCode);
            if (k5 is not null)
            {
                return new FetSubjectResolution(k5, "catalog", Method: "k5");
            }
        }

        string effectiveSubject = !string.IsNullOrWhiteSpace(subject) ? subject : rawCode;
        return Resolve(effectiveSubject, aliases, preferredSubjectCodes);
    }

    /// <summary>
    /// Resolves raw subject name according to the 6-step spec (§4):
    /// 1. Massar 4-digit code (K5) -> catalog
    /// 2. Saved alias in subject_aliases -> alias
    /// 3. Canonical code, Arabic label, or French alias -> catalog
    /// 4. Suffix removal (e.g. رياضيات6 -> رياضيات) -> alias or catalog if unique
    /// 5. Fuzzy similarity suggestion -> suggested (SubjectCode remains null)
    /// 6. Unmatched -> unmatched (SubjectCode remains null)
    /// </summary>
    public static FetSubjectResolution Resolve(
        string? subjectRaw,
        IReadOnlyCollection<SubjectAlias>? aliases,
        IReadOnlyCollection<string>? preferredSubjectCodes = null)
    {
        string raw = subjectRaw?.Trim() ?? string.Empty;
        if (raw.Length == 0)
        {
            return new FetSubjectResolution(null, "unmatched", Method: "empty");
        }

        // 1. Massar 4-digit numeric code
        if (IsNumericCode(raw))
        {
            string? k5 = NotesCcSubjectResolver.ResolveK5(raw);
            if (k5 is not null)
            {
                return new FetSubjectResolution(k5, "catalog", Method: "k5");
            }
        }

        // 2. Saved cycle alias
        if (aliases is not null && aliases.Count > 0)
        {
            string normalized = LookupNormalizer.Normalize(raw);
            SubjectAlias? alias = aliases.FirstOrDefault(a =>
                string.Equals(a.NormalizedAlias, normalized, StringComparison.Ordinal)
                || string.Equals(LookupNormalizer.Normalize(a.RawAlias), normalized, StringComparison.Ordinal));

            if (alias is not null && !string.IsNullOrWhiteSpace(alias.SubjectCode))
            {
                return new FetSubjectResolution(alias.SubjectCode, "alias", Method: "alias");
            }
        }

        // 3. Official name or French alias
        string? directCode = ResolveDirect(raw);
        if (directCode is not null)
        {
            return new FetSubjectResolution(directCode, "catalog", Method: "catalog");
        }

        // 4. Strip trailing numeric suffix
        string stripped = StripTrailingDigits(raw);
        if (stripped.Length > 0 && !string.Equals(stripped, raw, StringComparison.Ordinal))
        {
            // 4a. Check saved alias for stripped name
            if (aliases is not null && aliases.Count > 0)
            {
                string normalizedStripped = LookupNormalizer.Normalize(stripped);
                SubjectAlias? alias = aliases.FirstOrDefault(a =>
                    string.Equals(a.NormalizedAlias, normalizedStripped, StringComparison.Ordinal)
                    || string.Equals(LookupNormalizer.Normalize(a.RawAlias), normalizedStripped, StringComparison.Ordinal));

                if (alias is not null && !string.IsNullOrWhiteSpace(alias.SubjectCode))
                {
                    return new FetSubjectResolution(alias.SubjectCode, "alias", Method: "suffix_alias");
                }
            }

            // 4b. Check direct catalog for stripped name
            string? strippedCode = ResolveDirect(stripped);
            if (strippedCode is not null)
            {
                return new FetSubjectResolution(strippedCode, "catalog", Method: "suffix_catalog");
            }
        }

        // 5. Approximate suggestion
        string target = stripped.Length > 0 ? stripped : raw;
        string normalizedTarget = ArabicNameSimilarity.Normalize(target);
        if (ShorthandSuggestions.TryGetValue(normalizedTarget, out string? shorthandCode))
        {
            return new FetSubjectResolution(null, "suggested", SuggestedCode: shorthandCode, Method: "suggested");
        }

        string? bestCode = null;
        double bestScore = 0.0;

        foreach (var (code, label) in SubjectCatalog.CodeToLabel)
        {
            double score = ArabicNameSimilarity.Compute(target, label);
            if (preferredSubjectCodes is not null && preferredSubjectCodes.Contains(code))
            {
                score += 0.05;
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestCode = code;
            }
        }

        if (bestScore >= SuggestionThreshold && bestCode is not null)
        {
            return new FetSubjectResolution(null, "suggested", SuggestedCode: bestCode, Method: "suggested");
        }

        // 6. Unmatched
        return new FetSubjectResolution(null, "unmatched", Method: "unmatched");
    }

    /// <summary>
    /// Removes trailing ASCII and Arabic/Indic digits and whitespace.
    /// E.g. "رياضيات6" -> "رياضيات", "علوم 4" -> "علوم".
    /// </summary>
    public static string StripTrailingDigits(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string text = ImportNormalizer.ToLatinDigits(value).Trim();
        int i = text.Length;
        while (i > 0 && (char.IsAsciiDigit(text[i - 1]) || char.IsWhiteSpace(text[i - 1])))
        {
            i--;
        }

        return text[..i].Trim();
    }

    private static bool IsNumericCode(string raw)
    {
        string trimmed = raw.Trim('#').Trim();
        return trimmed.Length > 0 && trimmed.All(char.IsAsciiDigit);
    }

    private static string? ResolveDirect(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string? code = MassarSubjectAliases.ResolveCode(text);
        if (code is not null)
        {
            return code;
        }

        string trimmed = text.Trim();
        if (!trimmed.StartsWith("ال", StringComparison.Ordinal))
        {
            code = SubjectCatalog.ResolveCode("ال" + trimmed);
            if (code is not null)
            {
                return code;
            }
        }
        else if (trimmed.Length > 2)
        {
            code = SubjectCatalog.ResolveCode(trimmed.Substring(2));
            if (code is not null)
            {
                return code;
            }
        }

        return null;
    }
}
