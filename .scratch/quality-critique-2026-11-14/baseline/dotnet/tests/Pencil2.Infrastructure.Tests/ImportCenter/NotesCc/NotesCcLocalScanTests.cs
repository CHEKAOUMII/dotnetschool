// Pencil2 — local-only audit of a real NotesCC export folder (design §11, task 11.1).
// The folder is supplied through PENCIL2_NOTESCC_SCAN_DIR so no real export is
// referenced from the repository. Only aggregate counts and Massar subject/marker
// codes are printed: file names, student names, student codes and birth dates never
// leave ReadFileAsync, which returns facts rather than rows or metadata.
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Infrastructure.Tests.ImportCenter.NotesCc;

public sealed class NotesCcLocalScanTests
{
    private const string FolderVariable = "PENCIL2_NOTESCC_SCAN_DIR";
    private const string JustifiedAbsence = "مبرر";
    private const int MaxParallelFiles = 4;

    private readonly ITestOutputHelper _output;

    public NotesCcLocalScanTests(ITestOutputHelper output) => _output = output;

    [Fact]
    [Trait("Category", "Local")]
    public async Task ScanRealExportFolder()
    {
        string? folder = Environment.GetEnvironmentVariable(FolderVariable);
        if (string.IsNullOrWhiteSpace(folder))
        {
            _output.WriteLine($"{FolderVariable} is not set; the local NotesCC scan was skipped.");
            return;
        }

        Assert.True(
            Directory.Exists(folder),
            $"{FolderVariable} is set but does not point to an existing folder.");

        string[] files = Directory
            .EnumerateFiles(folder, "*.xlsx", SearchOption.TopDirectoryOnly)
            .Where(path => !Path.GetFileName(path).StartsWith("~$", StringComparison.Ordinal))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var facts = new FileFacts[files.Length];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, files.Length),
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelFiles },
            async (index, ct) =>
            {
                facts[index] = await ReadFileAsync(files[index], ct).ConfigureAwait(false);
            });

        ScanSummary summary = ScanSummary.From(facts);
        summary.WriteTo(_output);

        Assert.NotEmpty(files);
        Assert.True(summary.ReadFiles > 0, "The scan did not read a single NotesCC workbook.");
    }

    /// <summary>
    /// Reads one workbook and keeps only codes and counts. The metadata dictionary
    /// and the student rows are local to this method so PII cannot leak into the
    /// report even by accident.
    /// </summary>
    private static async Task<FileFacts> ReadFileAsync(string path, CancellationToken ct)
    {
        ImportReadResult result;
        try
        {
            result = await new NotesCcReader().ReadWithMetadataAsync(path, ct).ConfigureAwait(false);
        }
        catch (ImportTemplateException)
        {
            return FileFacts.Failed("TEMPLATE_UNKNOWN");
        }
        catch (InvalidDataException)
        {
            return FileFacts.Failed("INVALID_DATA");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The type is diagnostic; the message may contain a path or a cell value.
            return FileFacts.Failed(ex.GetType().Name);
        }

        IReadOnlyDictionary<string, string?> metadata = result.Metadata;
        NotesCcSubjectResolution subject = NotesCcSubjectResolver.Resolve(metadata);
        NotesCcCycleResolution cycle = NotesCcCycle.Resolve(
            Value(metadata, NotesCcMetadataKeys.LevelCode),
            Value(metadata, NotesCcMetadataKeys.LevelLabel));
        string? semester = NotesCcSemester.Resolve(Value(metadata, NotesCcMetadataKeys.Session));
        NotesCcYearResolution year = NotesCcYear.Resolve(
            Value(metadata, NotesCcMetadataKeys.YearLabel),
            Value(metadata, NotesCcMetadataKeys.YearId));
        string teachingType = ImportNormalizer.ToLatinDigits(
            Value(metadata, NotesCcMetadataKeys.TeachingType)).Trim();
        string? schoolCode = Value(metadata, NotesCcMetadataKeys.SchoolCode);

        IReadOnlyList<NotesCcAssessmentColumn> columns =
            NotesCcMetadata.ReadAssessmentColumns(metadata);
        var markers = columns
            .Select(column => column.Marker)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var activeAssessments = columns
            .Select(column => NotesCcAssessments.ResolveMarker(column.Marker))
            .Where(assessment => assessment is not null && !assessment.IsIgnored)
            .Select(assessment => assessment!)
            .DistinctBy(assessment => assessment.Code)
            .ToList();
        bool unknownMarker = markers.Any(marker => NotesCcAssessments.ResolveMarker(marker) is null);

        int markCells = 0;
        int justifiedCells = 0;
        int emptyCells = 0;
        int otherAbsenceCells = 0;
        int spaceAbsenceCells = 0;
        int invalidMarkCells = 0;
        int markAndAbsenceCells = 0;

        foreach (ImportRow row in result.Rows)
        {
            foreach (NotesCcAssessment assessment in activeAssessments)
            {
                string? mark = RowValue(row, $"mark.{assessment.Code}");
                string? absence = RowValue(row, $"absence.{assessment.Code}");
                bool hasMark = !string.IsNullOrWhiteSpace(mark);
                bool hasAbsence = !string.IsNullOrWhiteSpace(absence);
                bool isJustified = hasAbsence
                    && string.Equals(
                        ImportNormalizer.NormalizeKey(absence),
                        ImportNormalizer.NormalizeKey(JustifiedAbsence),
                        StringComparison.Ordinal);

                if (hasMark)
                {
                    markCells++;
                }

                if (isJustified)
                {
                    justifiedCells++;
                }

                if (!hasMark && !hasAbsence)
                {
                    emptyCells++;
                }

                if (!hasMark && hasAbsence && !isJustified)
                {
                    otherAbsenceCells++;
                }

                if (absence is " ")
                {
                    spaceAbsenceCells++;
                }

                if (hasMark && hasAbsence)
                {
                    markAndAbsenceCells++;
                }

                if (row.Values.ContainsKey($"mark.{assessment.Code}.raw"))
                {
                    invalidMarkCells++;
                }
            }
        }

        // Use the file's own destination for the consistency pass, so year and cycle
        // mismatches do not mask the checks this scan is meant to audit. Placeholders
        // keep the NotesCC branch reachable when a cell is unreadable; preflight then
        // reports the missing/unknown check itself.
        var context = new ImportContext(
            SchoolYear: year.SchoolYear ?? "1900/1901",
            InstitutionCode: schoolCode ?? string.Empty,
            CycleCode: cycle.CycleCode ?? CycleCodes.Qualifiant,
            ActorUserId: 0);
        var sheetMetadata = new SheetMetadata(
            Value(metadata, NotesCcMetadataKeys.SchoolName) ?? string.Empty,
            Value(metadata, NotesCcMetadataKeys.LevelLabel) ?? string.Empty,
            Value(metadata, NotesCcMetadataKeys.Section) ?? string.Empty,
            Value(metadata, NotesCcMetadataKeys.YearLabel) ?? string.Empty)
        {
            Extra = metadata,
        };
        PreflightResult preflight = ImportPreflight.Evaluate(
            ImportKind.Grades,
            path,
            context,
            sheetMetadata,
            result.Rows);

        return new FileFacts(
            ReadOk: true,
            Failure: null,
            K5Code: K5Label(Value(metadata, NotesCcMetadataKeys.SubjectCode)),
            SubjectCode: subject.Code,
            SubjectSource: subject.Code is null
                ? null
                : NotesCcSubjectResolver.ResolveK5(Value(metadata, NotesCcMetadataKeys.SubjectCode)) is not null
                    ? "k5"
                    : "label",
            SubjectLabelMismatch: subject.LabelMismatch,
            CyclePrefix: CyclePrefixLabel(cycle.Prefix),
            CycleCode: cycle.CycleCode,
            CycleLabelMismatch: cycle.LabelMismatch,
            Semester: semester,
            YearResolved: year.SchoolYear is not null,
            YearIdMatches: year.YearIdMatches,
            TeachingType: teachingType,
            HasSchoolCode: schoolCode is not null,
            Markers: markers,
            Assessments: activeAssessments.Select(assessment => assessment.Code).ToList(),
            UnknownMarker: unknownMarker,
            Rows: result.Rows.Count,
            MarkCells: markCells,
            JustifiedCells: justifiedCells,
            EmptyCells: emptyCells,
            OtherAbsenceCells: otherAbsenceCells,
            SpaceAbsenceCells: spaceAbsenceCells,
            InvalidMarkCells: invalidMarkCells,
            MarkAndAbsenceCells: markAndAbsenceCells,
            Blocked: preflight.IsBlocked,
            ReviewOnly: preflight.RequiresReview && !preflight.IsBlocked,
            SwitchSuggested: preflight.Switch is not null,
            BlockCodes: preflight.BlockingChecks
                .Select(check => check.Code ?? check.Key)
                .ToList(),
            WarningCodes: preflight.WarningChecks
                .Select(check => check.Code ?? check.Key)
                .ToList());
    }

    private static string? Value(IReadOnlyDictionary<string, string?> metadata, string key) =>
        metadata.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    /// <summary>
    /// Prints only a code-shaped K5. A malformed cell is bucketed as
    /// <c>invalid</c> instead of echoing arbitrary cell text into the report.
    /// </summary>
    private static string K5Label(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "none";
        }

        string text = raw.Trim().Trim('#').Trim();
        return text.Length is > 0 and <= 4 && text.All(char.IsAsciiDigit)
            ? $"#{text.PadLeft(4, '0')}#"
            : "invalid";
    }

    private static string CyclePrefixLabel(string prefix) =>
        prefix is NotesCcCycle.CollegialPrefix or NotesCcCycle.QualifiantPrefix
            ? prefix
            : prefix.Length == 0
                ? "none"
                : "other";

    private static string? RowValue(ImportRow row, string key) =>
        row.Values.TryGetValue(key, out string? value) ? value : null;

    private sealed record FileFacts(
        bool ReadOk,
        string? Failure,
        string K5Code,
        string? SubjectCode,
        string? SubjectSource,
        bool SubjectLabelMismatch,
        string CyclePrefix,
        string? CycleCode,
        bool CycleLabelMismatch,
        string? Semester,
        bool YearResolved,
        bool? YearIdMatches,
        string TeachingType,
        bool HasSchoolCode,
        IReadOnlyList<string> Markers,
        IReadOnlyList<string> Assessments,
        bool UnknownMarker,
        int Rows,
        int MarkCells,
        int JustifiedCells,
        int EmptyCells,
        int OtherAbsenceCells,
        int SpaceAbsenceCells,
        int InvalidMarkCells,
        int MarkAndAbsenceCells,
        bool Blocked,
        bool ReviewOnly,
        bool SwitchSuggested,
        IReadOnlyList<string> BlockCodes,
        IReadOnlyList<string> WarningCodes)
    {
        public static FileFacts Failed(string failure) =>
            new(
                ReadOk: false,
                Failure: failure,
                K5Code: "none",
                SubjectCode: null,
                SubjectSource: null,
                SubjectLabelMismatch: false,
                CyclePrefix: "none",
                CycleCode: null,
                CycleLabelMismatch: false,
                Semester: null,
                YearResolved: false,
                YearIdMatches: null,
                TeachingType: string.Empty,
                HasSchoolCode: false,
                Markers: Array.Empty<string>(),
                Assessments: Array.Empty<string>(),
                UnknownMarker: false,
                Rows: 0,
                MarkCells: 0,
                JustifiedCells: 0,
                EmptyCells: 0,
                OtherAbsenceCells: 0,
                SpaceAbsenceCells: 0,
                InvalidMarkCells: 0,
                MarkAndAbsenceCells: 0,
                Blocked: false,
                ReviewOnly: false,
                SwitchSuggested: false,
                BlockCodes: Array.Empty<string>(),
                WarningCodes: Array.Empty<string>());
    }

    /// <summary>Aggregate report. Every value is a count or a Massar/subject code.</summary>
    private sealed class ScanSummary
    {
        public int Files { get; private init; }
        public int ReadFiles { get; private init; }
        public IReadOnlyDictionary<string, int> Failures { get; private init; } = Empty;
        public int Rows { get; private init; }
        public int MinRows { get; private init; }
        public int MaxRows { get; private init; }
        public int ZeroRowFiles { get; private init; }
        public IReadOnlyDictionary<string, int> K5Codes { get; private init; } = Empty;
        public IReadOnlyDictionary<string, int> SubjectCodes { get; private init; } = Empty;
        public IReadOnlyDictionary<string, int> SubjectSources { get; private init; } = Empty;
        public int SubjectUnresolved { get; private init; }
        public int SubjectLabelMismatch { get; private init; }
        public IReadOnlyDictionary<string, int> Cycles { get; private init; } = Empty;
        public IReadOnlyDictionary<string, int> CyclePrefixes { get; private init; } = Empty;
        public int CycleLabelMismatch { get; private init; }
        public IReadOnlyDictionary<string, int> Semesters { get; private init; } = Empty;
        public int YearsResolved { get; private init; }
        public int YearsUnresolved { get; private init; }
        public IReadOnlyDictionary<string, int> YearIdStates { get; private init; } = Empty;
        public IReadOnlyDictionary<string, int> TeachingTypes { get; private init; } = Empty;
        public int SchoolCodeMissing { get; private init; }
        public IReadOnlyDictionary<string, int> Markers { get; private init; } = Empty;
        public int UnknownMarkerFiles { get; private init; }
        public IReadOnlyDictionary<string, int> Assessments { get; private init; } = Empty;
        public int MarkCells { get; private init; }
        public int JustifiedCells { get; private init; }
        public int EmptyCells { get; private init; }
        public int OtherAbsenceCells { get; private init; }
        public int SpaceAbsenceCells { get; private init; }
        public int InvalidMarkCells { get; private init; }
        public int MarkAndAbsenceCells { get; private init; }
        public int BlockedFiles { get; private init; }
        public int ReviewFiles { get; private init; }
        public int CleanFiles { get; private init; }
        public int SwitchFiles { get; private init; }
        public IReadOnlyDictionary<string, int> BlockCodes { get; private init; } = Empty;
        public IReadOnlyDictionary<string, int> WarningCodes { get; private init; } = Empty;

        private static readonly IReadOnlyDictionary<string, int> Empty =
            new Dictionary<string, int>();

        public static ScanSummary From(IReadOnlyList<FileFacts> files)
        {
            FileFacts[] read = files.Where(file => file.ReadOk).ToArray();
            return new ScanSummary
            {
                Files = files.Count,
                ReadFiles = read.Length,
                Failures = CountBy(
                    files.Where(file => !file.ReadOk).Select(file => file.Failure ?? "UNKNOWN")),
                Rows = read.Sum(file => file.Rows),
                MinRows = read.Length == 0 ? 0 : read.Min(file => file.Rows),
                MaxRows = read.Length == 0 ? 0 : read.Max(file => file.Rows),
                ZeroRowFiles = read.Count(file => file.Rows == 0),
                K5Codes = CountBy(read.Select(file => file.K5Code)),
                SubjectCodes = CountBy(read.Select(file => file.SubjectCode ?? "UNRESOLVED")),
                SubjectSources = CountBy(read.Select(file => file.SubjectSource ?? "none")),
                SubjectUnresolved = read.Count(file => file.SubjectCode is null),
                SubjectLabelMismatch = read.Count(file => file.SubjectLabelMismatch),
                Cycles = CountBy(read.Select(file => file.CycleCode ?? "unknown")),
                CyclePrefixes = CountBy(read.Select(file => file.CyclePrefix)),
                CycleLabelMismatch = read.Count(file => file.CycleLabelMismatch),
                Semesters = CountBy(read.Select(file => file.Semester ?? "unresolved")),
                YearsResolved = read.Count(file => file.YearResolved),
                YearsUnresolved = read.Count(file => !file.YearResolved),
                YearIdStates = CountBy(read.Select(file => file.YearIdMatches switch
                {
                    true => "match",
                    false => "mismatch",
                    null => "unknown",
                })),
                TeachingTypes = CountBy(read.Select(file =>
                    file.TeachingType.Length == 0
                        ? "missing"
                        : file.TeachingType == "1"
                            ? "1"
                            : "other")),
                SchoolCodeMissing = read.Count(file => !file.HasSchoolCode),
                Markers = CountBy(read.SelectMany(file => file.Markers)),
                UnknownMarkerFiles = read.Count(file => file.UnknownMarker),
                Assessments = CountBy(read.SelectMany(file => file.Assessments)),
                MarkCells = read.Sum(file => file.MarkCells),
                JustifiedCells = read.Sum(file => file.JustifiedCells),
                EmptyCells = read.Sum(file => file.EmptyCells),
                OtherAbsenceCells = read.Sum(file => file.OtherAbsenceCells),
                SpaceAbsenceCells = read.Sum(file => file.SpaceAbsenceCells),
                InvalidMarkCells = read.Sum(file => file.InvalidMarkCells),
                MarkAndAbsenceCells = read.Sum(file => file.MarkAndAbsenceCells),
                BlockedFiles = read.Count(file => file.Blocked),
                ReviewFiles = read.Count(file => file.ReviewOnly),
                CleanFiles = read.Count(file => !file.Blocked && !file.ReviewOnly),
                SwitchFiles = read.Count(file => file.SwitchSuggested),
                BlockCodes = CountBy(read.SelectMany(file => file.BlockCodes)),
                WarningCodes = CountBy(read.SelectMany(file => file.WarningCodes)),
            };
        }

        public void WriteTo(ITestOutputHelper output)
        {
            output.WriteLine("NotesCC local scan — aggregate counts and codes only (no PII)");
            output.WriteLine($"files={Files} read={ReadFiles} failed={Failures.Values.Sum()}");
            WriteMap(output, "readFailures", Failures);
            output.WriteLine($"rows={Rows} perFileMin={MinRows} perFileMax={MaxRows}");
            output.WriteLine($"zeroRowFiles={ZeroRowFiles}");
            WriteMap(output, "k5", K5Codes);
            WriteMap(output, "subjects", SubjectCodes);
            WriteMap(output, "subjectSource", SubjectSources);
            output.WriteLine(
                $"subjectUnresolved={SubjectUnresolved} subjectLabelMismatch={SubjectLabelMismatch}");
            WriteMap(output, "cycles", Cycles);
            WriteMap(output, "cyclePrefixes", CyclePrefixes);
            output.WriteLine($"cycleLabelMismatch={CycleLabelMismatch}");
            WriteMap(output, "semesters", Semesters);
            output.WriteLine($"yearsResolved={YearsResolved} yearsUnresolved={YearsUnresolved}");
            WriteMap(output, "yearId", YearIdStates);
            WriteMap(output, "teachingType", TeachingTypes);
            output.WriteLine($"schoolCodeMissing={SchoolCodeMissing}");
            WriteMap(output, "markers", Markers);
            output.WriteLine($"unknownMarkerFiles={UnknownMarkerFiles}");
            WriteMap(output, "assessments", Assessments);
            output.WriteLine(
                $"cells mark={MarkCells} justified={JustifiedCells} empty={EmptyCells} " +
                $"otherAbsence={OtherAbsenceCells} spaceAbsence={SpaceAbsenceCells} " +
                $"invalidRaw={InvalidMarkCells} markAndAbsence={MarkAndAbsenceCells}");
            output.WriteLine(
                $"preflight clean={CleanFiles} review={ReviewFiles} blocked={BlockedFiles} " +
                $"switch={SwitchFiles}");
            WriteMap(output, "blocks", BlockCodes);
            WriteMap(output, "warnings", WarningCodes);
        }

        private static void WriteMap(
            ITestOutputHelper output,
            string name,
            IReadOnlyDictionary<string, int> values)
        {
            string text = values.Count == 0
                ? "none"
                : string.Join(
                    ", ",
                    values.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                        .Select(pair => $"{pair.Key}:{pair.Value}"));
            output.WriteLine($"{name}={text}");
        }

        private static Dictionary<string, int> CountBy(IEnumerable<string> values)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string value in values)
            {
                counts[value] = counts.TryGetValue(value, out int count) ? count + 1 : 1;
            }

            return counts;
        }
    }
}
