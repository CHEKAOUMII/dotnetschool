using Pencil2.Application.Levels;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter.Fet;

/// <summary>Aggregate cycle verdict for every student set of one FET slot.</summary>
internal enum FetRowCycleStatus
{
    /// <summary>Every student set is known and belongs to one cycle.</summary>
    Known,

    /// <summary>No student set could be classified.</summary>
    Unknown,

    /// <summary>Some student sets are known (to one cycle) and some are not.</summary>
    Partial,

    /// <summary>A student set conflicts internally, or known sets span cycles.</summary>
    Conflict,
}

internal sealed record FetStudentSetCycle(string StudentSet, FetCycleClassification Classification);

internal sealed record FetRowCycleClassification(
    IReadOnlyList<FetStudentSetCycle> Sets,
    FetRowCycleStatus Status,
    IReadOnlyList<string> KnownCycles,
    IReadOnlyList<string> SignalCycles)
{
    public bool HasConflict => Status == FetRowCycleStatus.Conflict;

    public bool HasUnknown => Status is FetRowCycleStatus.Unknown or FetRowCycleStatus.Partial;

    public bool IsPartial => Status == FetRowCycleStatus.Partial;

    public string? SoleKnownCycle => KnownCycles.Count == 1 ? KnownCycles[0] : null;

    public string? FirstUnknownStudentSet =>
        Sets.FirstOrDefault(set => set.Classification.IsUnknown)?.StudentSet;
}

internal static class FetTimetableRowRules
{
    private static readonly HashSet<string> DayNames = new(StringComparer.Ordinal)
    {
        "الأحد",
        "الاثنين",
        "الثلاثاء",
        "الأربعاء",
        "الخميس",
        "الجمعة",
        "السبت",
    };

    public static bool IsKnownDay(string day) => DayNames.Contains(day);

    public static bool IsSupportedPosition(string period, string slot)
    {
        string normalizedPeriod = period.ToLowerInvariant();
        string normalizedSlot = slot.ToUpperInvariant();
        return normalizedSlot.Length == 2
            && normalizedSlot[0] == 'H'
            && normalizedSlot[1] is >= '1' and <= '8'
            && (normalizedPeriod is "morning" or "afternoon");
    }

    /// <summary>
    /// Whether the row's known signals can belong to the session cycle. Pure
    /// foreign and conflicting rows cannot; wholly unknown rows can (the caller
    /// applies the file-level mixed-cycle policy to those), as can a partially
    /// known row whose known sets are all in the session cycle.
    /// </summary>
    public static bool IsInSessionCycle(ImportRow row, string sessionCycle) =>
        IsInSessionCycle(ClassifyRow(row), sessionCycle);

    internal static bool IsInSessionCycle(FetRowCycleClassification classification, string sessionCycle)
    {
        if (classification.HasConflict)
        {
            return false;
        }

        return classification.KnownCycles.Count == 0
            || (classification.KnownCycles.Count == 1
                && EducationCycles.CyclesMatch(classification.KnownCycles[0], sessionCycle));
    }

    /// <summary>
    /// Outside-cycle evidence anywhere in the file makes unresolved slots
    /// unsafe to assign to the session cycle.
    /// </summary>
    internal static bool FileHasOutsideCycleEvidence(
        IEnumerable<FetRowCycleClassification> classifications,
        string sessionCycle) =>
        classifications.Any(classification => classification.HasConflict
            || classification.SignalCycles.Any(cycle => !EducationCycles.CyclesMatch(cycle, sessionCycle)));

    /// <summary>
    /// Unresolved student sets are rejected when the slot is a partially known
    /// joint activity, or when the whole file carries positive mixed-cycle
    /// evidence. A wholly unclassifiable, non-mixed file keeps the legacy
    /// warning behaviour instead.
    /// </summary>
    internal static bool ShouldRejectUnresolved(
        FetRowCycleClassification classification,
        bool fileHasOutsideCycleEvidence)
    {
        if (classification.HasConflict || !classification.HasUnknown)
        {
            return false;
        }

        return classification.IsPartial
            || fileHasOutsideCycleEvidence;
    }

