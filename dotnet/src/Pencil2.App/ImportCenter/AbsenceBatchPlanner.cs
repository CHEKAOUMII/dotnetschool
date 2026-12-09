// Batch planning for the Absences card (audit F09): pure destination/duplicate
// rules over the probed header identity, kept free of view-model state so they
// can be tested without WPF. The destination of a file is its data school year
// plus the education cycle supported by its level, section and L1 nefstat.
// Conflicting evidence leaves the destination unresolved.
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;
using Pencil2.Application.Levels;
using Pencil2.Domain.Absences;

namespace Pencil2.App.ImportCenter;

/// <summary>The destination an absence file describes, used to group a batch.</summary>
public sealed record AbsenceBatchDestination(
    string GroupKey,
    string SchoolYear,
    string CycleCode,
    string CycleLabelAr,
    bool IsKnownCycle,
    string SchoolCode,
    string Section,
    string LevelLabel,
    string MonthScope,
    string Layout);

/// <param name="CycleCode">Suggested cycle, or null when evidence is missing/conflicting.</param>
/// <param name="IsConflict">Recognized header signals indicate different cycles.</param>
/// <param name="EvidenceLabelAr">The header label that carried the evidence, for guidance text.</param>
public sealed record AbsenceCycleSuggestion(
    string? CycleCode,
    bool IsConflict,
    string EvidenceLabelAr);

public static class AbsenceBatchPlanner
{
    private const string KeySeparator = "\u001F";

    /// <summary>
    /// Uses the same education-cycle evidence as import preflight.
    /// </summary>
    public static AbsenceCycleSuggestion SuggestCycle(MassarAbsenceIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);

        string evidence = identity.Level.Trim().Length > 0
            ? identity.Level.Trim()
            : identity.Section.Trim();

