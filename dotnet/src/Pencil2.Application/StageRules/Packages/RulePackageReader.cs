// Pencil2 — offline rule-package reader/validator (ticket 10).
// Strict structural walk (allow-listed fields, duplicate-JSON-property detection,
// bounded depth/size) followed by semantic validation against the caller-supplied
// destination/catalog context. Every detected problem is reported; on any error no
// package is returned (never partially accepted). Rows are normalized (catalog spelling,
// sorted keys) so semantically identical packages hash identically.
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.StageRules.Packages;

internal static partial class RulePackageReader
{
    private static readonly HashSet<string> RootProps = Props(
        "schemaVersion", "algorithm", "schoolYear", "cycleCode",
        "applicability", "source", "grading", "coefficients", "examCounts", "weights", "absenceRisk");

    private static readonly HashSet<string> ApplicabilityProps = Props("effectiveFrom", "effectiveTo");
    private static readonly HashSet<string> SourceProps = Props("kind", "memoRef", "note");
    private static readonly HashSet<string> GradingProps = Props("passMark", "scaleMax", "mentionBands", "commentBands");
    private static readonly HashSet<string> BandProps = Props("key", "label", "min", "max");
    private static readonly HashSet<string> CoefficientProps = Props("levelCode", "streamCode", "subjectCode", "coefficient", "source");
    private static readonly HashSet<string> ExamCountProps = Props("levelCode", "subjectCode", "examCount", "source");
    private static readonly HashSet<string> WeightProps =
        Props("levelCode", "subjectCode", "examWeightBps", "activityWeightBps", "source");
    private static readonly HashSet<string> AbsenceRiskProps = Props(
        "riskHours", "criticalHours", "saturationHours", "rateGain",
        "absenceWeight", "disciplineWeight", "disciplineGain");

    [GeneratedRegex("^[a-z][a-zA-Z0-9_-]{0,63}$")]
    private static partial Regex BandKeyPattern { get; }

