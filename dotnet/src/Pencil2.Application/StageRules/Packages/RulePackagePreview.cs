// Pencil2 — deterministic old/new preview of a rule package (ticket 10).
// Diffs the normalized rows and policy parameters of two validated packages (old may be
// null for a first publication) and binds the result to the new package's content hash.
// The output is stable: fixed section order, ordinal key ordering, invariant formatting.
// Reusable by the later UI/confirmation flow; contains no persistence or I/O.
using System.Globalization;

namespace Pencil2.Application.StageRules.Packages;

/// <summary>Kind of change between the old and the incoming package.</summary>
public enum RulePackageChangeKind
{
    Added,
    Removed,
    Changed,
}

/// <summary>One reviewed line in the preview. Key is section-specific and stable.</summary>
public sealed record RulePackageChange(
    RulePackageChangeKind Kind, string Section, string Key, string? OldValue, string? NewValue);

/// <summary>
/// Reviewable diff of an incoming package against the current one.
/// <see cref="ContentHash"/> is the hash of the reviewed package; a confirmation bound to
/// this preview is not bound to the file path or its last-write time.
/// </summary>
public sealed record RulePackagePreview(
    string ContentHash,
    string SchoolYear,
    string CycleCode,
    IReadOnlyList<RulePackageChange> Changes)
{
    public int AddedCount => Changes.Count(change => change.Kind == RulePackageChangeKind.Added);
    public int RemovedCount => Changes.Count(change => change.Kind == RulePackageChangeKind.Removed);
    public int ChangedCount => Changes.Count(change => change.Kind == RulePackageChangeKind.Changed);
    public bool HasChanges => Changes.Count > 0;
}

/// <summary>Builds a deterministic preview. Both packages must already be validated; old may be null.</summary>
public static class RulePackagePreviewBuilder
{
    public const string SectionApplicability = "applicability";
    public const string SectionSource = "source";
    public const string SectionGrading = "grading";
    public const string SectionMentionBands = "mentionBands";
    public const string SectionCommentBands = "commentBands";
    public const string SectionCoefficients = "coefficients";
    public const string SectionExamCounts = "examCounts";
    public const string SectionWeights = "weights";
    public const string SectionAbsenceRisk = "absenceRisk";

    private static readonly Dictionary<string, int> SectionRank = new(StringComparer.Ordinal)
    {
        [SectionApplicability] = 0,
        [SectionSource] = 1,
        [SectionGrading] = 2,
        [SectionMentionBands] = 3,
        [SectionCommentBands] = 4,
        [SectionCoefficients] = 5,
        [SectionExamCounts] = 6,
        [SectionWeights] = 7,
        [SectionAbsenceRisk] = 8,
    };

