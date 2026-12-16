using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Xml.Linq;

using ClosedXML.Excel;

using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Ppr;
using Pencil2.Application.Levels;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.ImportCenter.Readers;

namespace Pencil2.Infrastructure.ImportCenter.SchoolProfiles;

/// <summary>
/// Reads a school-identity proposal from one local file without opening a
/// school database or sending the file anywhere. A ListEleve workbook
/// contributes only its labeled header cells (academy, directorate, commune,
/// school, level, and a school code when labeled); an RH XML contributes only
/// <c>ACTIVITE/CD_ETAB</c> and the <c>ACTIVITE/CD_CYCLE</c> values bound to
/// the agreed code. Person rows are never copied into the proposal:
/// <c>DATAIDENTIFPERSONNEL/CD_LAST_ETAB</c> and <c>R_CentreForm/NOM_ETABL</c>
/// deliberately do not identify the school, the file name is never used as
/// identity evidence, and <c>R_CYCLE</c> lookup rows are not imported as
/// cycles. Conflicting observations yield no auto-selected value.
/// </summary>
public sealed class SchoolIdentityFileInspector
{
    /// <summary>Only the top header area of each sheet is scanned.</summary>
    public const int MaxHeaderScanRows = 60;

    public const long MaximumWorkbookBytes = 50L * 1024 * 1024;

    private static readonly char[] ColonChars = [':', '：'];

    private static readonly HashSet<string> DirectorateGenericTokens = new(StringComparer.Ordinal)
    {
        "الاقليم",
        "اقليم",
        "الاقليميه",
        "اقليميه",
        "المديريه",
        "مديريه",
        "م",
    };

    private static readonly string[] CycleOrder =
    [
        CycleCodes.Primary,
        CycleCodes.Collegial,
        CycleCodes.Qualifiant,
    ];

    private static readonly string[] ScalarFieldNames =
    [
        SchoolIdentityFields.SchoolCode,
        SchoolIdentityFields.SchoolName,
        SchoolIdentityFields.Academy,
        SchoolIdentityFields.Directorate,
        SchoolIdentityFields.Commune,
    ];

    private static readonly Dictionary<string, HeaderField> HeaderAliases = BuildHeaderAliases();

    /// <summary>Inspects one <c>.xlsx</c> (ListEleve) or <c>.xml</c> (RH) file.</summary>
    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Instance API for client injection; implements no mutable state yet.")]
    public Task<SchoolIdentityFileProposal> Inspect(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ct.ThrowIfCancellationRequested();

        if (IsLockFile(path))
        {
            throw new InvalidDataException("Excel lock files are ignored.");
        }

        string extension = Path.GetExtension(path);
        if (string.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            return Task.Run(() => InspectWorkbook(path, ct), ct);
        }

        if (string.Equals(extension, ".xml", StringComparison.OrdinalIgnoreCase))
        {
            return InspectXmlAsync(path, ct);
        }

        throw new InvalidDataException(
            "School identity inspection accepts .xlsx (ListEleve) and .xml (RH) files only.");
    }

    /// <summary>Alias of <see cref="Inspect"/> following async naming conventions.</summary>
    public Task<SchoolIdentityFileProposal> InspectAsync(string path, CancellationToken ct = default) =>
        Inspect(path, ct);

    private static bool IsLockFile(string path) =>
        Path.GetFileName(path).StartsWith("~$", StringComparison.Ordinal);

    private enum HeaderField
    {
        SchoolCode,
        SchoolName,
        Academy,
        Directorate,
        Commune,
        Level,
        SchoolYear,
    }

    private sealed record ScalarObservation(
        string Field,
        string Display,
        string Normalized,
        SchoolIdentitySource Source);

    private sealed record CycleObservation(string CycleCode, SchoolIdentitySource Source);

    private sealed record AmbiguousLevelObservation(string RawLevel, SchoolIdentitySource Source);

