// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Normalization converges on LookupNormalizer (was _normalizeArabic in js/cc-rules.js).
using Pencil2.Domain.Lookups;

namespace Pencil2.Domain.Grading;

/// <summary>Arabic text normalization for subject-name comparison.</summary>
public static class ArabicText
{
    /// <summary>
    /// Canonical lookup normalization; delegates to
    /// <see cref="LookupNormalizer.Normalize"/> (step 0 convergence).
    /// </summary>
    public static string Normalize(string? value) => LookupNormalizer.Normalize(value);

    public static string NormalizeKey(string? value) => LookupNormalizer.Normalize(value);
}
