using System.Text.RegularExpressions;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Levels;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter.Fet;

/// <summary>Explicit per-student-set cycle classification.</summary>
public enum FetCycleClassificationStatus
{
    Known,
    Unknown,
    Conflict,
}

/// <summary>
/// Classification of one FET student set (a year/group label pair).
/// <see cref="SignalCycles"/> carries the distinct credible signals behind a
/// conflict so callers can tell a genuine contradiction from a lone unknown.
/// </summary>
public sealed record FetCycleClassification(
    FetCycleClassificationStatus Status,
    string? CycleCode,
    IReadOnlyList<string>? SignalCycles = null)
{
    public bool IsKnown => Status == FetCycleClassificationStatus.Known && CycleCode is not null;

    public bool IsUnknown => Status == FetCycleClassificationStatus.Unknown;

    public bool IsConflict => Status == FetCycleClassificationStatus.Conflict;

    public static FetCycleClassification Known(string cycleCode) => new(
        FetCycleClassificationStatus.Known,
        cycleCode,
        [cycleCode]);

    public static FetCycleClassification Unknown() => new(
        FetCycleClassificationStatus.Unknown,
        null,
        []);

    public static FetCycleClassification Conflict(params string[] signalCycles) => new(
        FetCycleClassificationStatus.Conflict,
        null,
        signalCycles.Distinct(StringComparer.Ordinal).ToArray());
}

/// <summary>Classifies a FET year/group label pair into a known education cycle.</summary>
public static class FetCycleClassifier
{
    private static readonly Regex SubgroupSuffix = new(
        @":G[0-9]+$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Massar year codes are `2A`/`3A` followed by eight level digits (2A31101110).
    // The shape check is required: a FET group like `3APIC-1` starts with `3A` but
    // is collegial, and the old prefix test misclassified it as qualifiant.
    private static readonly Regex MassarYearCode = new(
        @"^[23]A[0-9]{8}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Resolves a year/group pair to its single cycle, or null when the pair is
    /// unknown or carries two credible contradictory signals (see
    /// <see cref="ClassifyDetailed"/>). A shape-valid Massar year is authoritative
    /// when the group label is unrecognized, so such groups inherit the year cycle.
    /// </summary>
    public static string? Classify(string? yearName, string? groupName) =>
        ClassifyDetailed(yearName, groupName).CycleCode;

    /// <summary>
    /// Classifies a year/group pair from its credible signals: the year signal
    /// (shape-validated Massar year code, else the shared level-label classifier)
    /// and the group signal (section inference and FET group prefixes).
    /// Conflict requires both signals to be present and contradictory; a single
    /// signal resolves, and no signal is unknown. When year and group are the
    /// same label, the label is read as one signal (Massar shape, then group,
    /// then level label) instead of disagreeing with itself.
    /// </summary>
    public static FetCycleClassification ClassifyDetailed(string? yearName, string? groupName)
    {
        string? yearCycle = ClassifyMassarYear(yearName)
            ?? ImportPreflight.DetectCycleFromLevelLabel(yearName);
        string? groupCycle = ClassifyGroup(groupName);

        if (yearCycle is not null && groupCycle is not null)
        {
            if (string.Equals(yearCycle, groupCycle, StringComparison.Ordinal))
            {
                return FetCycleClassification.Known(yearCycle);
            }

            if (SameLabel(yearName, groupName))
            {
                return FetCycleClassification.Known(
                    ClassifyMassarYear(yearName) ?? groupCycle);
            }

            return FetCycleClassification.Conflict(yearCycle, groupCycle);
        }

        if (yearCycle is not null)
        {
            return FetCycleClassification.Known(yearCycle);
        }

        return groupCycle is not null
            ? FetCycleClassification.Known(groupCycle)
            : FetCycleClassification.Unknown();
    }

    private static bool SameLabel(string? yearName, string? groupName)
    {
        string year = NormalizeLabel(yearName);
        string group = NormalizeLabel(groupName);
        return year.Length > 0 && string.Equals(year, group, StringComparison.Ordinal);
    }

    private static string NormalizeLabel(string? value)
    {
        string normalized = ImportNormalizer.ToLatinDigits(value).Trim().ToUpperInvariant();
        return SubgroupSuffix.Replace(normalized, string.Empty);
    }

    private static string? ClassifyMassarYear(string? yearName)
    {
        string year = NormalizeLabel(yearName);
        if (!MassarYearCode.IsMatch(year))
        {
            return null;
        }

        return EducationCycles.CanonicalizeCycleCode(year[..2]);
    }

    private static string? ClassifyGroup(string? groupName)
    {
        string group = ImportNormalizer.ToLatinDigits(groupName).Trim().ToUpperInvariant();
        group = SubgroupSuffix.Replace(group, string.Empty);
        string? knownGroupCycle = EducationCycles.InferCycleFromSection(group);
        if (CycleCodes.IsKnown(knownGroupCycle))
        {
            // EducationCycles checks APIC before primary, so `1APIC-1` stays
            // collegial and never falls into the `1AP` primary prefix.
            return knownGroupCycle;
        }

        if (group.StartsWith("TC", StringComparison.Ordinal))
        {
            return CycleCodes.Qualifiant;
        }

        if (group.StartsWith("1AC", StringComparison.Ordinal)
            || group.StartsWith("2AC", StringComparison.Ordinal)
            || group.StartsWith("3AC", StringComparison.Ordinal)
            || group.StartsWith("APIC", StringComparison.Ordinal)
            || group.Contains("ASCG", StringComparison.Ordinal))
        {
            return CycleCodes.Collegial;
        }

        // Arabic level labels on the group itself (e.g. «الثالثة إعدادي»).
        // Latin group codes are deliberately not re-read through the shared
        // substring label classifier: their prefixes above are the signal.
        return ContainsArabic(groupName)
            ? ImportPreflight.DetectCycleFromLevelLabel(groupName)
            : null;
    }

    private static bool ContainsArabic(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (char character in value)
        {
            if (character is >= '\u0600' and <= '\u06FF')
            {
                return true;
            }
        }

        return false;
    }
}
