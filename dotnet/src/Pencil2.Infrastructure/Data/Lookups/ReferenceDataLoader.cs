// Task 2: embedded reference-data CSVs are the official seed source for stage
// rules (coefficients, exam counts, subject weights). Every row carries the
// provenance document it was transcribed from; the loader validates every row
// against the lookup seed catalogs and fails loudly, never skipping a row.

using System.Globalization;
using System.Reflection;
using System.Text;
using Pencil2.Domain.Grading;

namespace Pencil2.Infrastructure.Data.Lookups;

public sealed record LevelSeedRow(string CycleCode, string LevelCode, string LabelAr, int SortOrder, bool IsWildcard);

public sealed record StreamSeedRow(string CycleCode, string StreamCode, string LabelAr, bool IsWildcard);

public sealed record CoefficientSeed(
    string CycleCode,
    string LevelCode,
    string StreamCode,
    string SubjectCode,
    int Coefficient,
    string Provenance);

public sealed record SubjectWeightSeed(
    string CycleCode,
    string LevelCode,
    string SubjectCode,
    int ExamWeightBps,
    int ActivityWeightBps,
    string Provenance);

public sealed record ExamCountSeed(
    string CycleCode,
    string LevelCode,
    string SubjectCode,
    int ExamCount,
    string Provenance);

public sealed record ReferenceDataSnapshot(
    IReadOnlyList<LevelSeedRow> Levels,
    IReadOnlyList<StreamSeedRow> Streams,
    IReadOnlyList<CoefficientSeed> Coefficients,
    IReadOnlyList<SubjectWeightSeed> Weights,
    IReadOnlyList<ExamCountSeed> ExamCounts,
    int SeedVersion,
    IReadOnlyList<string> ProvenanceDocuments);

/// <summary>A malformed or invalid reference-data row, identified by file and 1-based line.</summary>
public sealed class ReferenceDataException : Exception
{
    public ReferenceDataException(string sourceName, int lineNumber, string message)
        : base($"{sourceName}:{lineNumber}: {message}")
    {
        SourceName = sourceName;
        LineNumber = lineNumber;
    }

    public string SourceName { get; }

    public int LineNumber { get; }
}

/// <summary>
/// Reads the embedded <c>reference-data/*.csv</c> files into a validated
/// <see cref="ReferenceDataSnapshot"/>. <see cref="SeedVersion"/> mirrors
/// <see cref="LookupSeedData.SeedVersion"/> so a content bump has one switch.
/// </summary>
public static class ReferenceDataLoader
{
    private const string LevelsFile = "levels.csv";
    private const string StreamsFile = "streams.csv";
    private const string CoefficientsFile = "coefficients.csv";
    private const string WeightsFile = "weights.csv";
    private const string ExamCountsFile = "exam-counts.csv";
    private const string ReferenceDataMarker = "reference-data.";

    private static readonly string[] RequiredFiles =
        [LevelsFile, StreamsFile, CoefficientsFile, WeightsFile, ExamCountsFile];

    private static readonly char[] PathSeparators = ['/', '\\'];

    private static readonly string[] LevelHeader =
        ["cycle_code", "level_code", "label_ar", "sort_order", "is_wildcard"];

    private static readonly string[] StreamHeader =
        ["cycle_code", "stream_code", "label_ar", "is_wildcard"];

    private static readonly string[] CoefficientHeader =
        ["cycle_code", "level_code", "stream_code", "subject_code", "coefficient", "provenance"];

    private static readonly string[] WeightHeader =
        ["cycle_code", "level_code", "subject_code", "exam_weight_bps", "activity_weight_bps", "provenance"];

    private static readonly string[] ExamCountHeader =
        ["cycle_code", "level_code", "subject_code", "exam_count", "provenance"];

    private static readonly Lazy<ReferenceDataSnapshot> Cached = new(LoadCore);

    /// <summary>Seed content version; the single bump point shared with the lookup seeder.</summary>
    public static int SeedVersion => LookupSeedData.SeedVersion;

    /// <summary>The validated snapshot from the embedded CSV resources (cached).</summary>
    public static ReferenceDataSnapshot Load() => Cached.Value;

