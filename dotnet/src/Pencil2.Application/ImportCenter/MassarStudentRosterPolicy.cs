using System.Text.RegularExpressions;
using Pencil2.Application.Levels;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter;

internal sealed record MassarStudentRosterRowDecision(
    ImportRow Row,
    string NormalizedCode,
    string? CycleCode,
    IReadOnlyList<string> SourceCycleConflicts,
    bool IsConflicting)
{
    public bool IsDestinationCycle { get; init; }
    public bool IsForeignCycle { get; init; }
}

internal sealed record MassarStudentRosterAnalysis(
    string? DestinationCycleCode,
    IReadOnlyList<MassarStudentRosterRowDecision> Rows,
    StudentRosterScopeSummary Scope,
    IReadOnlyList<string> FileCodes)
{
    public bool IsPureConfidentForeign =>
        Rows.Count > 0 && Rows.All(row => row.IsForeignCycle);
}

internal sealed record MassarStudentYearEvidence(
    string? SchoolYear,
    string Sheet,
    string RawValue);

internal sealed record MassarStudentInstitutionEvidence(
    string SchoolName,
    string NormalizedName,
    string Sheet);

/// <summary>
/// Typed validation payload for a Massar roster: the destination-cycle row
/// numbers derived purely from the staged rows and the destination cycle (no
/// database state). The pipeline scopes commit rows by these numbers and
/// <see cref="StudentsCommitter"/> re-checks them instead of re-analyzing;
/// the payload is re-derived by fresh validation inside the commit
/// transaction and is never carried from preview to commit.
/// </summary>
internal sealed record MassarStudentValidationPayload(
    IReadOnlySet<int> InScopeRowNumbers,
    StudentRosterScopeSummary Scope,
    IReadOnlyList<string> FileCodes) : IScopedValidationPayload;

internal static class MassarStudentRosterPolicy
{
    private static readonly Regex StudentCodeFormat =
        new(@"^[A-Za-z0-9\-_]{5,20}$", RegexOptions.Compiled);

    public static bool IsValidStudentCode(string code) => StudentCodeFormat.IsMatch(code);

    public static string? CanonicalizeCycle(string? cycleCode) =>
        EducationCycles.CanonicalizeCycleCode(cycleCode);

    public static bool CyclesMatch(string? left, string? right) =>
        EducationCycles.CyclesMatch(left, right);

    /// <summary>
    /// Builds the typed payload carried by a fresh roster validation: the
    /// destination-cycle row numbers, destination scope summary, and file codes
    /// from one <see cref="Analyze"/> pass (no second pass, no database state).
    /// </summary>
    public static MassarStudentValidationPayload ToValidationPayload(
        MassarStudentRosterAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        var inScope = new HashSet<int>(
            analysis.Rows
                .Where(row => row.IsDestinationCycle)
                .Select(row => row.Row.RowNumber));
        return new MassarStudentValidationPayload(inScope, analysis.Scope, analysis.FileCodes);
    }

    public static MassarStudentRosterAnalysis Analyze(
        IReadOnlyList<ImportRow> rows,
        string destinationCycleCode)
    {
        ArgumentNullException.ThrowIfNull(rows);
        string? destinationCycle = CanonicalizeCycle(destinationCycleCode);
        var provisional = rows
            .Select(row =>
            {
                (string? cycleCode, bool isConflicting) =
                    MassarStudentCycleClassifier.Classify(row);
                string? canonical = CanonicalizeCycle(cycleCode);
                return new
                {
                    Row = row,
                    Code = ImportNormalizer.NormalizeStudentCode(Value(row, "code")),
                    CycleCode = canonical,
                    IsConflicting = isConflicting || (cycleCode is not null && canonical is null),
                };
            })
            .ToList();

        var cyclesByCode = new Dictionary<string, HashSet<string>>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var row in provisional)
        {
            if (row.IsConflicting
                || row.CycleCode is null
                || !CycleCodes.IsKnown(row.CycleCode)
                || !IsValidStudentCode(row.Code))
            {
                continue;
            }

            if (!cyclesByCode.TryGetValue(row.Code, out HashSet<string>? cycles))
            {
                cycles = new HashSet<string>(StringComparer.Ordinal);
                cyclesByCode.Add(row.Code, cycles);
            }

            cycles.Add(row.CycleCode);
        }