    private static Dictionary<string, HeaderField> BuildHeaderAliases()
    {
        var aliases = new Dictionary<string, HeaderField>(StringComparer.Ordinal);

        void Add(HeaderField field, params string[] values)
        {
            foreach (string value in values)
            {
                aliases[ImportNormalizer.NormalizeKey(value)] = field;
            }
        }

        Add(HeaderField.SchoolCode,
            "رمز المؤسسة", "رمز المؤسسه", "الرمز المؤسسي", "رمز جريزا", "رمز كيزا",
            "code établissement", "code etablissement", "code_etab", "cd_etab",
            "school code", "schoolcode");
        Add(HeaderField.SchoolName,
            "المؤسسة", "المؤسسه", "المؤسسة التعليمية", "اسم المؤسسة", "school", "school name",
            "institution", "établissement", "etablissement");
        Add(HeaderField.Academy,
            "الأكاديمية", "الأكاديمية الجهوية", "الأكاديمية الجهوية للتربية والتكوين");
        Add(HeaderField.Directorate,
            "المديرية", "مديرية", "المديرية الإقليمية", "المديرية الاقليمية", "م. الإقليمية");
        Add(HeaderField.Commune,
            "الجماعة", "جماعة", "الجماعة الترابية", "الجماعة / المدينة");
        Add(HeaderField.Level, "المستوى", "المستوى الدراسي");
        Add(HeaderField.SchoolYear, "السنة الدراسية", "الموسم الدراسي", "السنة");
        return aliases;
    }