    public static RulePackageResult Read(string? json, RulePackageValidationContext context)
    {
        RulePackageContextGuard.Validate(context); // caller misuse throws; package errors are diagnostics

        var diagnostics = new List<RulePackageDiagnostic>();

        if (string.IsNullOrWhiteSpace(json))
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.MalformedJson, "$", "The package is empty."));
            return RulePackageResult.Failure(diagnostics);
        }

        if (json.Length > RulePackageFormat.MaxInputChars)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InputTooLarge, "$",
                $"The package exceeds the {RulePackageFormat.MaxInputChars}-character limit."));
            return RulePackageResult.Failure(diagnostics);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, RulePackageJson.StrictOptions);
        }
        catch (JsonException)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.MalformedJson, "$", "ملف الحزمة غير صالح (صيغة JSON غير سليمة)."));
            return RulePackageResult.Failure(diagnostics);
        }

        try
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.UnexpectedRoot, "$",
                    $"Expected a JSON object at the root, found {document.RootElement.ValueKind}."));
                return RulePackageResult.Failure(diagnostics);
            }

            Dictionary<string, JsonElement>? root =
                ReadObject(document.RootElement, "$", RootProps, diagnostics);
            if (root is null)
            {
                return RulePackageResult.Failure(diagnostics);
            }

            ReadScopeAndFormat(root, context, diagnostics, out string? schoolYear, out string? cycleCode);
            RulePackageApplicability? applicability = ReadApplicability(root, schoolYear, diagnostics);
            RulePackageSource? source = ReadSource(root, diagnostics);
            RulePackageGrading? grading = ReadGrading(root, cycleCode, diagnostics);
            List<RulePackageCoefficient>? coefficients = ReadCoefficients(root, context, diagnostics);
            List<RulePackageExamCount>? examCounts = ReadExamCounts(root, context, diagnostics);
            List<RulePackageSubjectWeight>? weights = ReadWeights(root, context, diagnostics);
            RulePackageAbsenceRisk? absenceRisk = ReadAbsenceRisk(root, diagnostics);

            if (diagnostics.Count > 0)
            {
                return RulePackageResult.Failure(diagnostics);
            }

            var package = new RulePackage(
                RulePackageFormat.SupportedSchemaVersion,
                RulePackageFormat.SupportedAlgorithm,
                schoolYear!,
                cycleCode!,
                applicability!,
                source!,
                grading!,
                coefficients!.AsReadOnly(),
                examCounts!.AsReadOnly(),
                weights!.AsReadOnly(),
                absenceRisk);
            string canonicalJson = RulePackageWriter.Serialize(package, indented: false);
            return RulePackageResult.Success(package, canonicalJson, RulePackageWriter.ContentHashOfCanonicalJson(canonicalJson));
        }
        finally
        {
            document.Dispose();
        }
    }

    private static void ReadScopeAndFormat(
        Dictionary<string, JsonElement> root,
        RulePackageValidationContext context,
        List<RulePackageDiagnostic> diagnostics,
        out string? schoolYear,
        out string? cycleCode)
    {
        schoolYear = null;
        cycleCode = null;

        int? schemaVersion = ReadInteger(root, "schemaVersion", "$", int.MinValue, int.MaxValue, diagnostics);
        if (schemaVersion is { } version && version != RulePackageFormat.SupportedSchemaVersion)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.UnsupportedSchema, "$.schemaVersion",
                $"Schema version {version} is not supported; only version {RulePackageFormat.SupportedSchemaVersion} is."));
        }

        string? algorithm = ReadRequiredString(root, "algorithm", "$", RulePackageFormat.MaxTextLength, diagnostics);
        if (algorithm is not null && !string.Equals(algorithm, RulePackageFormat.SupportedAlgorithm, StringComparison.Ordinal))
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.UnsupportedAlgorithm, "$.algorithm",
                $"Algorithm '{algorithm}' is not supported; this build supports '{RulePackageFormat.SupportedAlgorithm}'."));
        }

        string? rawYear = ReadRequiredString(root, "schoolYear", "$", RulePackageFormat.MaxTextLength, diagnostics);
        if (rawYear is not null)
        {
            if (!RulePackageContextGuard.IsWellFormedSchoolYear(rawYear))
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.InvalidSchoolYear, "$.schoolYear",
                    $"'{rawYear}' is not a valid school year; expected 'YYYY/YYYY' with consecutive years (e.g. '2026/2027')."));
            }
            else if (!string.Equals(rawYear, context.SchoolYear.Trim(), StringComparison.Ordinal))
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.ScopeMismatch, "$.schoolYear",
                    $"The package targets school year '{rawYear}' but the destination is '{context.SchoolYear.Trim()}'."));
            }
            else
            {
                schoolYear = rawYear;
            }
        }

        string? rawCycle = ReadRequiredString(root, "cycleCode", "$", RulePackageFormat.MaxTextLength, diagnostics);
        if (rawCycle is not null)
        {
            if (!CycleCodes.IsKnown(rawCycle))
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.InvalidCycle, "$.cycleCode",
                    $"'{rawCycle}' is not a known cycle code."));
            }
            else if (!string.Equals(rawCycle, context.CycleCode.Trim(), StringComparison.Ordinal))
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.ScopeMismatch, "$.cycleCode",
                    $"The package targets cycle '{rawCycle}' but the destination is '{context.CycleCode.Trim()}'."));
            }
            else
            {
                cycleCode = rawCycle;
            }
        }
    }

    private static RulePackageApplicability? ReadApplicability(
        Dictionary<string, JsonElement> root,
        string? schoolYear,
        List<RulePackageDiagnostic> diagnostics)
    {
        if (!TryGetObject(root, "applicability", "$.applicability", ApplicabilityProps, diagnostics, out var applicability))
        {
            return null;
        }

        DateOnly? from = ReadDate(applicability, "effectiveFrom", "$.applicability", diagnostics);
        DateOnly? to = ReadDate(applicability, "effectiveTo", "$.applicability", diagnostics);
        if (from is null || to is null)
        {
            return null;
        }

        if (to < from)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InvalidApplicability, "$.applicability.effectiveTo",
                "The effective range is empty; effectiveTo must not precede effectiveFrom."));
            return null;
        }

        if (schoolYear is not null)
        {
            (int startYear, int endYear) = SchoolYearCalendar.ParseYears(schoolYear);
            var start = new DateOnly(startYear, 8, 1);
            var end = new DateOnly(endYear, 7, 31);
            if (from < start || to > end)
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.InvalidApplicability, "$.applicability",
                    $"The effective range must lie within the school year '{schoolYear}' ({start:yyyy-MM-dd} to {end:yyyy-MM-dd})."));
                return null;
            }
        }

        return new RulePackageApplicability(from.Value, to.Value);
    }

    private static RulePackageSource? ReadSource(
        Dictionary<string, JsonElement> root, List<RulePackageDiagnostic> diagnostics)
    {
        if (!TryGetObject(root, "source", "$.source", SourceProps, diagnostics, out var source))
        {
            return null;
        }

        string? kind = ReadSourceKind(source, "kind", "$.source", diagnostics);
        string? memoRef = ReadRequiredString(source, "memoRef", "$.source", RulePackageFormat.MaxTextLength, diagnostics);
        if (memoRef is not null && memoRef.Length == 0)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InvalidProvenance, "$.source.memoRef",
                "memoRef must not be blank; a package always cites its source memo."));
            memoRef = null;
        }

        string? note = ReadOptionalString(source, "note", "$.source", RulePackageFormat.MaxNoteLength, diagnostics);

        return kind is null || memoRef is null ? null : new RulePackageSource(kind, memoRef, note);
    }

    private static RulePackageGrading? ReadGrading(
        Dictionary<string, JsonElement> root, string? cycleCode, List<RulePackageDiagnostic> diagnostics)
    {
        if (!TryGetObject(root, "grading", "$.grading", GradingProps, diagnostics, out var grading))
        {
            return null;
        }

        double? passMark = ReadRequiredNumber(grading, "passMark", "$.grading", diagnostics);
        double? scaleMax = ReadRequiredNumber(grading, "scaleMax", "$.grading", diagnostics);

        if (passMark is not null && (passMark.Value <= 0 || (scaleMax is not null && passMark.Value > scaleMax.Value)))
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InvalidPassScale, "$.grading.passMark",
                scaleMax is null
                    ? "passMark must be greater than zero."
                    : $"passMark ({Format(passMark.Value)}) must be greater than zero and at most scaleMax ({Format(scaleMax.Value)})."));
        }

        if (scaleMax is not null && scaleMax.Value <= 0)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InvalidPassScale, "$.grading.scaleMax",
                "scaleMax must be a finite number greater than zero."));
        }
        else if (scaleMax is not null && scaleMax.Value != GradeValues.MaximumForCycle(cycleCode) && scaleMax.Value != StageThresholds.ScaleMax)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InvalidPassScale, "$.grading.scaleMax",
                $"The supported algorithm requires a scale maximum of {Format(StageThresholds.ScaleMax)}."));
        }

        double effectiveScale = scaleMax ?? 0;
        List<RulePackageBand>? mention = ReadBandList(
            grading, "mentionBands", "$.grading.mentionBands", effectiveScale, scaleMax is not null, diagnostics);
        List<RulePackageBand>? comment = ReadBandList(
            grading, "commentBands", "$.grading.commentBands", effectiveScale, scaleMax is not null, diagnostics);

        if (passMark is null || scaleMax is null || scaleMax.Value <= 0
            || passMark.Value <= 0 || passMark.Value > scaleMax.Value
            || mention is null || comment is null)
        {
            return null;
        }

        return new RulePackageGrading(passMark.Value, scaleMax.Value, mention.AsReadOnly(), comment.AsReadOnly()).ForCycle(cycleCode);
    }

    private static List<RulePackageBand>? ReadBandList(
        Dictionary<string, JsonElement> grading,
        string name,
        string path,
        double scaleMax,
        bool scaleMaxKnown,
        List<RulePackageDiagnostic> diagnostics)
    {
        if (!TryGetArray(grading, name, path, diagnostics, out var items))
        {
            return null;
        }

        if (items.Count == 0 || items.Count > RulePackageFormat.MaxBandsPerList)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InvalidBand, path,
                $"The band list must contain between 1 and {RulePackageFormat.MaxBandsPerList} bands."));
            return null;
        }

        var bands = new List<(RulePackageBand Band, int Index)>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (JsonElement item in items)
        {
            string itemPath = $"{path}[{index}]";
            index++;
            Dictionary<string, JsonElement>? band = ReadObject(item, itemPath, BandProps, diagnostics);
            if (band is null)
            {
                continue;
            }

            string? key = ReadRequiredString(band, "key", itemPath, 64, diagnostics);
            if (key is not null && !BandKeyPattern.IsMatch(key))
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.InvalidBand, $"{itemPath}.key",
                    $"'{key}' is not a valid band key; expected letters, digits, '-' or '_', starting with a lowercase letter."));
                key = null;
            }

            if (key is not null && !seenKeys.Add(key))
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.DuplicateRuleKey, $"{itemPath}.key",
                    $"Duplicate band key '{key}'."));
                key = null;
            }

            string? label = ReadRequiredString(band, "label", itemPath, RulePackageFormat.MaxTextLength, diagnostics);
            if (label is not null && label.Length == 0)
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.InvalidBand, $"{itemPath}.label",
                    "A band label must not be blank."));
                label = null;
            }

            double? min = ReadRequiredNumber(band, "min", itemPath, diagnostics);
            double? max = ReadRequiredNumber(band, "max", itemPath, diagnostics);
            if (min is not null && min.Value < 0)
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.InvalidBand, $"{itemPath}.min",
                    "A band's lower bound must not be negative; the scale starts at zero."));
            }

            if (min is not null && max is not null && min.Value >= max.Value)
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.InvalidBand, itemPath,
                    $"Band '{key ?? "?"}' is empty; min ({Format(min.Value)}) must be less than max ({Format(max.Value)})."));
            }

            if (key is not null && label is not null && min is not null && max is not null)
            {
                bands.Add((new RulePackageBand(key, label, min.Value, max.Value), index - 1));
            }
        }

        if (bands.Count == 0)
        {
            return null; // errors already recorded
        }

        var ordered = bands.OrderBy(b => b.Band.Min).ThenBy(b => b.Band.Max).ToList();

        if (ordered[0].Band.Min != 0)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                ordered[0].Band.Min < 0 ? RulePackageDiagnosticCodes.InvalidBand : RulePackageDiagnosticCodes.BandsGap,
                $"{path}[{ordered[0].Index}]",
                $"The bands must start at zero; the lowest band starts at {Format(ordered[0].Band.Min)}."));
        }

        for (int i = 1; i < ordered.Count; i++)
        {
            RulePackageBand previous = ordered[i - 1].Band;
            RulePackageBand current = ordered[i].Band;
            string currentPath = $"{path}[{ordered[i].Index}]";
            if (current.Min < previous.Max)
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.BandsOverlap, currentPath,
                    $"Bands '{previous.Key}' and '{current.Key}' overlap at {Format(current.Min)} (previous band extends to {Format(previous.Max)})."));
            }
            else if (current.Min > previous.Max)
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.BandsGap, currentPath,
                    $"No band covers [{Format(previous.Max)}, {Format(current.Min)}); band '{current.Key}' starts above the previous band's end."));
            }
        }

        if (scaleMaxKnown)
        {
            double lastMax = ordered[^1].Band.Max;
            if (lastMax < scaleMax)
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.BandsGap, $"{path}[{ordered[^1].Index}]",
                    $"The bands cover only up to {Format(lastMax)}; they must cover the whole scale up to {Format(scaleMax)}."));
            }
            else if (lastMax > scaleMax)
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.OutOfRange, $"{path}[{ordered[^1].Index}]",
                    $"The bands exceed the scale maximum {Format(scaleMax)} (last band ends at {Format(lastMax)})."));
            }
        }

        return ordered.Select(entry => entry.Band).ToList();
    }

    private static List<RulePackageCoefficient>? ReadCoefficients(
        Dictionary<string, JsonElement> root,
        RulePackageValidationContext context,
        List<RulePackageDiagnostic> diagnostics)
    {
        const string path = "$.coefficients";
        if (!TryGetArray(root, "coefficients", path, diagnostics, out var items))
        {
            return null;
        }

        var rows = new List<RulePackageCoefficient>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (JsonElement item in items)
        {
            string itemPath = $"{path}[{index}]";
            index++;
            Dictionary<string, JsonElement>? row = ReadObject(item, itemPath, CoefficientProps, diagnostics);
            if (row is null)
            {
                continue;
            }

            string? level = ReadCatalogCode(row, "levelCode", itemPath, diagnostics, context, wildcardAllowed: true, CatalogKind.Level);
            string? stream = ReadCatalogCode(row, "streamCode", itemPath, diagnostics, context, wildcardAllowed: true, CatalogKind.Stream);
            string? subject = ReadCatalogCode(row, "subjectCode", itemPath, diagnostics, context, wildcardAllowed: false, CatalogKind.Subject);
            int? coefficient = ReadInteger(row, "coefficient", itemPath,
                StageRuleEditing.MinCoefficient, StageRuleEditing.MaxCoefficient, diagnostics);
            string? source = ReadSourceKind(row, "source", itemPath, diagnostics);

            if (level is null || stream is null || subject is null || coefficient is null || source is null)
            {
                continue;
            }

            if (level != RulePackageFormat.Wildcard && stream != RulePackageFormat.Wildcard
                && !context.ContainsLevelStream(level, stream))
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.InvalidLevelStream, itemPath,
                    $"Stream '{stream}' is not associated with level '{level}' in the destination catalog."));
                continue;
            }

            if (Duplicate(seen, [level, stream, subject, source], itemPath, "coefficient rule", diagnostics))
            {
                continue;
            }

            rows.Add(new RulePackageCoefficient(level, stream, subject, coefficient.Value, source));
        }

        return rows
            .OrderBy(r => r.LevelCode, StringComparer.Ordinal)
            .ThenBy(r => r.StreamCode, StringComparer.Ordinal)
            .ThenBy(r => r.SubjectCode, StringComparer.Ordinal)
            .ThenBy(r => r.Source, StringComparer.Ordinal)
            .ToList();
    }

    private static List<RulePackageExamCount>? ReadExamCounts(
        Dictionary<string, JsonElement> root,
        RulePackageValidationContext context,
        List<RulePackageDiagnostic> diagnostics)
    {
        const string path = "$.examCounts";
        if (!TryGetArray(root, "examCounts", path, diagnostics, out var items))
        {
            return null;
        }

        var rows = new List<RulePackageExamCount>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (JsonElement item in items)
        {
            string itemPath = $"{path}[{index}]";
            index++;
            Dictionary<string, JsonElement>? row = ReadObject(item, itemPath, ExamCountProps, diagnostics);
            if (row is null)
            {
                continue;
            }

            string? level = ReadCatalogCode(row, "levelCode", itemPath, diagnostics, context, wildcardAllowed: true, CatalogKind.Level);
            string? subject = ReadCatalogCode(row, "subjectCode", itemPath, diagnostics, context, wildcardAllowed: false, CatalogKind.Subject);
            int? examCount = ReadInteger(row, "examCount", itemPath,
                StageRuleEditing.MinExamCount, StageRuleEditing.MaxExamCount, diagnostics);
            string? source = ReadSourceKind(row, "source", itemPath, diagnostics);

            if (level is null || subject is null || examCount is null || source is null)
            {
                continue;
            }

            if (Duplicate(seen, [level, subject, source], itemPath, "exam-count rule", diagnostics))
            {
                continue;
            }

            rows.Add(new RulePackageExamCount(level, subject, examCount.Value, source));
        }

        return rows
            .OrderBy(r => r.LevelCode, StringComparer.Ordinal)
            .ThenBy(r => r.SubjectCode, StringComparer.Ordinal)
            .ThenBy(r => r.Source, StringComparer.Ordinal)
            .ToList();
    }

    private static List<RulePackageSubjectWeight>? ReadWeights(
        Dictionary<string, JsonElement> root,
        RulePackageValidationContext context,
        List<RulePackageDiagnostic> diagnostics)
    {
        const string path = "$.weights";
        if (!TryGetArray(root, "weights", path, diagnostics, out var items))
        {
            return null;
        }

        var rows = new List<RulePackageSubjectWeight>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (JsonElement item in items)
        {
            string itemPath = $"{path}[{index}]";
            index++;
            Dictionary<string, JsonElement>? row = ReadObject(item, itemPath, WeightProps, diagnostics);
            if (row is null)
            {
                continue;
            }

            string? level = row.ContainsKey("levelCode")
                ? ReadCatalogCode(row, "levelCode", itemPath, diagnostics, context, wildcardAllowed: true, CatalogKind.Level)
                : RulePackageFormat.Wildcard;
            string? subject = ReadCatalogCode(row, "subjectCode", itemPath, diagnostics, context, wildcardAllowed: false, CatalogKind.Subject);
            int? examWeightBps = ReadInteger(row, "examWeightBps", itemPath, 0, StageRuleEditing.WeightTotalBps, diagnostics);
            int? activityWeightBps = ReadInteger(row, "activityWeightBps", itemPath, 0, StageRuleEditing.WeightTotalBps, diagnostics);
            string? source = ReadSourceKind(row, "source", itemPath, diagnostics);

            if (examWeightBps is not null && activityWeightBps is not null
                && examWeightBps.Value + activityWeightBps.Value != StageRuleEditing.WeightTotalBps)
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.WeightSumMismatch, itemPath,
                    $"examWeightBps + activityWeightBps must equal {StageRuleEditing.WeightTotalBps} basis points (got {examWeightBps.Value + activityWeightBps.Value})."));
            }

            if (level is null || subject is null || examWeightBps is null || activityWeightBps is null || source is null
                || examWeightBps.Value + activityWeightBps.Value != StageRuleEditing.WeightTotalBps)
            {
                continue;
            }

            if (Duplicate(seen, [level, subject, source], itemPath, "subject weight", diagnostics))
            {
                continue;
            }

            rows.Add(new RulePackageSubjectWeight(level, subject, examWeightBps.Value, activityWeightBps.Value, source));
        }

        return rows
            .OrderBy(r => r.LevelCode, StringComparer.Ordinal)
            .ThenBy(r => r.SubjectCode, StringComparer.Ordinal)
            .ThenBy(r => r.Source, StringComparer.Ordinal)
            .ToList();
    }

    private static RulePackageAbsenceRisk? ReadAbsenceRisk(
        Dictionary<string, JsonElement> root, List<RulePackageDiagnostic> diagnostics)
    {
        const string path = "$.absenceRisk";
        if (!root.ContainsKey("absenceRisk"))
        {
            return null; // optional, clearly separate from official grading
        }

        if (!TryGetObject(root, "absenceRisk", path, AbsenceRiskProps, diagnostics, out var risk))
        {
            return null;
        }

        double? riskHours = ReadRequiredNumber(risk, "riskHours", path, diagnostics);
        double? criticalHours = ReadRequiredNumber(risk, "criticalHours", path, diagnostics);
        double? saturationHours = ReadRequiredNumber(risk, "saturationHours", path, diagnostics);
        double? rateGain = ReadRequiredNumber(risk, "rateGain", path, diagnostics);
        double? absenceWeight = ReadRequiredNumber(risk, "absenceWeight", path, diagnostics);
        double? disciplineWeight = ReadRequiredNumber(risk, "disciplineWeight", path, diagnostics);
        double? disciplineGain = ReadRequiredNumber(risk, "disciplineGain", path, diagnostics);

        if (riskHours is null || criticalHours is null || saturationHours is null || rateGain is null
            || absenceWeight is null || disciplineWeight is null || disciplineGain is null)
        {
            return null;
        }

        void NonNegative(string name, double? value)
        {
            if (value is not null && value.Value < 0)
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.InvalidRiskParameters, $"{path}.{name}",
                    $"'{name}' must not be negative."));
            }
        }

        NonNegative("riskHours", riskHours);
        NonNegative("criticalHours", criticalHours);
        NonNegative("rateGain", rateGain);
        NonNegative("absenceWeight", absenceWeight);
        NonNegative("disciplineWeight", disciplineWeight);
        NonNegative("disciplineGain", disciplineGain);

        if (saturationHours.Value <= 0)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InvalidRiskParameters, $"{path}.saturationHours",
                "'saturationHours' must be greater than zero; the absence scoring divides by it."));
        }

        if (criticalHours.Value < riskHours.Value)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InvalidRiskParameters, $"{path}.criticalHours",
                $"'criticalHours' ({Format(criticalHours.Value)}) must be at least 'riskHours' ({Format(riskHours.Value)})."));
        }

        if (riskHours.Value < 0 || criticalHours.Value < 0 || rateGain.Value < 0
            || absenceWeight.Value < 0 || disciplineWeight.Value < 0 || disciplineGain.Value < 0
            || saturationHours.Value <= 0 || criticalHours.Value < riskHours.Value)
        {
            return null;
        }

        return new RulePackageAbsenceRisk(
            riskHours.Value, criticalHours.Value, saturationHours.Value, rateGain.Value,
            absenceWeight.Value, disciplineWeight.Value, disciplineGain.Value);
    }

    private static string CatalogKindName(CatalogKind kind) => kind switch
    {
        CatalogKind.Level => "level",
        CatalogKind.Stream => "stream",
        _ => "subject",
    };

    private enum CatalogKind
    {
        Level,
        Stream,
        Subject,
    }

    private static string? ReadCatalogCode(
        Dictionary<string, JsonElement> map,
        string name,
        string path,
        List<RulePackageDiagnostic> diagnostics,
        RulePackageValidationContext context,
        bool wildcardAllowed,
        CatalogKind kind)
    {
        string? raw = ReadRequiredString(map, name, path, RulePackageFormat.MaxTextLength, diagnostics);
        if (raw is null)
        {
            return null;
        }

        string value = raw.Trim();
        if (value.Length == 0)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InvalidCatalogCode, $"{path}.{name}",
                $"'{name}' must not be blank."));
            return null;
        }

        if (value == RulePackageFormat.Wildcard)
        {
            if (wildcardAllowed)
            {
                return RulePackageFormat.Wildcard;
            }

            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InvalidCatalogCode, $"{path}.{name}",
                "'*' is not supported here; the wildcard sentinel applies only to levelCode/streamCode (coefficients) and levelCode (exam counts)."));
            return null;
        }

        string? canonical = kind switch
        {
            CatalogKind.Level => context.CanonicalLevel(value),
            CatalogKind.Stream => context.CanonicalStream(value),
            _ => context.CanonicalSubject(value),
        };

        if (canonical is null)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InvalidCatalogCode, $"{path}.{name}",
                $"'{value}' is not a known {CatalogKindName(kind)} code for cycle '{context.CycleCode.Trim()}' in the supplied destination catalog."));
            return null;
        }

        return canonical;
    }

    private static string? ReadSourceKind(
        Dictionary<string, JsonElement> map,
        string name,
        string path,
        List<RulePackageDiagnostic> diagnostics)
    {
        string? raw = ReadRequiredString(map, name, path, RulePackageFormat.MaxTextLength, diagnostics);
        if (raw is null)
        {
            return null;
        }

        string lower = raw.Trim().ToLowerInvariant();
        if (lower is not (RulePackageSourceKinds.Official or RulePackageSourceKinds.Custom))
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InvalidSourceKind, $"{path}.{name}",
                $"'{raw.Trim()}' is not a supported source kind; expected 'official' or 'custom'."));
            return null;
        }

        return lower;
    }

    private static DateOnly? ReadDate(
        Dictionary<string, JsonElement> map,
        string name,
        string path,
        List<RulePackageDiagnostic> diagnostics)
    {
        string? raw = ReadRequiredString(map, name, path, 10, diagnostics);
        if (raw is null)
        {
            return null;
        }

        if (!DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.InvalidApplicability, $"{path}.{name}",
                $"'{raw}' is not an ISO calendar date (yyyy-MM-dd)."));
            return null;
        }

        return date;
    }

    private static double? ReadRequiredNumber(
        Dictionary<string, JsonElement> map,
        string name,
        string path,
        List<RulePackageDiagnostic> diagnostics)
    {
        if (!map.TryGetValue(name, out JsonElement element))
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.MissingRequired, $"{path}.{name}",
                $"Required field '{name}' is missing."));
            return null;
        }

        return ReadFiniteNumber(element, $"{path}.{name}", diagnostics);
    }

    private static int? ReadInteger(
        Dictionary<string, JsonElement> map,
        string name,
        string path,
        int min,
        int max,
        List<RulePackageDiagnostic> diagnostics)
    {
        if (!map.TryGetValue(name, out JsonElement element))
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.MissingRequired, $"{path}.{name}",
                $"Required field '{name}' is missing."));
            return null;
        }

        double? value = ReadFiniteNumber(element, $"{path}.{name}", diagnostics);
        if (value is null)
        {
            return null;
        }

        if (value.Value != Math.Truncate(value.Value))
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.TypeMismatch, $"{path}.{name}",
                $"'{name}' must be an integer; got {Format(value.Value)}."));
            return null;
        }

        if (value.Value < min || value.Value > max)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.OutOfRange, $"{path}.{name}",
                $"'{name}' must be between {min} and {max}; got {Format(value.Value)}."));
            return null;
        }

        return (int)value.Value;
    }

    private static double? ReadFiniteNumber(
        JsonElement element, string path, List<RulePackageDiagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.Number)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.TypeMismatch, path,
                $"Expected a JSON number, found {element.ValueKind}."));
            return null;
        }

        double value;
        try
        {
            value = element.GetDouble();
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.NonFiniteNumber, path,
                "The value is not a finite number."));
            return null;
        }

        if (!double.IsFinite(value))
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.NonFiniteNumber, path,
                "The value is not a finite number."));
            return null;
        }

        return value == 0 ? 0.0 : value; // normalize -0 so canonical bytes are stable
    }

    private static string? ReadRequiredString(
        Dictionary<string, JsonElement> map,
        string name,
        string path,
        int maxLength,
        List<RulePackageDiagnostic> diagnostics)
    {
        if (!map.TryGetValue(name, out JsonElement element))
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.MissingRequired, $"{path}.{name}",
                $"Required field '{name}' is missing."));
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.TypeMismatch, $"{path}.{name}",
                $"Expected a JSON string for '{name}', found {element.ValueKind}."));
            return null;
        }

        string value = (element.GetString() ?? string.Empty).Trim();
        if (value.Length > maxLength)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.OutOfRange, $"{path}.{name}",
                $"'{name}' exceeds the {maxLength}-character limit."));
            return null;
        }

        return value;
    }

    private static string? ReadOptionalString(
        Dictionary<string, JsonElement> map,
        string name,
        string path,
        int maxLength,
        List<RulePackageDiagnostic> diagnostics)
    {
        if (!map.ContainsKey(name))
        {
            return null;
        }

        string? value = ReadRequiredString(map, name, path, maxLength, diagnostics);
        return string.IsNullOrEmpty(value) ? null : value; // blank notes normalize to absent
    }

    private static bool TryGetObject(
        Dictionary<string, JsonElement> map,
        string name,
        string path,
        IReadOnlySet<string> allowed,
        List<RulePackageDiagnostic> diagnostics,
        out Dictionary<string, JsonElement> value)
    {
        value = null!;
        if (!map.TryGetValue(name, out JsonElement element))
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.MissingRequired, path,
                $"Required section '{name}' is missing."));
            return false;
        }

        Dictionary<string, JsonElement>? nested = ReadObject(element, path, allowed, diagnostics);
        if (nested is null)
        {
            return false;
        }

        value = nested;
        return true;
    }

    private static bool TryGetArray(
        Dictionary<string, JsonElement> map,
        string name,
        string path,
        List<RulePackageDiagnostic> diagnostics,
        out List<JsonElement> value)
    {
        value = new List<JsonElement>();
        if (!map.TryGetValue(name, out JsonElement element))
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.MissingRequired, path,
                $"Required section '{name}' is missing."));
            return false;
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.TypeMismatch, path,
                $"Expected a JSON array for '{name}', found {element.ValueKind}."));
            return false;
        }

        foreach (JsonElement item in element.EnumerateArray())
        {
            if (value.Count >= RulePackageFormat.MaxRowsPerSection)
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.TooManyRows, path,
                    $"'{name}' exceeds the {RulePackageFormat.MaxRowsPerSection}-row limit."));
                return false;
            }

            value.Add(item);
        }

        return true;
    }

    private static bool Duplicate(
        HashSet<string> seen,
        string[] parts,
        string path,
        string what,
        List<RulePackageDiagnostic> diagnostics)
    {
        string key = string.Concat(parts.Select(part =>
            part.Length.ToString(CultureInfo.InvariantCulture) + ":" + part));
        if (seen.Add(key))
        {
            return false;
        }

        Add(diagnostics, new RulePackageDiagnostic(
            RulePackageDiagnosticCodes.DuplicateRuleKey, path,
            $"Duplicate {what} after normalization: {string.Join(" / ", parts)}."));
        return true;
    }

    private static Dictionary<string, JsonElement>? ReadObject(
        JsonElement element,
        string path,
        IReadOnlySet<string> allowed,
        List<RulePackageDiagnostic> diagnostics)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            Add(diagnostics, new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.TypeMismatch, path,
                $"Expected a JSON object, found {element.ValueKind}."));
            return null;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.DuplicateJsonProperty, path,
                    $"Duplicate JSON property '{property.Name}'."));
                continue;
            }

            if (!allowed.Contains(property.Name))
            {
                Add(diagnostics, new RulePackageDiagnostic(
                    RulePackageDiagnosticCodes.UnknownField, $"{path}.{property.Name}",
                    $"Unknown field '{property.Name}'."));
                continue;
            }

            map[property.Name] = property.Value;
        }

        return map;
    }

    private static HashSet<string> Props(params string[] names) =>
        new(names, StringComparer.Ordinal);

    private static string Format(double value) =>
        value.ToString("R", CultureInfo.InvariantCulture);

    private static void Add(List<RulePackageDiagnostic> diagnostics, RulePackageDiagnostic diagnostic)
    {
        if (diagnostics.Count < RulePackageFormat.MaxDiagnostics)
        {
            diagnostics.Add(diagnostic);
        }
        else if (diagnostics.Count == RulePackageFormat.MaxDiagnostics)
        {
            diagnostics.Add(new RulePackageDiagnostic(
                RulePackageDiagnosticCodes.TooManyErrors, "$",
                $"Further diagnostics were omitted after the first {RulePackageFormat.MaxDiagnostics} errors."));
        }
    }
}