        EducationCycleEvidence classification = EducationCycles.CombineEvidence(
        [
            ImportPreflight.ResolveMassarCycleEvidence(identity.Section, identity.Level),
            ImportPreflight.ResolveMassarCycleEvidence(null, identity.Nefstat),
        ]);
        return new AbsenceCycleSuggestion(classification.CycleCode, classification.IsConflict, evidence);
    }

    /// <summary>
    /// Resolves the (data year, cycle) destination of one probed file. Unknown
    /// cycles keep their own group keyed by the normalized evidence label so
    /// distinct unrecognized files are not silently merged.
    /// </summary>
    public static AbsenceBatchDestination ResolveDestination(MassarAbsenceIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);

        AbsenceCycleSuggestion suggestion = SuggestCycle(identity);
        string schoolYear = ImportNormalizer.NormalizeSchoolYear(identity.SchoolYear)
            ?? identity.SchoolYear.Trim();
        string cycleCode = suggestion.CycleCode ?? string.Empty;
        string groupKey = string.Join(
            KeySeparator,
            YearKey(identity),
            CycleKey(cycleCode, identity));
        string cycleLabel = cycleCode.Length > 0
            ? ImportPreflight.CycleLabelAr(cycleCode)
            : identity.Level.Trim();
        string monthScope = identity.Month.Trim().Length > 0
            ? AbsenceMonth.Canonicalize(identity.Month)
            : identity.Layout.Trim();

        return new AbsenceBatchDestination(
            groupKey,
            schoolYear,
            cycleCode,
            cycleLabel,
            IsKnownCycle: cycleCode.Length > 0,
            SchoolCode: identity.SchoolCode.Trim(),
            Section: identity.Section.Trim(),
            identity.Level.Trim(),
            monthScope,
            identity.Layout.Trim());
    }

    /// <summary>
    /// Identity-aware duplicate key scoped by institution / data year / cycle,
    /// then section and month scope (the single month for L1/L2, the yearly
    /// layout for L3). Files for another institution, year or cycle never
    /// supersede each other. Exports without an institution code use the institution name.
    /// </summary>
    public static string DuplicateKey(MassarAbsenceIdentity identity, AbsenceBatchDestination destination)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(destination);

        string cycleKey = destination.IsKnownCycle
            ? destination.CycleCode
            : "unknown:" + UnknownEvidenceKey(identity);

        return string.Join(
            KeySeparator,
            InstitutionKey(identity),
            YearKey(identity),
            cycleKey,
            ImportNormalizer.NormalizeKey(identity.Section),
            destination.MonthScope);
    }

    private static string InstitutionKey(MassarAbsenceIdentity identity) =>
        string.IsNullOrWhiteSpace(identity.SchoolCode)
            ? ImportNormalizer.NormalizeSchoolName(identity.SchoolName)
            : ImportNormalizer.NormalizeKey(identity.SchoolCode);

    /// <summary>True when the destination is exactly the session destination.</summary>
    public static bool IsActiveDestination(
        AbsenceBatchDestination destination,
        string? contextSchoolYear,
        string? contextCycleCode)
    {
        ArgumentNullException.ThrowIfNull(destination);
        return destination.IsKnownCycle && ImportBatchCoordinator.MatchesDestination(
            destination.SchoolYear, destination.CycleCode, contextSchoolYear, contextCycleCode);
    }

    /// <summary>
    /// Chooses the group to stage: the session destination when present,
    /// otherwise the largest importable known-cycle group, otherwise the
    /// largest importable group (so valid files with insufficient identity
    /// evidence are still previewed explicitly instead of dropped).
    /// </summary>
    public static AbsenceBatchDestination? ChooseActiveDestination(
        IReadOnlyList<(AbsenceBatchDestination Destination, int ImportableCount)> groups,
        string? contextSchoolYear,
        string? contextCycleCode)
    {
        ArgumentNullException.ThrowIfNull(groups);
        return ImportBatchCoordinator.ChooseActiveGroup(
            groups.Select(group => new { group.Destination, group.ImportableCount }),
            group => group.Destination.SchoolYear,
            group => group.Destination.IsKnownCycle ? group.Destination.CycleCode : string.Empty,
            group => group.ImportableCount,
            contextSchoolYear,
            contextCycleCode)?.Destination;
    }

    /// <summary>
    /// Finds duplicate groups among pending/ready items only. Probed items key
    /// by <see cref="DuplicateKey"/>; items without an identity (probe
    /// unavailable, or hand-built in tests) fall back to the historical
    /// (section, month) grouping so the legacy flow keeps its behavior. Within
    /// each group the newest file (modification time, then path) wins.
    /// </summary>
    public static IReadOnlyList<(AbsenceBatchItem Newest, IReadOnlyList<AbsenceBatchItem> Duplicates)>
        FindDuplicateGroups(IReadOnlyList<AbsenceBatchItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        return ImportBatchCoordinator.FindDuplicates(
            items.Where(item => item.Status is AbsenceBatchStatus.Pending or AbsenceBatchStatus.Ready),
            DuplicateGroupKey,
            item => item.ModifiedTimeUtc,
            item => item.Path).ToArray();
    }

    private static string? DuplicateGroupKey(AbsenceBatchItem item)
    {
        if (item.Identity is { } identity)
        {
            return string.IsNullOrWhiteSpace(identity.Section)
                || string.IsNullOrWhiteSpace(identity.SchoolYear)
                || string.IsNullOrWhiteSpace(InstitutionKey(identity))
                || (!string.Equals(identity.Layout, "L3", StringComparison.OrdinalIgnoreCase)
                    && (string.IsNullOrWhiteSpace(identity.Month) || !AbsenceMonth.IsValid(identity.Month)))
                ? null
                : DuplicateKey(identity, ResolveDestination(identity));
        }

        if (!string.IsNullOrWhiteSpace(item.ClassName) && !string.IsNullOrWhiteSpace(item.Month))
        {
            return string.Join(
                KeySeparator,
                "legacy",
                ImportNormalizer.NormalizeKey(item.ClassName),
                ImportNormalizer.NormalizeKey(item.Month));
        }

        return null;
    }

    private static string YearKey(MassarAbsenceIdentity identity) =>
        ImportNormalizer.NormalizeSchoolYear(identity.SchoolYear)
        ?? ImportNormalizer.NormalizeKey(identity.SchoolYear);

    private static string CycleKey(string cycleCode, MassarAbsenceIdentity identity) =>
        cycleCode.Length > 0 ? cycleCode : "unknown:" + UnknownEvidenceKey(identity);

    private static string UnknownEvidenceKey(MassarAbsenceIdentity identity)
    {
        string levelKey = ImportNormalizer.NormalizeKey(identity.Level);
        if (levelKey.Length > 0)
        {
            return levelKey;
        }

        string sectionKey = ImportNormalizer.NormalizeKey(identity.Section);
        return sectionKey.Length > 0 ? sectionKey : "unidentified";
    }

}
