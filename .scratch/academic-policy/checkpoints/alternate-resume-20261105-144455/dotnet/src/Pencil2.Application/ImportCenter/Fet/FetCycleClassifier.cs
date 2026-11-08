using System.Text.RegularExpressions;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Application.Levels;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter.Fet;

/// <summary>Classifies a FET year/group label into a known education cycle.</summary>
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
    /// Resolves Massar level codes first, then FET group prefixes, then the
    /// application's shared Arabic level-label classifier. Unknown labels return null.
    /// </summary>
    public static string? Classify(string? yearName, string? groupName)
    {
        string? yearCycle = ClassifyMassarYear(yearName);
        if (yearCycle is not null)
        {
            return yearCycle;
        }

        return ClassifyGroup(groupName)
            ?? ImportPreflight.DetectCycleFromLevelLabel(yearName);
    }

    private static string? ClassifyMassarYear(string? yearName)
    {
        string year = ImportNormalizer.ToLatinDigits(yearName).Trim().ToUpperInvariant();
        if (!MassarYearCode.IsMatch(year))
        {
            return null;
        }

        return year.StartsWith(NotesCcCycle.CollegialPrefix, StringComparison.Ordinal)
            ? CycleCodes.Collegial
            : CycleCodes.Qualifiant;
    }

    private static string? ClassifyGroup(string? groupName)
    {
        string group = ImportNormalizer.ToLatinDigits(groupName).Trim().ToUpperInvariant();
        group = SubgroupSuffix.Replace(group, string.Empty);
        string? knownGroupCycle = EducationCycles.InferCycleFromSection(group);
        if (knownGroupCycle is CycleCodes.Qualifiant or CycleCodes.Collegial)
        {
            return knownGroupCycle;
        }

        if (group.StartsWith("TC", StringComparison.Ordinal))
        {
            return CycleCodes.Qualifiant;
        }

        if (group.StartsWith("1AC", StringComparison.Ordinal)
            || group.StartsWith("2AC", StringComparison.Ordinal)
            || group.StartsWith("3AC", StringComparison.Ordinal)
            || group.Contains("ASCG", StringComparison.Ordinal))
        {
            return CycleCodes.Collegial;
        }

        return null;
    }
}