        var decisions = new List<MassarStudentRosterRowDecision>(rows.Count);
        foreach (var row in provisional)
        {
            string[] sourceCycleConflicts =
                IsValidStudentCode(row.Code)
                && cyclesByCode.TryGetValue(row.Code, out HashSet<string>? assignedCycles)
                && assignedCycles.Count > 1
                    ? assignedCycles.Order(StringComparer.Ordinal).ToArray()
                    : [];
            bool isConflicting = row.IsConflicting || sourceCycleConflicts.Length > 0;
            bool isDestination = !isConflicting
                && row.CycleCode is not null
                && destinationCycle is not null
                && string.Equals(row.CycleCode, destinationCycle, StringComparison.Ordinal);
            bool isForeign = !isConflicting
                && row.CycleCode is not null
                && destinationCycle is not null
                && !isDestination;

            decisions.Add(new MassarStudentRosterRowDecision(
                row.Row,
                row.Code,
                row.CycleCode,
                sourceCycleConflicts,
                isConflicting)
            {
                IsDestinationCycle = isDestination,
                IsForeignCycle = isForeign,
            });
        }

        StudentRosterCycleExclusion[] exclusions = decisions
            .Where(row => row.IsForeignCycle)
            .GroupBy(row => row.CycleCode!, StringComparer.Ordinal)
            .Select(group => new StudentRosterCycleExclusion(
                group.Key,
                group.Count(),
                group.Select(row => RealSection(row.Row))
                    .Where(section => section.Length > 0)
                    .Distinct(StringComparer.Ordinal)
                    .Count()))
            .OrderBy(exclusion => exclusion.CycleCode, StringComparer.Ordinal)
            .ToArray();

        string[] fileCodes = decisions
            .Select(row => row.NormalizedCode)
            .Where(code => code.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToArray();
        return new MassarStudentRosterAnalysis(
            destinationCycle,
            decisions,
            new StudentRosterScopeSummary(exclusions),
            fileCodes);
    }

    public static IReadOnlyList<ImportRow> SelectEligibleRows(
        IReadOnlyList<ImportRow> rows,
        string destinationCycleCode) =>
        Analyze(rows, destinationCycleCode).Rows
            .Where(row => row.IsDestinationCycle)
            .Select(row => row.Row)
            .ToList();