    internal static IReadOnlyList<string> ExtractStudentSets(ImportRow row)
    {
        if (row.Values.TryGetValue("student_sets", out string? encodedSets) && encodedSets is not null)
        {
            return encodedSets.Split('\u001f', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        string allSets = ReadText(row, "students_all");
        if (allSets.Length == 0)
        {
            allSets = ReadText(row, "students");
        }

        if (allSets.Length > 0)
        {
            return allSets
                .Split(['+', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        string className = ReadText(row, "class");
        return className.Length == 0 ? [] : [className];
    }

    public static IReadOnlyList<StudentGroupReference> ExtractStudentGroups(ImportRow row) =>
        ExtractStudentSets(row).Select(StudentGroupReference.Parse).ToArray();

    /// <summary>
    /// Classifies every student set of the row. The reader's explicit
    /// <c>class_cycles</c> tokens (cycle code, <c>unknown</c>, or <c>conflict</c>,
    /// aligned with <c>students_all</c>) win when present. Legacy rows without
    /// them keep the reader's <c>class_cycle</c> verdict for the first set and
    /// derive the remaining sets from their labels; an unknown subgroup of a
    /// known base class in the same slot inherits that base class's cycle.
    /// </summary>
    internal static FetRowCycleClassification ClassifyRow(ImportRow row)
    {
        IReadOnlyList<string> sets = ExtractStudentSets(row);
        bool readerConflict = string.Equals(ReadText(row, "class_cycle_status"), "conflict", StringComparison.OrdinalIgnoreCase)
            || ReadText(row, "class_cycles").Split('+', StringSplitOptions.TrimEntries)
                .Contains("conflict", StringComparer.OrdinalIgnoreCase);
        if (readerConflict)
        {
            return new FetRowCycleClassification([], FetRowCycleStatus.Conflict, [], []);
        }

        if (sets.Count == 0)
        {
            return Aggregate(sets, []);
        }

        if (TryClassifyFromExplicitTokens(row, sets, out FetRowCycleClassification explicitClassification))
        {
            return explicitClassification;
        }

        return Aggregate(sets, ClassifyLegacySets(row, sets));
    }

    private static bool TryClassifyFromExplicitTokens(
        ImportRow row,
        IReadOnlyList<string> sets,
        out FetRowCycleClassification classification)
    {
        classification = null!;
        if (!row.Values.TryGetValue("class_cycles", out string? rawTokens)
            || string.IsNullOrWhiteSpace(rawTokens))
        {
            return false;
        }

        string[] tokens = rawTokens.Split('+', StringSplitOptions.TrimEntries);
        if (tokens.Length != sets.Count)
        {
            return false;
        }

        var classifications = new FetCycleClassification[tokens.Length];
        for (int index = 0; index < tokens.Length; index++)
        {
            string token = tokens[index].Trim();
            classifications[index] =
                string.Equals(token, "unknown", StringComparison.OrdinalIgnoreCase)
                    ? FetCycleClassification.Unknown()
                    : string.Equals(token, "conflict", StringComparison.OrdinalIgnoreCase)
                        ? FetCycleClassification.Conflict()
                        : CycleCodes.IsKnown(token)
                            ? FetCycleClassification.Known(token)
                            : FetCycleClassification.Unknown();
        }

        classification = Aggregate(sets, classifications);
        return true;
    }

    private static FetCycleClassification[] ClassifyLegacySets(ImportRow row, IReadOnlyList<string> sets)
    {
        bool hasLegacyVerdict = row.Values.TryGetValue("class_cycle", out _);
        string legacyCycle = ReadText(row, "class_cycle");
        string? legacyKnown = CycleCodes.IsKnown(legacyCycle) ? legacyCycle : null;

        var classifications = new FetCycleClassification[sets.Count];
        for (int index = 0; index < sets.Count; index++)
        {
            classifications[index] = index == 0 && hasLegacyVerdict
                ? legacyKnown is not null
                    ? FetCycleClassification.Known(legacyKnown)
                    : FetCycleClassification.Unknown()
                : FetCycleClassifier.ClassifyDetailed(
                    sets[index],
                    FetSectionNames.ExtractBaseClassName(sets[index]));
        }

        // Subgroups of one base class share that class's cycle: an unknown
        // subgroup label inherits from a known sibling in the same slot.
        var cycleByBaseClass = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < sets.Count; index++)
        {
            if (classifications[index].IsKnown)
            {
                string baseClass = FetSectionNames.ExtractBaseClassName(sets[index]);
                if (baseClass.Length > 0)
                {
                    cycleByBaseClass.TryAdd(baseClass, classifications[index].CycleCode!);
                }
            }
        }

        for (int index = 0; index < sets.Count; index++)
        {
            if (classifications[index].IsUnknown)
            {
                string baseClass = FetSectionNames.ExtractBaseClassName(sets[index]);
                if (baseClass.Length > 0
                    && cycleByBaseClass.TryGetValue(baseClass, out string? cycle))
                {
                    classifications[index] = FetCycleClassification.Known(cycle);
                }
            }
        }

        return classifications;
    }

    private static FetRowCycleClassification Aggregate(
        IReadOnlyList<string> sets,
        FetCycleClassification[] classifications)
    {
        var knownCycles = new List<string>();
        var signalCycles = new List<string>();
        foreach (FetCycleClassification classification in classifications)
        {
            if (classification.IsKnown
                && !knownCycles.Contains(classification.CycleCode!, StringComparer.OrdinalIgnoreCase))
            {
                knownCycles.Add(classification.CycleCode!);
            }

            foreach (string signal in classification.SignalCycles ?? [])
            {
                if (!signalCycles.Contains(signal, StringComparer.OrdinalIgnoreCase))
                {
                    signalCycles.Add(signal);
                }
            }
        }

        FetRowCycleStatus status =
            classifications.Any(classification => classification.IsConflict) || knownCycles.Count > 1
                ? FetRowCycleStatus.Conflict
                : classifications.Length == 0 || classifications.All(classification => classification.IsUnknown)
                    ? FetRowCycleStatus.Unknown
                    : classifications.Any(classification => classification.IsUnknown)
                        ? FetRowCycleStatus.Partial
                        : FetRowCycleStatus.Known;

        var studentSets = new List<FetStudentSetCycle>(sets.Count);
        for (int index = 0; index < sets.Count; index++)
        {
            studentSets.Add(new FetStudentSetCycle(
                sets[index],
                index < classifications.Length ? classifications[index] : FetCycleClassification.Unknown()));
        }

        return new FetRowCycleClassification(studentSets, status, knownCycles, signalCycles);
    }

    public static IEnumerable<string> ExtractClasses(ImportRow row) =>
        ExtractStudentSets(row).Select(FetSectionNames.ExtractBaseClassName).Where(text => text.Length > 0);

    public static string ReadText(ImportRow row, string key) =>
        row.Values.TryGetValue(key, out string? text) ? text?.Trim() ?? string.Empty : string.Empty;
}
