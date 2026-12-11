using Pencil2.Application.ImportCenter;

namespace Pencil2.Application.Teachers;

/// <summary>
/// Canonicalizes PPR identifiers across UI, service, and import paths:
/// trims whitespace, converts Arabic-Indic digits to Latin, and uppercases
/// ASCII letters under an alphanumeric/case-insensitive identity policy.
/// </summary>
public static class PprNormalizer
{
    public static string? NormalizeOptional(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string normalized = ImportNormalizer.ToLatinDigits(raw).Trim();
        return normalized.Length == 0 ? null : normalized.ToUpperInvariant();
    }

    public static string Normalize(string? raw) => NormalizeOptional(raw) ?? string.Empty;
}