    private static SchoolIdentityFileProposal InspectWorkbook(string path, CancellationToken ct)
    {
        EnsureWorkbookReadable(path);
        var scalarObservations = new List<ScalarObservation>();
        var cycleObservations = new List<CycleObservation>();
        var ambiguousLevels = new List<AmbiguousLevelObservation>();

        try
        {
            using var workbook = new XLWorkbook(path);
            foreach (IXLWorksheet worksheet in workbook.Worksheets)
            {
                ct.ThrowIfCancellationRequested();
                if (worksheet.Visibility != XLWorksheetVisibility.Visible)
                {
                    continue;
                }

                ReadSheetHeaders(
                    worksheet, scalarObservations, cycleObservations, ambiguousLevels, ct);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (IsWorkbookFormatException(exception))
        {
            throw new InvalidDataException("The workbook is not a valid XLSX file.", exception);
        }

        return BuildProposal(
            SchoolIdentityFileKind.ListEleveWorkbook,
            scalarObservations,
            cycleObservations,
            ambiguousLevels);
    }

    private static void EnsureWorkbookReadable(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException("The file to inspect was not found.", path);
        }

        if (file.Length > MaximumWorkbookBytes)
        {
            throw new InvalidDataException(
                "The workbook exceeds the maximum size accepted for identity inspection.");
        }
    }

    private static bool IsWorkbookFormatException(Exception exception) =>
        exception is ClosedXML.Excel.Exceptions.ClosedXMLException
            or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException
            or FileFormatException
        || string.Equals(
            exception.GetType().FullName,
            "ClosedXML.Excel.IO.PartStructureException",
            StringComparison.Ordinal);

    private static void ReadSheetHeaders(
        IXLWorksheet worksheet,
        List<ScalarObservation> scalarObservations,
        List<CycleObservation> cycleObservations,
        List<AmbiguousLevelObservation> ambiguousLevels,
        CancellationToken ct)
    {
        IXLRange? usedRange = worksheet.RangeUsed();
        if (usedRange is null)
        {
            return;
        }

        int lastRow = Math.Min(usedRange.LastRow().RowNumber(), MaxHeaderScanRows);
        int lastCol = usedRange.LastColumn().ColumnNumber();
        var consumedValueCells = new HashSet<(int Row, int Col)>();

        for (int row = 1; row <= lastRow; row++)
        {
            ct.ThrowIfCancellationRequested();
            for (int col = 1; col <= lastCol; col++)
            {
                if (consumedValueCells.Contains((row, col)))
                {
                    continue;
                }

                IXLCell cell = worksheet.Cell(row, col);
                string text = GetCellText(cell);
                if (text.Length == 0
                    || !TryParseLabel(text, out HeaderField field, out string? inlineValue))
                {
                    continue;
                }

                string? valueText = inlineValue;
                IXLCell valueCell = cell;
                if (valueText is null)
                {
                    for (int nextCol = col + 1; nextCol <= lastCol; nextCol++)
                    {
                        if (consumedValueCells.Contains((row, nextCol)))
                        {
                            continue;
                        }

                        IXLCell candidateCell = worksheet.Cell(row, nextCol);
                        string candidateText = GetCellText(candidateCell);
                        if (candidateText.Length == 0)
                        {
                            continue;
                        }

                        // A blank value must not swallow the next labeled field.
                        if (TryParseLabel(candidateText, out _, out _))
                        {
                            break;
                        }

                        valueText = candidateText;
                        valueCell = candidateCell;
                        consumedValueCells.Add((row, nextCol));
                        break;
                    }
                }

                if (string.IsNullOrWhiteSpace(valueText))
                {
                    continue;
                }

                string value = ImportNormalizer.Text(valueText);
                var source = new SchoolIdentitySource(
                    field == HeaderField.Level
                        ? SchoolIdentitySourceKind.ListEleveLevelHeader
                        : SchoolIdentitySourceKind.ListEleveHeaderValue,
                    worksheet.Name,
                    valueCell.Address.ToString(),
                    XmlPath: null,
                    Detail: field == HeaderField.SchoolYear ? null : value);

                switch (field)
                {
                    case HeaderField.SchoolYear:
                        break;
                    case HeaderField.Level:
                        (string? cycle, bool ambiguous) = MapLevel(value);
                        if (cycle is not null)
                        {
                            cycleObservations.Add(new CycleObservation(cycle, source));
                        }
                        else if (ambiguous)
                        {
                            ambiguousLevels.Add(new AmbiguousLevelObservation(value, source));
                        }

                        break;
                    default:
                        (string display, string normalized) = ScalarValue(field, value);
                        if (display.Length > 0)
                        {
                            scalarObservations.Add(new ScalarObservation(
                                ScalarFieldName(field), display, normalized, source));
                        }

                        break;
                }
            }
        }
    }

    private static string GetCellText(IXLCell cell)
    {
        if (cell.IsEmpty())
        {
            return string.Empty;
        }

        string? value;
        if (cell.DataType == XLDataType.DateTime)
        {
            value = cell.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        else if (cell.DataType == XLDataType.Number)
        {
            value = cell.GetFormattedString();
        }
        else
        {
            value = cell.GetString();
        }

        return ImportNormalizer.Text(value);
    }

    /// <summary>
    /// Recognizes an exact header label, with an optional colon before or
    /// after it, either alone in the cell (value follows in the row) or as
    /// "label: value" in one cell. Qualified labels such as
    /// "المؤسسة الأصلية" never match the school's own labels.
    /// </summary>
    private static bool TryParseLabel(string text, out HeaderField field, out string? inlineValue)
    {
        inlineValue = null;
        if (HeaderAliases.TryGetValue(ImportNormalizer.NormalizeKey(text), out field))
        {
            return true;
        }

        field = default;
        string normalized = ImportNormalizer.Text(text);
        int colonIndex = normalized.IndexOfAny(ColonChars);
        if (colonIndex <= 0)
        {
            return false;
        }

        string prefix = normalized[..colonIndex];
        string suffix = ImportNormalizer.Text(normalized[(colonIndex + 1)..]);
        if (suffix.Length == 0
            || !HeaderAliases.TryGetValue(ImportNormalizer.NormalizeKey(prefix), out field))
        {
            field = default;
            return false;
        }

        inlineValue = suffix;
        return true;
    }

    private static string ScalarFieldName(HeaderField field) => field switch
    {
        HeaderField.SchoolCode => SchoolIdentityFields.SchoolCode,
        HeaderField.SchoolName => SchoolIdentityFields.SchoolName,
        HeaderField.Academy => SchoolIdentityFields.Academy,
        HeaderField.Directorate => SchoolIdentityFields.Directorate,
        HeaderField.Commune => SchoolIdentityFields.Commune,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Not a scalar header field."),
    };

    private static (string Display, string Normalized) ScalarValue(HeaderField field, string value)
    {
        string display = ImportNormalizer.Text(value);
        return field switch
        {
            HeaderField.SchoolCode => (NormalizeSchoolCode(display), NormalizeSchoolCode(display)),
            HeaderField.SchoolName => (display, ImportNormalizer.NormalizeSchoolName(display)),
            HeaderField.Directorate => (display, DirectorateComparisonKey(display)),
            _ => (display, FoldedComparisonKey(display)),
        };
    }

    private static string FoldedComparisonKey(string value) =>
        string.Join(" ", FoldedTokens(value));

    private static string DirectorateComparisonKey(string value)
    {
        string[] tokens = FoldedTokens(value);
        string[] meaningful = tokens
            .Where(token => !DirectorateGenericTokens.Contains(token, StringComparer.Ordinal))
            .ToArray();
        // Keep the original display for review; only the key drops «إقليم».
        return meaningful.Length > 0 ? string.Join(" ", meaningful) : string.Join(" ", tokens);
    }

    private static string[] FoldedTokens(string value)
    {
        string folded = ImportNormalizer.FoldArabic(value).ToLowerInvariant();
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (char character in folded)
        {
            if (char.IsLetterOrDigit(character))
            {
                current.Append(character);
            }
            else if (current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens.ToArray();
    }

    private static (string? CycleCode, bool IsAmbiguous) MapLevel(string rawLevel)
    {
        string? mapped = EducationCycles.InferCycleFromLevel(rawLevel)
            ?? EducationCycles.InferCycleFromSection(rawLevel)
            ?? EducationCycles.InferCycleFromLevel(MassarTemplateMatcher.NormalizeLevel(rawLevel));
        if (mapped is not null)
        {
            return (mapped, false);
        }

        var found = new HashSet<string>(StringComparer.Ordinal);
        string compact = CompactCode(rawLevel);
        if (compact.Length >= 3
            && compact[0] is >= '1' and <= '3'
            && compact[1] == 'A'
            && compact[2] == 'C'
            && (compact.Length == 3 || !char.IsLetter(compact[3])))
        {
            found.Add(CycleCodes.Collegial);
        }

        string folded = ImportNormalizer.FoldArabic(rawLevel).ToLowerInvariant();
        if (folded.Contains("ابتداي", StringComparison.Ordinal))
        {
            found.Add(CycleCodes.Primary);
        }

        if (folded.Contains("اعدادي", StringComparison.Ordinal))
        {
            found.Add(CycleCodes.Collegial);
        }

        if (folded.Contains("تاهيلي", StringComparison.Ordinal)
            || folded.Contains("باكالوريا", StringComparison.Ordinal)
            || folded.Contains("بكالوريا", StringComparison.Ordinal)
            || folded.Contains("جذع", StringComparison.Ordinal)
            || folded.Trim() == "باك")
        {
            found.Add(CycleCodes.Qualifiant);
        }

        if (folded.Contains("primaire", StringComparison.Ordinal)
            || folded.Contains("primary", StringComparison.Ordinal))
        {
            found.Add(CycleCodes.Primary);
        }

        if (folded.Contains("collegial", StringComparison.Ordinal)
            || folded.Contains("college", StringComparison.Ordinal))
        {
            found.Add(CycleCodes.Collegial);
        }

        if (folded.Contains("qualifiant", StringComparison.Ordinal)
            || folded.Contains("qualifying", StringComparison.Ordinal))
        {
            found.Add(CycleCodes.Qualifiant);
        }

        return found.Count switch
        {
            1 => (found.Single(), false),
            > 1 => (null, true),
            _ => (null, false),
        };
    }

    private static string CompactCode(string value)
    {
        string latin = ImportNormalizer.ToLatinDigits(value);
        var builder = new System.Text.StringBuilder(latin.Length);
        foreach (char character in latin)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToUpperInvariant(character));
            }
        }

        return builder.ToString();
    }

    private static async Task<SchoolIdentityFileProposal> InspectXmlAsync(
        string path,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        XDocument document = await SafeXml
            .LoadAsync(path, "DsAgentExport", ct)
            .ConfigureAwait(false);
        return InspectXmlDocument(document, ct);
    }

    private static SchoolIdentityFileProposal InspectXmlDocument(XDocument document, CancellationToken ct)
    {
        List<XElement> activities = CollectActivities(document.Root, ct);

        var codeCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var codeOrder = new List<string>();
        foreach (XElement activity in activities)
        {
            ct.ThrowIfCancellationRequested();
            string? code = ReadField(activity, "CD_ETAB");
            if (code is null)
            {
                continue;
            }

            string display = NormalizeSchoolCode(code);
            if (display.Length == 0)
            {
                continue;
            }

            if (!codeCounts.TryGetValue(display, out int count))
            {
                codeOrder.Add(display);
                codeCounts[display] = 1;
            }
            else
            {
                codeCounts[display] = count + 1;
            }
        }

        var scalarObservations = codeOrder
            .Select(code => new ScalarObservation(
                SchoolIdentityFields.SchoolCode,
                code,
                code,
                new SchoolIdentitySource(
                    SchoolIdentitySourceKind.RhActiviteSchoolCode,
                    SheetName: null,
                    CellAddress: null,
                    XmlPath: "ACTIVITE/CD_ETAB",
                    Detail: "activities="
                        + codeCounts[code].ToString(CultureInfo.InvariantCulture))))
            .ToList();

        var cycleObservations = new List<CycleObservation>();
        if (codeOrder.Count == 1)
        {
            string agreedCode = codeOrder[0];
            foreach (XElement activity in activities)
            {
                ct.ThrowIfCancellationRequested();
                string? code = ReadField(activity, "CD_ETAB");
                if (code is null
                    || !string.Equals(NormalizeSchoolCode(code), agreedCode, StringComparison.Ordinal))
                {
                    continue;
                }

                string? rawCycle = ReadField(activity, "CD_CYCLE");
                string? mapped = rawCycle is null ? null : PprCycleMap.TryMap(rawCycle);
                if (mapped is null)
                {
                    continue;
                }

                cycleObservations.Add(new CycleObservation(
                    mapped,
                    new SchoolIdentitySource(
                        SchoolIdentitySourceKind.RhActiviteCycleCode,
                        SheetName: null,
                        CellAddress: null,
                        XmlPath: "ACTIVITE/CD_CYCLE",
                        Detail: ImportNormalizer.Text(rawCycle))));
            }
        }

        return BuildProposal(
            SchoolIdentityFileKind.RhXml,
            scalarObservations,
            cycleObservations,
            Array.Empty<AmbiguousLevelObservation>());
    }

    private static List<XElement> CollectActivities(XElement? root, CancellationToken ct)
    {
        var activities = new List<XElement>();
        if (root is null)
        {
            return activities;
        }

        var pending = new Stack<XElement>();
        pending.Push(root);
        while (pending.TryPop(out XElement? element))
        {
            ct.ThrowIfCancellationRequested();
            if (SafeXml.HasLocalName(element, "schema"))
            {
                continue;
            }

            if (SafeXml.HasLocalName(element, "ACTIVITE"))
            {
                activities.Add(element);
                continue;
            }

            foreach (XElement child in element.Elements().Reverse())
            {
                pending.Push(child);
            }
        }

        return activities;
    }

    private static string? ReadField(XElement row, string name)
    {
        string? child = NormalizeOptional(
            row.Elements()
                .FirstOrDefault(element => SafeXml.HasLocalName(element, name))
                ?.Value);
        if (child is not null)
        {
            return child;
        }

        return NormalizeOptional(
            row.Attributes()
                .FirstOrDefault(attribute => string.Equals(
                    attribute.Name.LocalName,
                    name,
                    StringComparison.OrdinalIgnoreCase))
                ?.Value);
    }

    private static string? NormalizeOptional(string? text)
    {
        string normalized = ImportNormalizer.Text(text);
        return normalized.Length == 0 ? null : normalized;
    }

    /// <summary>
    /// School codes are text: leading zeros are preserved, Latin digits and
    /// upper case are canonical for comparison, and a numeric ".0" tail from
    /// a spreadsheet number cell is dropped.
    /// </summary>
    private static string NormalizeSchoolCode(string? raw)
    {
        string text = ImportNormalizer.ToLatinDigits(raw)
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace(",", string.Empty, StringComparison.Ordinal)
            .TrimStart('\'');
        int dot = text.IndexOf('.');
        if (dot > 0
            && text[..dot].All(char.IsDigit)
            && text[(dot + 1)..].Length > 0
            && text[(dot + 1)..].All(character => character == '0'))
        {
            text = text[..dot];
        }

        return text.ToUpperInvariant();
    }

    private static SchoolIdentityFileProposal BuildProposal(
        SchoolIdentityFileKind fileKind,
        IReadOnlyList<ScalarObservation> scalarObservations,
        IReadOnlyList<CycleObservation> cycleObservations,
        IReadOnlyList<AmbiguousLevelObservation> ambiguousLevels)
    {
        var conflicts = new List<SchoolIdentityFieldConflict>();
        var provenance = new Dictionary<string, SchoolIdentityFieldProvenance>(StringComparer.Ordinal);
        var scalarValues = new Dictionary<string, string?>(StringComparer.Ordinal);

        foreach (string field in ScalarFieldNames)
        {
            SchoolIdentityCandidate[] candidates = scalarObservations
                .Where(observation => string.Equals(observation.Field, field, StringComparison.Ordinal))
                .GroupBy(observation => observation.Normalized, StringComparer.Ordinal)
                .Select(group => new SchoolIdentityCandidate(
                    group.First().Display,
                    group.Key,
                    group.Select(observation => observation.Source).ToArray()))
                .ToArray();

            string? value = null;
            SchoolIdentityFieldState state;
            if (candidates.Length == 0)
            {
                state = SchoolIdentityFieldState.Missing;
            }
            else if (candidates.Length == 1)
            {
                state = SchoolIdentityFieldState.Proposed;
                value = candidates[0].Value;
            }
            else
            {
                state = SchoolIdentityFieldState.Conflicting;
                string code = string.Equals(field, SchoolIdentityFields.SchoolCode, StringComparison.Ordinal)
                    && fileKind == SchoolIdentityFileKind.RhXml
                        ? SchoolIdentityConflictCodes.MultipleActivitySchoolCodes
                        : SchoolIdentityConflictCodes.MultipleValues;
                conflicts.Add(new SchoolIdentityFieldConflict(field, code, candidates));
            }

            scalarValues[field] = value;
            provenance[field] = new SchoolIdentityFieldProvenance(field, state, value, candidates);
        }

        SchoolIdentityCandidate[] cycleCandidates = cycleObservations
            .GroupBy(observation => observation.CycleCode, StringComparer.Ordinal)
            .Select(group => new SchoolIdentityCandidate(
                group.Key,
                group.Key,
                group.Select(observation => observation.Source).ToArray()))
            .OrderBy(candidate => CycleRank(candidate.Value))
            .ThenBy(candidate => candidate.Value, StringComparer.Ordinal)
            .ToArray();
        string[] cycles = cycleCandidates.Select(candidate => candidate.Value).ToArray();

        SchoolIdentityCandidate[] ambiguousCandidates = ambiguousLevels
            .GroupBy(
                observation => FoldedComparisonKey(observation.RawLevel),
                StringComparer.Ordinal)
            .Select(group => new SchoolIdentityCandidate(
                group.First().RawLevel,
                group.Key,
                group.Select(observation => observation.Source).ToArray()))
            .ToArray();
        foreach (SchoolIdentityCandidate candidate in ambiguousCandidates)
        {
            conflicts.Add(new SchoolIdentityFieldConflict(
                SchoolIdentityFields.Cycles,
                SchoolIdentityConflictCodes.AmbiguousLevel,
                [candidate]));
        }

        SchoolIdentityFieldState cyclesState = cycles.Length > 0
            ? SchoolIdentityFieldState.Proposed
            : ambiguousCandidates.Length > 0
                ? SchoolIdentityFieldState.Conflicting
                : SchoolIdentityFieldState.Missing;
        provenance[SchoolIdentityFields.Cycles] = new SchoolIdentityFieldProvenance(
            SchoolIdentityFields.Cycles,
            cyclesState,
            cycles.Length > 0 ? string.Join(",", cycles) : null,
            cycleCandidates);

        return new SchoolIdentityFileProposal(
            scalarValues[SchoolIdentityFields.SchoolCode],
            scalarValues[SchoolIdentityFields.SchoolName],
            scalarValues[SchoolIdentityFields.Academy],
            scalarValues[SchoolIdentityFields.Directorate],
            scalarValues[SchoolIdentityFields.Commune],
            cycles,
            conflicts.ToArray(),
            provenance,
            fileKind);
    }

    private static int CycleRank(string cycleCode)
    {
        int rank = Array.IndexOf(CycleOrder, cycleCode);
        return rank >= 0 ? rank : CycleOrder.Length;
    }
}