    public static string? UniqueForeignCycle(MassarStudentRosterAnalysis analysis)
    {
        if (!analysis.IsPureConfidentForeign)
        {
            return null;
        }

        string[] cycles = analysis.Rows
            .Select(row => row.CycleCode!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return cycles.Length == 1 && CycleCodes.IsKnown(cycles[0])
            ? cycles[0]
            : null;
    }

    public static IReadOnlyList<MassarStudentYearEvidence> ReadYearEvidence(
        IReadOnlyList<ImportRow> rows,
        SheetMetadata? metadata = null)
    {
        var evidence = new List<MassarStudentYearEvidence>();
        foreach (ImportRow row in rows)
        {
            AddYearEvidence(row, "schoolYear", evidence);
            AddYearEvidence(row, "school_year", evidence);
            AddYearEvidence(row, "__sheet_year", evidence);
        }

        string metadataValue = ImportNormalizer.Text(metadata?.SchoolYear);
        if (metadataValue.Length > 0 && evidence.All(item => item.RawValue != metadataValue))
        {
            evidence.Add(new MassarStudentYearEvidence(
                ImportNormalizer.NormalizeSchoolYear(metadataValue),
                string.Empty,
                metadataValue));
        }

        return evidence
            .GroupBy(item => (Year: item.SchoolYear ?? item.RawValue, item.Sheet))
            .Select(group => group.First())
            .OrderBy(item => item.Sheet, StringComparer.Ordinal)
            .ThenBy(item => item.SchoolYear, StringComparer.Ordinal)
            .ToList();
    }

    public static string? SingleExplicitYear(IReadOnlyList<ImportRow> rows, SheetMetadata? metadata)
    {
        string?[] years = ReadYearEvidence(rows, metadata).Select(item => item.SchoolYear).Distinct().ToArray();
        return years.Length == 1 ? years[0] : null;
    }

    public static IReadOnlyList<MassarStudentInstitutionEvidence> ReadInstitutionEvidence(
        IReadOnlyList<ImportRow> rows,
        SheetMetadata? metadata = null)
    {
        var evidence = new List<MassarStudentInstitutionEvidence>();
        foreach (ImportRow row in rows)
        {
            AddInstitutionEvidence(row, "__sheet_school", evidence);
            AddInstitutionEvidence(row, "school_name", evidence);
            AddInstitutionEvidence(row, "schoolName", evidence);
        }

        string normalizedMetadataName =
            ImportNormalizer.NormalizeSchoolName(metadata?.SchoolName);
        if (normalizedMetadataName.Length > 0
            && evidence.All(item => item.NormalizedName != normalizedMetadataName))
        {
            evidence.Add(new MassarStudentInstitutionEvidence(
                ImportNormalizer.Text(metadata!.SchoolName),
                normalizedMetadataName,
                string.Empty));
        }

        return evidence
            .GroupBy(
                item => (item.Sheet, item.NormalizedName),
                EqualityComparer<(string Sheet, string NormalizedName)>.Default)
            .Select(group => group.First())
            .OrderBy(item => item.Sheet, StringComparer.Ordinal)
            .ThenBy(item => item.NormalizedName, StringComparer.Ordinal)
            .ToList();
    }

    public static string RowLocation(ImportRow row)
    {
        string sheet = ImportNormalizer.Text(Value(row, "__sheet"));
        string actual = ImportNormalizer.Text(Value(row, "__source_row"));
        if (sheet.Length > 0 && actual.Length > 0)
        {
            return $"الورقة «{sheet}»، السطر {actual}";
        }

        if (sheet.Length > 0)
        {
            return $"الورقة «{sheet}»";
        }

        if (actual.Length > 0)
        {
            return $"السطر {actual}";
        }

        return $"الصف {row.RowNumber}";
    }

    private static void AddYearEvidence(
        ImportRow row,
        string key,
        List<MassarStudentYearEvidence> evidence)
    {
        string raw = ImportNormalizer.Text(Value(row, key));
        if (raw.Length > 0)
        {
            evidence.Add(new MassarStudentYearEvidence(
                ImportNormalizer.NormalizeSchoolYear(raw),
                ImportNormalizer.Text(Value(row, "__sheet")),
                raw));
        }
    }

    private static void AddInstitutionEvidence(
        ImportRow row,
        string key,
        List<MassarStudentInstitutionEvidence> evidence)
    {
        string raw = ImportNormalizer.Text(Value(row, key));
        string normalized = ImportNormalizer.NormalizeSchoolName(raw);
        if (normalized.Length > 0)
        {
            evidence.Add(new MassarStudentInstitutionEvidence(
                raw,
                normalized,
                ImportNormalizer.Text(Value(row, "__sheet"))));
        }
    }

    public static string? PlacementValue(ImportRow row, string key) =>
        string.Equals(Value(row, $"__{key}_from_sheet_name"), "true", StringComparison.OrdinalIgnoreCase)
            ? null
            : Value(row, key);

    public static string RealSection(ImportRow row) => ImportNormalizer.NormalizeKey(PlacementValue(row, "section"));

    private static string? Value(ImportRow row, string key)
    {
        if (row.Values.TryGetValue(key, out string? value))
        {
            return value;
        }

        foreach ((string currentKey, string? currentValue) in row.Values)
        {
            if (string.Equals(currentKey, key, StringComparison.OrdinalIgnoreCase))
            {
                return currentValue;
            }
        }

        return null;
    }
}