    /// <summary>
    /// Parses and validates an explicit set of CSV sources. Pure and testable: no
    /// embedded resources are read. Source names may be bare file names, paths, or
    /// manifest resource names ending in <c>reference-data.&lt;file&gt;</c>.
    /// </summary>
    public static ReferenceDataSnapshot Parse(IEnumerable<(string Name, string Text)> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);

        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string name, string text) in sources)
        {
            string file = NormalizeSourceName(name);
            if (!files.TryAdd(file, text ?? string.Empty))
            {
                throw new ReferenceDataException(file, 0, "duplicate CSV source");
            }
        }

        foreach (string required in RequiredFiles)
        {
            if (!files.ContainsKey(required))
            {
                throw new ReferenceDataException(required, 0, "missing required CSV source");
            }
        }

        // levels.csv / streams.csv are the single source of the national structure
        // (LookupSeedData projects them); rule rows are checked against them.
        List<LevelSeedRow> levels = ParseLevels(files[LevelsFile]);
        List<StreamSeedRow> streams = ParseStreams(files[StreamsFile], levels);
        HashSet<(string CycleCode, string LevelCode)> levelKeys = levels
            .Select(level => (level.CycleCode, level.LevelCode))
            .ToHashSet();
        HashSet<(string CycleCode, string StreamCode)> streamKeys = streams
            .Select(stream => (stream.CycleCode, stream.StreamCode))
            .ToHashSet();
        List<CoefficientSeed> coefficients =
            ParseCoefficients(files[CoefficientsFile], levelKeys, streamKeys);
        List<SubjectWeightSeed> weights = ParseWeights(files[WeightsFile], levelKeys);
        List<ExamCountSeed> examCounts = ParseExamCounts(files[ExamCountsFile], levelKeys);

        return new ReferenceDataSnapshot(
            levels,
            streams,
            coefficients,
            weights,
            examCounts,
            SeedVersion,
            BuildProvenanceDocuments(coefficients, weights, examCounts));
    }

    private static ReferenceDataSnapshot LoadCore()
    {
        Assembly assembly = typeof(ReferenceDataLoader).Assembly;
        string[] resourceNames = assembly.GetManifestResourceNames();
        var sources = new List<(string Name, string Text)>(RequiredFiles.Length);
        foreach (string file in RequiredFiles)
        {
            string? resourceName = resourceNames
                .FirstOrDefault(name => name.EndsWith("." + file, StringComparison.Ordinal));
            if (resourceName is null)
            {
                throw new ReferenceDataException(file, 0, "embedded resource is missing");
            }

            using Stream stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new ReferenceDataException(file, 0, "embedded resource is unreadable");
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            sources.Add((file, reader.ReadToEnd()));
        }

        return Parse(sources);
    }

    private static List<LevelSeedRow> ParseLevels(string text)
    {
        List<(int LineNumber, string[] Fields)> rows = ReadDataRows(LevelsFile, text, LevelHeader);
        var result = new List<LevelSeedRow>(rows.Count);
        var keys = new HashSet<(string CycleCode, string LevelCode)>();
        foreach ((int line, string[] fields) in rows)
        {
            string cycle = RequireKnownCycle(LevelsFile, line, fields[0]);
            string level = Require(LevelsFile, line, fields[1], "level_code");
            string label = Require(LevelsFile, line, fields[2], "label_ar");
            int sortOrder = ParseInt(LevelsFile, line, fields[3], "sort_order");
            bool isWildcard = ParseBool(LevelsFile, line, fields[4], "is_wildcard");
            RequireWildcardFlag(LevelsFile, line, level, isWildcard);
            if (!keys.Add((cycle, level)))
            {
                throw new ReferenceDataException(LevelsFile, line, $"duplicate level key ({cycle}, {level})");
            }

            result.Add(new LevelSeedRow(cycle, level, label, sortOrder, isWildcard));
        }

        return result;
    }

    private static List<StreamSeedRow> ParseStreams(string text, IReadOnlyList<LevelSeedRow> levels)
    {
        List<(int LineNumber, string[] Fields)> rows = ReadDataRows(StreamsFile, text, StreamHeader);
        var result = new List<StreamSeedRow>(rows.Count);
        var keys = new HashSet<(string CycleCode, string StreamCode)>();
        foreach ((int line, string[] fields) in rows)
        {
            string cycle = RequireKnownCycle(StreamsFile, line, fields[0]);
            string stream = Require(StreamsFile, line, fields[1], "stream_code");
            string label = Require(StreamsFile, line, fields[2], "label_ar");
            bool isWildcard = ParseBool(StreamsFile, line, fields[3], "is_wildcard");
            RequireWildcardFlag(StreamsFile, line, stream, isWildcard);
            if (!keys.Add((cycle, stream)))
            {
                throw new ReferenceDataException(StreamsFile, line, $"duplicate stream key ({cycle}, {stream})");
            }

            // Qualifiant streams are resolved to their level by code prefix
            // (BranchDetection: TCS → TC, 2BACSP → 2BAC), so each must start with one.
            if (cycle == CycleCodes.Qualifiant
                && !isWildcard
                && !levels.Any(level => level.CycleCode == cycle
                    && !level.IsWildcard
                    && stream.StartsWith(level.LevelCode, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ReferenceDataException(
                    StreamsFile, line, $"stream_code '{stream}' does not start with any {cycle} level_code");
            }

            result.Add(new StreamSeedRow(cycle, stream, label, isWildcard));
        }

        return result;
    }

    /// <summary>'*' is the rule sentinel: is_wildcard must be true for it and false for every real code.</summary>
    private static void RequireWildcardFlag(string sourceName, int lineNumber, string code, bool isWildcard)
    {
        bool isSentinel = code == LookupSeedData.WildcardCode;
        if (isSentinel != isWildcard)
        {
            throw new ReferenceDataException(
                sourceName,
                lineNumber,
                $"is_wildcard must be {(isSentinel ? "true" : "false")} for code '{code}'");
        }
    }

    private static List<CoefficientSeed> ParseCoefficients(
        string text,
        HashSet<(string CycleCode, string LevelCode)> levelKeys,
        HashSet<(string CycleCode, string StreamCode)> streamKeys)
    {
        List<(int LineNumber, string[] Fields)> rows =
            ReadDataRows(CoefficientsFile, text, CoefficientHeader);
        var result = new List<CoefficientSeed>(rows.Count);
        var keys = new HashSet<(string CycleCode, string LevelCode, string StreamCode, string SubjectCode)>();
        foreach ((int line, string[] fields) in rows)
        {
            string cycle = RequireKnownCycle(CoefficientsFile, line, fields[0]);
            string level = Require(CoefficientsFile, line, fields[1], "level_code");
            if (!levelKeys.Contains((cycle, level)))
            {
                throw new ReferenceDataException(
                    CoefficientsFile, line, $"unknown level_code '{level}' for cycle '{cycle}'");
            }

            string stream = Require(CoefficientsFile, line, fields[2], "stream_code");
            if (!streamKeys.Contains((cycle, stream)))
            {
                throw new ReferenceDataException(
                    CoefficientsFile, line, $"unknown stream_code '{stream}' for cycle '{cycle}'");
            }

            // Qualifiant stream codes carry their level prefix (TCS → TC, 2BACSP → 2BAC);
            // the same guard the write service applies to local corrections.
            if (cycle == CycleCodes.Qualifiant
                && level != LookupSeedData.WildcardCode
                && stream != LookupSeedData.WildcardCode
                && !stream.StartsWith(level, StringComparison.OrdinalIgnoreCase))
            {
                throw new ReferenceDataException(
                    CoefficientsFile, line, $"stream_code '{stream}' does not belong to level_code '{level}'");
            }

            string subject = ResolveSubject(CoefficientsFile, line, fields[3]);
            int coefficient = ParseInt(CoefficientsFile, line, fields[4], "coefficient", 1, 20);
            string provenance = Require(CoefficientsFile, line, fields[5], "provenance");
            if (!keys.Add((cycle, level, stream, subject)))
            {
                throw new ReferenceDataException(
                    CoefficientsFile,
                    line,
                    $"duplicate coefficient key ({cycle}, {level}, {stream}, {subject})");
            }

            result.Add(new CoefficientSeed(cycle, level, stream, subject, coefficient, provenance));
        }

        return result;
    }

    private static List<SubjectWeightSeed> ParseWeights(
        string text,
        HashSet<(string CycleCode, string LevelCode)> levelKeys)
    {
        List<(int LineNumber, string[] Fields)> rows = ReadDataRows(WeightsFile, text, WeightHeader);
        var result = new List<SubjectWeightSeed>(rows.Count);
        var keys = new HashSet<(string CycleCode, string LevelCode, string SubjectCode)>();
        foreach ((int line, string[] fields) in rows)
        {
            string cycle = RequireKnownCycle(WeightsFile, line, fields[0]);
            string level = Require(WeightsFile, line, fields[1], "level_code");
            if (!levelKeys.Contains((cycle, level)))
            {
                throw new ReferenceDataException(
                    WeightsFile, line, $"unknown level_code '{level}' for cycle '{cycle}'");
            }

            string subject = ResolveSubject(WeightsFile, line, fields[2]);
            int examWeight = ParseInt(WeightsFile, line, fields[3], "exam_weight_bps", 0, 10000);
            int activityWeight = ParseInt(WeightsFile, line, fields[4], "activity_weight_bps", 0, 10000);
            if (examWeight + activityWeight != 10000)
            {
                throw new ReferenceDataException(
                    WeightsFile,
                    line,
                    $"exam_weight_bps + activity_weight_bps must equal 10000, got {examWeight + activityWeight} "
                        + $"({examWeight}/{activityWeight})");
            }

            string provenance = Require(WeightsFile, line, fields[5], "provenance");
            if (!keys.Add((cycle, level, subject)))
            {
                throw new ReferenceDataException(
                    WeightsFile, line, $"duplicate weight key ({cycle}, {level}, {subject})");
            }

            result.Add(new SubjectWeightSeed(cycle, level, subject, examWeight, activityWeight, provenance));
        }

        return result;
    }

    private static List<ExamCountSeed> ParseExamCounts(
        string text,
        HashSet<(string CycleCode, string LevelCode)> levelKeys)
    {
        List<(int LineNumber, string[] Fields)> rows =
            ReadDataRows(ExamCountsFile, text, ExamCountHeader);
        var result = new List<ExamCountSeed>(rows.Count);
        var keys = new HashSet<(string CycleCode, string LevelCode, string SubjectCode)>();
        foreach ((int line, string[] fields) in rows)
        {
            string cycle = RequireKnownCycle(ExamCountsFile, line, fields[0]);
            string level = Require(ExamCountsFile, line, fields[1], "level_code");
            if (!levelKeys.Contains((cycle, level)))
            {
                throw new ReferenceDataException(
                    ExamCountsFile, line, $"unknown level_code '{level}' for cycle '{cycle}'");
            }

            string subject = ResolveSubject(ExamCountsFile, line, fields[2]);
            int examCount = ParseInt(ExamCountsFile, line, fields[3], "exam_count", 1, 12);
            string provenance = Require(ExamCountsFile, line, fields[4], "provenance");
            if (!keys.Add((cycle, level, subject)))
            {
                throw new ReferenceDataException(
                    ExamCountsFile, line, $"duplicate exam-count key ({cycle}, {level}, {subject})");
            }

            result.Add(new ExamCountSeed(cycle, level, subject, examCount, provenance));
        }

        return result;
    }

    private static string[] BuildProvenanceDocuments(
        IEnumerable<CoefficientSeed> coefficients,
        IEnumerable<SubjectWeightSeed> weights,
        IEnumerable<ExamCountSeed> examCounts) =>
        coefficients.Select(row => row.Provenance)
            .Concat(weights.Select(row => row.Provenance))
            .Concat(examCounts.Select(row => row.Provenance))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(document => document, StringComparer.Ordinal)
            .ToArray();

    private static List<(int LineNumber, string[] Fields)> ReadDataRows(
        string sourceName,
        string text,
        string[] expectedHeader)
    {
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        var rows = new List<(int LineNumber, string[] Fields)>();
        bool headerRead = false;
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index];
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            int lineNumber = index + 1;
            string[] fields = SplitFields(sourceName, lineNumber, line);
            if (!headerRead)
            {
                if (fields.Length != expectedHeader.Length
                    || !fields.SequenceEqual(expectedHeader, StringComparer.Ordinal))
                {
                    throw new ReferenceDataException(
                        sourceName,
                        lineNumber,
                        $"header must be '{string.Join(",", expectedHeader)}', got '{string.Join(",", fields)}'");
                }

                headerRead = true;
                continue;
            }

            if (fields.Length != expectedHeader.Length)
            {
                throw new ReferenceDataException(
                    sourceName,
                    lineNumber,
                    $"expected {expectedHeader.Length} columns, got {fields.Length}: '{line}'");
            }

            rows.Add((lineNumber, fields));
        }

        if (!headerRead)
        {
            throw new ReferenceDataException(sourceName, 1, "header row is missing");
        }

        return rows;
    }

    private static string[] SplitFields(string sourceName, int lineNumber, string line)
    {
        var fields = new List<string>();
        var cell = new StringBuilder();
        bool inQuotes = false;
        for (int index = 0; index < line.Length; index++)
        {
            char current = line[index];
            if (inQuotes)
            {
                if (current == '"')
                {
                    if (index + 1 < line.Length && line[index + 1] == '"')
                    {
                        cell.Append('"');
                        index++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    cell.Append(current);
                }
            }
            else if (current == '"')
            {
                inQuotes = true;
            }
            else if (current == ',')
            {
                fields.Add(CleanField(cell));
                cell.Clear();
            }
            else
            {
                cell.Append(current);
            }
        }

        if (inQuotes)
        {
            throw new ReferenceDataException(sourceName, lineNumber, $"unterminated quoted field in '{line}'");
        }

        fields.Add(CleanField(cell));
        return fields.ToArray();
    }

    private static string CleanField(StringBuilder cell)
    {
        string value = cell.ToString().Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            value = value[1..^1].Trim();
        }

        return value;
    }

    private static string RequireKnownCycle(string sourceName, int lineNumber, string raw)
    {
        string cycle = Require(sourceName, lineNumber, raw, "cycle_code");
        if (!CycleCodes.IsKnown(cycle))
        {
            throw new ReferenceDataException(sourceName, lineNumber, $"unknown cycle_code '{cycle}'");
        }

        return cycle;
    }

    private static string Require(string sourceName, int lineNumber, string raw, string field)
    {
        string value = raw.Trim();
        if (value.Length == 0)
        {
            throw new ReferenceDataException(sourceName, lineNumber, $"{field} must not be empty");
        }

        return value;
    }

    private static string ResolveSubject(string sourceName, int lineNumber, string raw)
    {
        string value = raw.Trim();
        string? code = SubjectCatalog.ResolveCode(value);
        if (code is null)
        {
            throw new ReferenceDataException(sourceName, lineNumber, $"unknown subject_code '{value}'");
        }

        return code;
    }

    private static int ParseInt(string sourceName, int lineNumber, string raw, string field)
    {
        string value = raw.Trim();
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            throw new ReferenceDataException(
                sourceName, lineNumber, $"{field} must be an integer, got '{value}'");
        }

        return parsed;
    }

    private static int ParseInt(string sourceName, int lineNumber, string raw, string field, int min, int max)
    {
        int parsed = ParseInt(sourceName, lineNumber, raw, field);
        if (parsed < min || parsed > max)
        {
            throw new ReferenceDataException(
                sourceName, lineNumber, $"{field} must be between {min} and {max}, got '{parsed}'");
        }

        return parsed;
    }

    private static bool ParseBool(string sourceName, int lineNumber, string raw, string field)
    {
        string value = raw.Trim();
        return value switch
        {
            "true" => true,
            "false" => false,
            _ => throw new ReferenceDataException(
                sourceName, lineNumber, $"{field} must be 'true' or 'false', got '{value}'"),
        };
    }

    private static string NormalizeSourceName(string name)
    {
        string trimmed = name.Trim();
        int marker = trimmed.LastIndexOf(ReferenceDataMarker, StringComparison.Ordinal);
        if (marker >= 0)
        {
            trimmed = trimmed[(marker + ReferenceDataMarker.Length)..];
        }
        else
        {
            int separator = trimmed.LastIndexOfAny(PathSeparators);
            if (separator >= 0)
            {
                trimmed = trimmed[(separator + 1)..];
            }
        }

        if (trimmed.Length == 0)
        {
            throw new ReferenceDataException("(unknown)", 0, "CSV source name is empty");
        }

        return trimmed;
    }
}
