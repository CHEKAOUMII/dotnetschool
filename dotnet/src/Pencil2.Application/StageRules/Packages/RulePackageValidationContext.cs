// Pencil2 — explicit destination/catalog context for package validation (ticket 10).
// The codec never trusts embedded catalogs: the caller supplies the destination
// school year/cycle and the canonical catalog codes allowed for it (typically read
// from the live lookup catalogs). Mismatch fails before any publication.
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.StageRules.Packages;

/// <summary>One concrete level/stream association in the destination catalog.</summary>
public sealed record RulePackageLevelStreamAssociation(string LevelCode, string StreamCode);

/// <summary>
/// Destination + catalog scope for validating one package. Level/stream codes are
/// matched case-insensitively and re-emitted with the catalog's spelling; '*' is the
/// only sentinel and is never a catalog code. Subjects have no wildcard. Concrete
/// level/stream associations must come from the destination's current catalog rules.
/// </summary>
public sealed record RulePackageValidationContext(
    string SchoolYear,
    string CycleCode,
    IReadOnlyCollection<string> LevelCodes,
    IReadOnlyCollection<string> StreamCodes,
    IReadOnlyCollection<string> SubjectCodes,
    IReadOnlyCollection<RulePackageLevelStreamAssociation> LevelStreams)
{
    /// <summary>Canonical level code from the destination catalog, or null when unknown.</summary>
    public string? CanonicalLevel(string code) => Canonical(LevelCodes, code);

    /// <summary>Canonical stream code from the destination catalog, or null when unknown.</summary>
    public string? CanonicalStream(string code) => Canonical(StreamCodes, code);

    /// <summary>Canonical subject code from the catalog, or null when unknown.</summary>
    public string? CanonicalSubject(string code) => Canonical(SubjectCodes, code);

    internal bool ContainsLevelStream(string level, string stream) =>
        LevelStreams.Any(pair =>
            string.Equals(pair.LevelCode, level, StringComparison.OrdinalIgnoreCase)
            && string.Equals(pair.StreamCode, stream, StringComparison.OrdinalIgnoreCase));

    private static string? Canonical(IReadOnlyCollection<string> catalog, string code)
    {
        foreach (string entry in catalog)
        {
            if (string.Equals(entry, code, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }
}

/// <summary>Programmer-error checks for caller-supplied contexts; throws ArgumentException.</summary>
internal static class RulePackageContextGuard
{
    public static void Validate(RulePackageValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (string.IsNullOrWhiteSpace(context.SchoolYear)
            || !IsWellFormedSchoolYear(context.SchoolYear))
        {
            throw new ArgumentException(
                "The validation destination requires a school year in 'YYYY/YYYY' format with consecutive years (e.g. '2026/2027').",
                nameof(context));
        }

        string cycle = context.CycleCode?.Trim() ?? string.Empty;
        if (!CycleCodes.IsKnown(cycle))
        {
            throw new ArgumentException(
                $"The validation destination requires a known cycle code; '{context.CycleCode}' is not supported.",
                nameof(context));
        }

        CheckCatalog(context.LevelCodes, nameof(context.LevelCodes), nameof(context));
        CheckCatalog(context.StreamCodes, nameof(context.StreamCodes), nameof(context));
        CheckCatalog(context.SubjectCodes, nameof(context.SubjectCodes), nameof(context));
        ArgumentNullException.ThrowIfNull(context.LevelStreams);
        foreach (RulePackageLevelStreamAssociation pair in context.LevelStreams)
        {
            if (context.CanonicalLevel(pair.LevelCode) is null
                || context.CanonicalStream(pair.StreamCode) is null)
            {
                throw new ArgumentException("A level/stream association references an unknown catalog code.", nameof(context));
            }
        }
    }

    internal static bool IsWellFormedSchoolYear(string schoolYear)
    {
        try
        {
            (int startYear, int endYear) = SchoolYearCalendar.ParseYears(schoolYear.Trim());
            return startYear >= 1 && endYear <= 9999;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void CheckCatalog(IReadOnlyCollection<string>? catalog, string name, string contextParameterName)
    {
        ArgumentNullException.ThrowIfNull(catalog, name);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? entry in catalog)
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                throw new ArgumentException($"The '{name}' catalog contains a blank code.", contextParameterName);
            }

            if (entry.Contains(RulePackageFormat.Wildcard, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"The '{name}' catalog contains the '*' sentinel; the codec owns wildcard handling and catalogs carry real codes only.",
                    contextParameterName);
            }

            if (entry != entry.Trim() || !seen.Add(entry))
            {
                throw new ArgumentException($"The '{name}' catalog contains an untrimmed or duplicate code.", contextParameterName);
            }
        }
    }
}