    public static RulePackagePreview Build(RulePackage? oldPackage, RulePackage newPackage)
    {
        ArgumentNullException.ThrowIfNull(newPackage);

        if (oldPackage is not null
            && (!string.Equals(oldPackage.SchoolYear, newPackage.SchoolYear, StringComparison.Ordinal)
                || !string.Equals(oldPackage.CycleCode, newPackage.CycleCode, StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                $"Cannot diff packages for different destinations ('{oldPackage.SchoolYear}'/{oldPackage.CycleCode} vs '{newPackage.SchoolYear}'/{newPackage.CycleCode}).",
                nameof(oldPackage));
        }

        var changes = new List<RulePackageChange>();

        DiffApplicability(oldPackage?.Applicability, newPackage.Applicability, changes);
        DiffSource(oldPackage?.Source, newPackage.Source, changes);
        DiffGrading(oldPackage?.Grading, newPackage.Grading, changes);
        DiffBands(SectionMentionBands, oldPackage?.Grading.MentionBands, newPackage.Grading.MentionBands, changes);
        DiffBands(SectionCommentBands, oldPackage?.Grading.CommentBands, newPackage.Grading.CommentBands, changes);
        DiffRows(
            SectionCoefficients,
            oldPackage?.Coefficients,
            newPackage.Coefficients,
            row => RowKey(row.LevelCode, row.StreamCode, row.SubjectCode, row.Source),
            row => row.Coefficient.ToString(CultureInfo.InvariantCulture),
            changes);
        DiffRows(
            SectionExamCounts,
            oldPackage?.ExamCounts,
            newPackage.ExamCounts,
            row => RowKey(row.LevelCode, row.SubjectCode, row.Source),
            row => row.ExamCount.ToString(CultureInfo.InvariantCulture),
            changes);
        DiffRows(
            SectionWeights,
            oldPackage?.Weights,
            newPackage.Weights,
            row => RowKey(row.LevelCode, row.SubjectCode, row.Source),
            row => $"{row.ExamWeightBps.ToString(CultureInfo.InvariantCulture)}/{row.ActivityWeightBps.ToString(CultureInfo.InvariantCulture)}",
            changes);
        DiffAbsenceRisk(oldPackage?.AbsenceRisk, newPackage.AbsenceRisk, changes);

        IReadOnlyList<RulePackageChange> ordered = changes
            .OrderBy(change => SectionRank[change.Section])
            .ThenBy(change => change.Key, StringComparer.Ordinal)
            .ThenBy(change => change.Kind)
            .ToList()
            .AsReadOnly();

        return new RulePackagePreview(
            RulePackageCodec.ContentHash(newPackage),
            newPackage.SchoolYear,
            newPackage.CycleCode,
            ordered);
    }

    private static void DiffApplicability(
        RulePackageApplicability? oldValue, RulePackageApplicability newValue, List<RulePackageChange> changes)
    {
        DiffString(SectionApplicability, "effectiveFrom",
            oldValue?.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            newValue.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), changes);
        DiffString(SectionApplicability, "effectiveTo",
            oldValue?.EffectiveTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            newValue.EffectiveTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), changes);
    }

    private static void DiffSource(
        RulePackageSource? oldValue, RulePackageSource newValue, List<RulePackageChange> changes)
    {
        DiffString(SectionSource, "kind", oldValue?.Kind, newValue.Kind, changes);
        DiffString(SectionSource, "memoRef", oldValue?.MemoRef, newValue.MemoRef, changes);
        DiffString(SectionSource, "note", oldValue?.Note, newValue.Note, changes);
    }

    private static void DiffGrading(
        RulePackageGrading? oldValue, RulePackageGrading newValue, List<RulePackageChange> changes)
    {
        DiffNumber(SectionGrading, "passMark", oldValue?.PassMark, newValue.PassMark, changes);
        DiffNumber(SectionGrading, "scaleMax", oldValue?.ScaleMax, newValue.ScaleMax, changes);
    }

    private static void DiffBands(
        string section,
        IReadOnlyList<RulePackageBand>? oldBands,
        IReadOnlyList<RulePackageBand> newBands,
        List<RulePackageChange> changes)
    {
        Dictionary<string, RulePackageBand> oldByKey = IndexByKey(oldBands);
        Dictionary<string, RulePackageBand> newByKey = IndexByKey(newBands);

        foreach ((string key, RulePackageBand oldBand) in oldByKey)
        {
            if (!newByKey.TryGetValue(key, out RulePackageBand? newBand))
            {
                changes.Add(new RulePackageChange(RulePackageChangeKind.Removed, section, key, FormatBand(oldBand), null));
            }
            else if (!Equals(oldBand, newBand))
            {
                changes.Add(new RulePackageChange(RulePackageChangeKind.Changed, section, key, FormatBand(oldBand), FormatBand(newBand)));
            }
        }

        foreach ((string key, RulePackageBand newBand) in newByKey)
        {
            if (!oldByKey.ContainsKey(key))
            {
                changes.Add(new RulePackageChange(RulePackageChangeKind.Added, section, key, null, FormatBand(newBand)));
            }
        }
    }

    private static void DiffRows<T>(
        string section,
        IReadOnlyList<T>? oldRows,
        IReadOnlyList<T> newRows,
        Func<T, string> keyOf,
        Func<T, string> valueOf,
        List<RulePackageChange> changes)
    {
        Dictionary<string, T> oldByKey = IndexByIdentity(oldRows, keyOf);
        Dictionary<string, T> newByKey = IndexByIdentity(newRows, keyOf);

        foreach ((string key, T oldRow) in oldByKey)
        {
            if (!newByKey.TryGetValue(key, out T? newRow))
            {
                changes.Add(new RulePackageChange(RulePackageChangeKind.Removed, section, key, valueOf(oldRow), null));
            }
            else if (!string.Equals(valueOf(oldRow), valueOf(newRow), StringComparison.Ordinal))
            {
                changes.Add(new RulePackageChange(RulePackageChangeKind.Changed, section, key, valueOf(oldRow), valueOf(newRow)));
            }
        }

        foreach ((string key, T newRow) in newByKey)
        {
            if (!oldByKey.ContainsKey(key))
            {
                changes.Add(new RulePackageChange(RulePackageChangeKind.Added, section, key, null, valueOf(newRow)));
            }
        }
    }

    private static void DiffAbsenceRisk(
        RulePackageAbsenceRisk? oldValue, RulePackageAbsenceRisk? newValue, List<RulePackageChange> changes)
    {
        (string Name, Func<RulePackageAbsenceRisk, double> Value)[] parameters =
        [
            ("riskHours", risk => risk.RiskHours),
            ("criticalHours", risk => risk.CriticalHours),
            ("saturationHours", risk => risk.SaturationHours),
            ("rateGain", risk => risk.RateGain),
            ("absenceWeight", risk => risk.AbsenceWeight),
            ("disciplineWeight", risk => risk.DisciplineWeight),
            ("disciplineGain", risk => risk.DisciplineGain),
        ];

        foreach ((string name, Func<RulePackageAbsenceRisk, double> value) in parameters)
        {
            double? oldParameter = oldValue is null ? null : value(oldValue);
            double? newParameter = newValue is null ? null : value(newValue);
            if (oldParameter is null && newParameter is null)
            {
                continue;
            }

            if (oldParameter is null)
            {
                changes.Add(new RulePackageChange(RulePackageChangeKind.Added, SectionAbsenceRisk, name, null, FormatNumber(newParameter!.Value)));
            }
            else if (newParameter is null)
            {
                changes.Add(new RulePackageChange(RulePackageChangeKind.Removed, SectionAbsenceRisk, name, FormatNumber(oldParameter.Value), null));
            }
            else if (oldParameter.Value != newParameter.Value)
            {
                changes.Add(new RulePackageChange(RulePackageChangeKind.Changed, SectionAbsenceRisk, name, FormatNumber(oldParameter.Value), FormatNumber(newParameter.Value)));
            }
        }
    }

    private static void DiffString(
        string section, string key, string? oldValue, string? newValue, List<RulePackageChange> changes)
    {
        if (string.Equals(oldValue, newValue, StringComparison.Ordinal))
        {
            return;
        }

        RulePackageChangeKind kind = oldValue is null ? RulePackageChangeKind.Added
            : newValue is null ? RulePackageChangeKind.Removed
            : RulePackageChangeKind.Changed;
        changes.Add(new RulePackageChange(kind, section, key, oldValue, newValue));
    }

    private static void DiffNumber(
        string section, string key, double? oldValue, double newValue, List<RulePackageChange> changes)
    {
        if (oldValue is { } old && old == newValue)
        {
            return;
        }

        changes.Add(new RulePackageChange(
            oldValue is null ? RulePackageChangeKind.Added : RulePackageChangeKind.Changed,
            section,
            key,
            oldValue is null ? null : FormatNumber(oldValue.Value),
            FormatNumber(newValue)));
    }

    private static Dictionary<string, RulePackageBand> IndexByKey(IReadOnlyList<RulePackageBand>? bands) =>
        IndexByIdentity(bands, band => band.Key);

    private static Dictionary<string, T> IndexByIdentity<T>(IReadOnlyList<T>? items, Func<T, string> keyOf)
    {
        var index = new Dictionary<string, T>(StringComparer.Ordinal);
        if (items is null)
        {
            return index;
        }

        foreach (T item in items)
        {
            string key = keyOf(item);
            index.TryAdd(key, item); // first row wins; validated packages never carry duplicates
        }

        return index;
    }

    private static string FormatBand(RulePackageBand band) =>
        string.Create(CultureInfo.InvariantCulture, $"{FormatNumber(band.Min)}-{FormatNumber(band.Max)}|{band.Label}");

    private static string RowKey(params string[] parts) =>
        string.Join("|", parts.Select(part => part.Replace("%", "%25", StringComparison.Ordinal)
            .Replace("|", "%7C", StringComparison.Ordinal)));

    private static string FormatNumber(double value) =>
        value.ToString("R", CultureInfo.InvariantCulture);
}
