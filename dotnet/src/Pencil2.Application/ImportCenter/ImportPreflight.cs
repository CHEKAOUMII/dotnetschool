// Preflight policy and context validation before file validation.
// Ported from js/import-center/import-preflight-policy.js and import-context.js.

using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Application.Levels;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter;

public enum PreflightDecision
{
    Allow,
    RequireReview,
    Block
}

public sealed record PreflightCheck(
    string Key,
    string Status, // "match", "mismatch", "missing", "unknown", "info", "warning"
    string? Code = null,
    string? Source = null, // "explicit", "filename", "sheet", "derived"
    string? Confidence = "high", // "high", "medium", "low"
    string? Message = null,
    PreflightDecision Decision = PreflightDecision.Allow,
    bool IsBlocking = false);

public sealed record PreflightResult(
    bool CanProceed,
    bool IsBlocked,
    bool RequiresReview,
    IReadOnlyList<PreflightCheck> Checks,
    IReadOnlyList<PreflightCheck> BlockingChecks,
    IReadOnlyList<PreflightCheck> WarningChecks,
    string? PrimaryErrorCode = null)
{
    /// <summary>
    /// A destination switch the App layer may offer, set only when year and/or
    /// cycle mismatches are the sole blockers (design §4.1).
    /// </summary>
    public DestinationSwitch? Switch { get; init; }
}

public static class ImportPreflight
{
    private static readonly HashSet<string> HighRiskActions = new(StringComparer.OrdinalIgnoreCase)
    {
        // H18: these were lower-case/hyphenated strings, so they never matched the
        // enum name that Evaluate() passes ("StudentStatus").
        nameof(ImportKind.MassarStudents),
        nameof(ImportKind.Grades),
        nameof(ImportKind.Absences),
        nameof(ImportKind.StudentStatus),
        nameof(ImportKind.StudentArrivals),
        nameof(ImportKind.StudentDepartures),
        nameof(ImportKind.Orientation),
    };

    public static PreflightDecision Decide(
        string action,
        string key,
        string status,
        string? confidence = "high",
        string? source = "explicit")
    {
        bool highRisk = HighRiskActions.Contains(action);

        if (status is "match" or "info")
        {
            return PreflightDecision.Allow;
        }

        if (key == "templateVersion")
        {
            return (status is "missing" or "unknown" or "mismatch")
                ? PreflightDecision.Block
                : PreflightDecision.RequireReview;
        }

        if (key == "institutionName")
        {
            return PreflightDecision.RequireReview;
        }

        if (key == "schoolYear" && status == "mismatch")
        {
            return source == "filename"
                ? PreflightDecision.RequireReview
                : (highRisk ? PreflightDecision.Block : PreflightDecision.RequireReview);
        }

        if (key == "institutionCode" && status == "mismatch")
        {
            return highRisk ? PreflightDecision.Block : PreflightDecision.RequireReview;
        }

        if (key == "cycle" && status == "mismatch")
        {
            return highRisk && confidence == "high"
                ? PreflightDecision.Block
                : PreflightDecision.RequireReview;
        }

        if (key == "cycle" && status == "unknown")
        {
            return highRisk ? PreflightDecision.Block : PreflightDecision.RequireReview;
        }

        if (key is "semester" or "subject" or "studentCodes" && status != "match")
        {
            return (action.Equals(nameof(ImportKind.Grades), StringComparison.OrdinalIgnoreCase) ||
                    action.Equals(nameof(ImportKind.Absences), StringComparison.OrdinalIgnoreCase))
                ? PreflightDecision.Block
                : PreflightDecision.RequireReview;
        }

        return status is "warning" or "mismatch" or "missing" or "unknown"
            ? PreflightDecision.RequireReview
            : PreflightDecision.Allow;
    }

    public static PreflightResult Evaluate(
        ImportKind kind,
        string filePath,
        ImportContext context,
        SheetMetadata? fileMetadata = null,
        IReadOnlyList<ImportRow>? parsedRows = null,
        DateTime? fileLastModifiedUtc = null,
        DateTime? lastImportUtc = null,
        Func<string, string>? localize = null)
    {
        var checks = new List<PreflightCheck>();
        string action = kind.ToString();

        // 1. Destination context availability
        if (string.IsNullOrWhiteSpace(context.SchoolYear) || string.IsNullOrWhiteSpace(context.CycleCode))
        {
            var details = ImportPipeline.DestinationUnavailableDetails(context, localize);
            string message = details.Count > 0
                ? details[0]
                : "تعذر التحقق من وجهة الحفظ الحالية (السنة الدراسية أو السلك التعليمي غير محدد).";

            var check = new PreflightCheck(
                Key: "destinationContext",
                Status: "missing",
                Code: ImportErrorCodes.DestinationContextUnavailable,
                Message: message,
                Decision: PreflightDecision.Block,
                IsBlocking: true);
            return new PreflightResult(
                CanProceed: false,
                IsBlocked: true,
                RequiresReview: false,
                Checks: new[] { check },
                BlockingChecks: new[] { check },
                WarningChecks: Array.Empty<PreflightCheck>(),
                PrimaryErrorCode: ImportErrorCodes.DestinationContextUnavailable);
        }

        // NotesCC grade files own their identity cells; the generic name/level
        // checks would compare the wrong fields (design §4).
        if (kind == ImportKind.Grades && fileMetadata is not null && NotesCcMetadata.IsNotesCc(fileMetadata.Extra))
        {
            DestinationSwitch? suggestion = EvaluateNotesCc(checks, action, context, fileMetadata);
            AddStaleFileCheck(checks, fileLastModifiedUtc, lastImportUtc);
            return BuildResult(checks, suggestion);
        }

        if (kind == ImportKind.MassarStudents && parsedRows is not null)
        {
            DestinationSwitch? suggestion =
                EvaluateMassarStudentRoster(checks, action, filePath, context, fileMetadata, parsedRows);
            AddStaleFileCheck(checks, fileLastModifiedUtc, lastImportUtc);
            return BuildResult(checks, suggestion);
        }

        // 2. School year comparison
        string? schoolYearValue = fileMetadata?.SchoolYear;
        if (string.IsNullOrWhiteSpace(schoolYearValue) && kind == ImportKind.PprTeachers)
        {
            schoolYearValue = Value(fileMetadata?.Extra ?? EmptyMetadata, "ministry_year")
                ?? Value(fileMetadata?.Extra ?? EmptyMetadata, "schoolYear");
        }

        string? fileYear = ImportNormalizer.NormalizeSchoolYear(schoolYearValue);
        if (fileYear is null
            && kind == ImportKind.PprTeachers
            && int.TryParse(schoolYearValue, out int ministryStartYear)
            && ministryStartYear is >= 2000 and <= 2099)
        {
            fileYear = $"{ministryStartYear}/{ministryStartYear + 1}";
        }

        // Only an explicit, valid metadata year is a resolvable destination
        // year for a switch suggestion; a filename year stays review-only.
        string? explicitFileYear = fileYear;

        string? source = "explicit";
        if (string.IsNullOrEmpty(fileYear))
        {
            string fileName = System.IO.Path.GetFileName(filePath);
            fileYear = ImportNormalizer.NormalizeSchoolYear(fileName);
            source = "filename";
        }

        if (!string.IsNullOrEmpty(fileYear))
        {
            string? normalizedContextYear = ImportNormalizer.NormalizeSchoolYear(context.SchoolYear) ?? context.SchoolYear.Trim();
            if (!string.Equals(fileYear, normalizedContextYear, StringComparison.OrdinalIgnoreCase))
            {
                bool advisoryYear = kind is ImportKind.PprTeachers or ImportKind.FetTimetable;
                var dec = advisoryYear
                    ? PreflightDecision.Allow
                    : Decide(action, "schoolYear", "mismatch", "high", source);
                checks.Add(new PreflightCheck(
                    Key: "schoolYear",
                    Status: advisoryYear ? "warning" : "mismatch",
                    Code: ImportErrorCodes.SchoolYearMismatch,
                    Source: source,
                    Confidence: "high",
                    Message: $"السنة الدراسية في الملف ({fileYear}) لا تطابق السنة المختارة ({context.SchoolYear}).",
                    Decision: dec,
                    IsBlocking: dec == PreflightDecision.Block));
            }
            else
            {
                checks.Add(new PreflightCheck("schoolYear", "match", null, source, "high"));
            }
        }

        // PPR/FET readers publish the source institution as `school_code`. This
        // identity check is review-only for these imports: the user may confirm
        // files produced for a different or unconfigured institution.
        if ((kind is ImportKind.PprTeachers or ImportKind.FetTimetable) && fileMetadata is not null)
        {
            EvaluateReaderSchoolCode(checks, context, fileMetadata.Extra);
        }

        // Massar absence L1 carries the institution code (C2); L2/L3 normally
        // carry none, which is not by itself a finding.
        if (kind == ImportKind.Absences)
        {
            EvaluateAbsenceSchoolCode(checks, action, context, fileMetadata);
        }

        // 3. Institution Code / Name check
        if (!string.IsNullOrWhiteSpace(fileMetadata?.SchoolName))
        {
            // M4: compare the file's school *name* with the configured school
            // name, never with the institution code.
            string fileSchool = ImportNormalizer.NormalizeSchoolName(fileMetadata.SchoolName);
            string ctxSchool = ImportNormalizer.NormalizeSchoolName(context.InstitutionName);
            bool transferExport = kind is ImportKind.StudentArrivals or ImportKind.StudentDepartures;
            if (!string.IsNullOrEmpty(ctxSchool) && !string.IsNullOrEmpty(fileSchool) && fileSchool != ctxSchool
                && !(transferExport && ImportNormalizer.MatchesMassarTransferSchoolName(fileSchool, ctxSchool)))
            {
                var dec = Decide(action, "institutionName", "mismatch", "medium", "explicit");
                checks.Add(new PreflightCheck(
                    Key: "institutionName",
                    Status: "mismatch",
                    Code: ImportErrorCodes.InstitutionCodeMismatch,
                    Source: "explicit",
                    Confidence: "medium",
                    Message: $"اسم المؤسسة في الملف ({fileMetadata.SchoolName}) يختلف عن المؤسسة الحالية.",
                    Decision: dec,
                    IsBlocking: dec == PreflightDecision.Block));
            }
        }

        // 4. Cycle destination for absences/status/transfers: explicit
        // level+section evidence (and L1 nefstat for absences) decides between
        // known, unknown, and conflicting cycles, and only a resolvable
        // year/cycle destination may be offered as a switch suggestion.
        bool switchableDestination = kind is ImportKind.Absences
            or ImportKind.StudentStatus
            or ImportKind.StudentArrivals
            or ImportKind.StudentDepartures;
        if (switchableDestination)
        {
            string? resolvedCycle = EvaluateSwitchableCycleDestination(
                checks, action, context, kind, fileMetadata, parsedRows);
            AddStaleFileCheck(checks, fileLastModifiedUtc, lastImportUtc);
            return BuildResult(
                checks,
                SuggestSwitch(checks, explicitFileYear, resolvedCycle, context));
        }

        // Cycle check based on parsed levels if available (other kinds keep
        // their existing single-cycle detection).
        if (parsedRows is not null && parsedRows.Count > 0)
        {
            var detectedCycles = DetectCyclesFromRows(parsedRows);
            if (detectedCycles.Count == 1)
            {
                string detectedCycle = detectedCycles.First();
                if (!string.Equals(detectedCycle, CanonicalCycle(context.CycleCode), StringComparison.OrdinalIgnoreCase))
                {
                    var dec = Decide(action, "cycle", "mismatch", "high", "derived");
                    checks.Add(new PreflightCheck(
                        Key: "cycle",
                        Status: "mismatch",
                        Code: ImportErrorCodes.CycleMismatch,
                        Source: "derived",
                        Confidence: "high",
                        Message: $"المستويات الدراسية في الملف تنتمي إلى سلك ({detectedCycle}) مختلف عن السلك النشط ({context.CycleCode}).",
                        Decision: dec,
                        IsBlocking: dec == PreflightDecision.Block));
                }
            }
        }

        // 5. Stale file check
        AddStaleFileCheck(checks, fileLastModifiedUtc, lastImportUtc);
        return BuildResult(checks, null);
    }

    /// <summary>
    /// L1 absence school code: a non-empty actual code that differs from the
    /// configured code blocks under the existing high-risk policy. An absent
    /// code (normal for L2/L3) produces no check at all.
    /// </summary>
    private static void EvaluateAbsenceSchoolCode(
        List<PreflightCheck> checks,
        string action,
        ImportContext context,
        SheetMetadata? fileMetadata)
    {
        if (fileMetadata is null)
        {
            return;
        }

        string? fileCode = Value(fileMetadata.Extra, "school_code");
        if (fileCode is null)
        {
            return;
        }

        string contextCode = ImportNormalizer.Text(context.InstitutionCode);
        if (contextCode.Length == 0)
        {
            checks.Add(ReviewCheck(
                "institutionCode",
                "missing",
                ImportErrorCodes.InstitutionCodeMismatch,
                $"لم يتم إعداد رمز المؤسسة الحالي؛ تعذر التحقق من مطابقة رمز المؤسسة في الملف ({fileCode})."));
            return;
        }

        if (string.Equals(fileCode, contextCode, StringComparison.OrdinalIgnoreCase))
        {
            checks.Add(new PreflightCheck("institutionCode", "match", null, "reader", "high"));
            return;
        }

        PreflightDecision decision = Decide(action, "institutionCode", "mismatch", "high", "explicit");
        checks.Add(new PreflightCheck(
            Key: "institutionCode",
            Status: "mismatch",
            Code: ImportErrorCodes.InstitutionCodeMismatch,
            Source: "explicit",
            Confidence: "high",
            Message: $"رمز المؤسسة في الملف ({fileCode}) لا يطابق رمز المؤسسة الحالية ({contextCode}).",
            Decision: decision,
            IsBlocking: decision == PreflightDecision.Block));
    }

    /// <summary>
    /// Adds the cycle check for a switchable destination kind and returns the
    /// single resolved file cycle (or null when unknown/conflicting).
    /// </summary>
    private static string? EvaluateSwitchableCycleDestination(
        List<PreflightCheck> checks,
        string action,
        ImportContext context,
        ImportKind kind,
        SheetMetadata? fileMetadata,
        IReadOnlyList<ImportRow>? parsedRows)
    {
        (EducationCycleEvidence evidence, bool hasExplicitSignal) =
            CombineGenericCycleEvidence(kind, fileMetadata, parsedRows);

        if (evidence.IsConflict)
        {
            PreflightDecision decision = Decide(action, "cycle", "mismatch", "high", "derived");
            checks.Add(new PreflightCheck(
                Key: "cycle",
                Status: "conflict",
                Code: ImportErrorCodes.CycleMismatch,
                Source: "derived",
                Confidence: "high",
                Message: $"أدلة السلك التعليمي في الملف متعارضة ({string.Join("، ", evidence.CandidateCycles)}).",
                Decision: decision,
                IsBlocking: decision == PreflightDecision.Block));
            return null;
        }

        if (evidence.IsKnown)
        {
            string detectedCycle = evidence.CycleCode!;
            if (!EducationCycles.CyclesMatch(detectedCycle, context.CycleCode))
            {
                PreflightDecision decision = Decide(action, "cycle", "mismatch", "high", "derived");
                checks.Add(new PreflightCheck(
                    Key: "cycle",
                    Status: "mismatch",
                    Code: ImportErrorCodes.CycleMismatch,
                    Source: "derived",
                    Confidence: "high",
                    Message: $"المستويات الدراسية في الملف تنتمي إلى سلك ({detectedCycle}) مختلف عن السلك النشط ({context.CycleCode}).",
                    Decision: decision,
                    IsBlocking: decision == PreflightDecision.Block));
            }

            return detectedCycle;
        }

        if (hasExplicitSignal)
        {
            PreflightDecision decision = Decide(action, "cycle", "unknown", "high", "derived");
            checks.Add(new PreflightCheck(
                Key: "cycle",
                Status: "unknown",
                Code: ImportErrorCodes.CycleMismatch,
                Source: "derived",
                Confidence: "high",
                Message: "تعذر تحديد السلك التعليمي من بيانات الملف.",
                Decision: decision,
                IsBlocking: decision == PreflightDecision.Block));
        }

        return null;
    }

    /// <summary>
    /// Combines explicit cycle evidence from file metadata and parsed rows:
    /// metadata/row level and section for every switchable kind, plus the L1
    /// absence <c>nefstat</c> code. Identical row signals are classified once.
    /// </summary>
    private static (EducationCycleEvidence Evidence, bool HasExplicitSignal) CombineGenericCycleEvidence(
        ImportKind kind,
        SheetMetadata? fileMetadata,
        IReadOnlyList<ImportRow>? parsedRows)
    {
        var evidences = new List<EducationCycleEvidence>();
        var seen = new HashSet<(string? Section, string? Level)>();
        bool hasExplicitSignal = false;

        void AddTextEvidence(string? section, string? level)
        {
            if ((string.IsNullOrWhiteSpace(section) && string.IsNullOrWhiteSpace(level))
                || !seen.Add((section, level)))
            {
                return;
            }

            hasExplicitSignal = true;
            evidences.Add(MassarStudentCycleClassifier.ClassifyEvidence(section, level));
        }

        if (fileMetadata is not null)
        {
            AddTextEvidence(fileMetadata.Section, fileMetadata.Level);
            AddTextEvidence(
                MassarStudentCycleClassifier.ExplicitSection(fileMetadata.Extra),
                MassarStudentCycleClassifier.ExplicitLevel(fileMetadata.Extra));
            if (kind == ImportKind.Absences)
            {
                AddTextEvidence(null, Value(fileMetadata.Extra, "absence.nefstat"));
            }
            else if (kind is ImportKind.StudentArrivals or ImportKind.StudentDepartures)
            {
                AddTextEvidence(null, Value(fileMetadata.Extra, StudentTransferImport.WorkbookCycleMetadataKey));
            }
        }

        if (parsedRows is not null)
        {
            foreach (ImportRow row in parsedRows)
            {
                AddTextEvidence(
                    MassarStudentCycleClassifier.ExplicitSection(row.Values),
                    MassarStudentCycleClassifier.ExplicitLevel(row.Values));
            }
        }

        return (EducationCycles.CombineEvidence(evidences), hasExplicitSignal);
    }

    private static DestinationSwitch? EvaluateMassarStudentRoster(
        List<PreflightCheck> checks,
        string action,
        string filePath,
        ImportContext context,
        SheetMetadata? fileMetadata,
        IReadOnlyList<ImportRow> rows)
    {
        IReadOnlyList<MassarStudentYearEvidence> yearEvidence =
            MassarStudentRosterPolicy.ReadYearEvidence(rows, fileMetadata);
        string[] fileYears = yearEvidence
            .Select(item => item.SchoolYear)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        string? normalizedContextYear =
            ImportNormalizer.NormalizeSchoolYear(context.SchoolYear) ?? context.SchoolYear.Trim();
        string? source = fileYears.Length > 0 ? "explicit" : null;

        if (yearEvidence.FirstOrDefault(item => item.SchoolYear is null) is { } malformedYear)
        {
            string sheet = malformedYear.Sheet.Length > 0 ? $" في الورقة «{malformedYear.Sheet}»" : string.Empty;
            checks.Add(new PreflightCheck(
                Key: "schoolYear",
                Status: "invalid",
                Code: ImportErrorCodes.SchoolYearMismatch,
                Source: "explicit",
                Confidence: "high",
                Message: $"السنة الدراسية المكتوبة{sheet} ({malformedYear.RawValue}) غير صالحة.",
                Decision: PreflightDecision.Block,
                IsBlocking: true));
        }
        else if (fileYears.Length > 1)
        {
            checks.Add(new PreflightCheck(
                Key: "schoolYear",
                Status: "mismatch",
                Code: ImportErrorCodes.SchoolYearMismatch,
                Source: "explicit",
                Confidence: "high",
                Message: $"يتضمن الملف سنوات دراسية صريحة متعارضة ({string.Join("، ", fileYears)}).",
                Decision: PreflightDecision.Block,
                IsBlocking: true));
        }
        else if (fileYears.Length == 1)
        {
            string fileYear = fileYears[0];
            if (!string.Equals(fileYear, normalizedContextYear, StringComparison.OrdinalIgnoreCase))
            {
                checks.Add(new PreflightCheck(
                    Key: "schoolYear",
                    Status: "mismatch",
                    Code: ImportErrorCodes.SchoolYearMismatch,
                    Source: source,
                    Confidence: "high",
                    Message: $"السنة الدراسية في الملف ({fileYear}) لا تطابق السنة المختارة ({context.SchoolYear}).",
                    Decision: PreflightDecision.Block,
                    IsBlocking: true));
            }
            else
            {
                checks.Add(new PreflightCheck("schoolYear", "match", null, source, "high"));
            }
        }
        else
        {
            string? fileNameYear =
                ImportNormalizer.NormalizeSchoolYear(System.IO.Path.GetFileName(filePath));
            if (fileNameYear is not null)
            {
                if (!string.Equals(
                    fileNameYear,
                    normalizedContextYear,
                    StringComparison.OrdinalIgnoreCase))
                {
                    PreflightDecision decision =
                        Decide(action, "schoolYear", "mismatch", "high", "filename");
                    checks.Add(new PreflightCheck(
                        Key: "schoolYear",
                        Status: "mismatch",
                        Code: ImportErrorCodes.SchoolYearMismatch,
                        Source: "filename",
                        Confidence: "high",
                        Message: $"السنة الدراسية في اسم الملف ({fileNameYear}) لا تطابق السنة المختارة ({context.SchoolYear}).",
                        Decision: decision,
                        IsBlocking: decision == PreflightDecision.Block));
                }
                else
                {
                    checks.Add(new PreflightCheck(
                        "schoolYear", "match", null, "filename", "high"));
                }
            }
        }

        string destinationSchool =
            ImportNormalizer.NormalizeSchoolName(context.InstitutionName);
        if (destinationSchool.Length > 0)
        {
            foreach (MassarStudentInstitutionEvidence evidence in
                     MassarStudentRosterPolicy.ReadInstitutionEvidence(rows, fileMetadata))
            {
                if (string.Equals(
                    evidence.NormalizedName,
                    destinationSchool,
                    StringComparison.Ordinal))
                {
                    continue;
                }

                string group = evidence.Sheet.Length > 0
                    ? $" في الورقة «{evidence.Sheet}»"
                    : string.Empty;
                checks.Add(new PreflightCheck(
                    Key: "institutionName",
                    Status: "mismatch",
                    Code: ImportErrorCodes.InstitutionCodeMismatch,
                    Source: "explicit",
                    Confidence: "medium",
                    Message: $"اسم المؤسسة في الملف ({evidence.SchoolName}){group} يختلف عن المؤسسة الحالية.",
                    Decision: PreflightDecision.RequireReview,
                    IsBlocking: false));
            }
        }

        MassarStudentRosterAnalysis roster =
            MassarStudentRosterPolicy.Analyze(rows, context.CycleCode);
        string? foreignCycle = MassarStudentRosterPolicy.UniqueForeignCycle(roster);
        if (roster.IsPureConfidentForeign)
        {
            string sourceCycles = string.Join(
                "، ",
                roster.Rows
                    .Select(row => row.CycleCode!)
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal));
            checks.Add(new PreflightCheck(
                Key: "cycle",
                Status: "mismatch",
                Code: ImportErrorCodes.CycleMismatch,
                Source: "derived",
                Confidence: "high",
                Message: $"جميع الصفوف في الملف تنتمي إلى سلك ({sourceCycles}) مختلف عن السلك النشط ({context.CycleCode}).",
                Decision: PreflightDecision.Block,
                IsBlocking: true));
        }

        string? switchCycle = foreignCycle is CycleCodes.Collegial or CycleCodes.Qualifiant
            ? foreignCycle
            : null;
        string? switchYear = fileYears.Length == 1 ? fileYears[0] : null;
        return SuggestSwitch(checks, switchYear, switchCycle, context);
    }

    private static void EvaluateReaderSchoolCode(
        List<PreflightCheck> checks,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata)
    {
        string? fileCode = Value(metadata, "school_code");
        string contextCode = ImportNormalizer.Text(context.InstitutionCode);
        if (contextCode.Length == 0)
        {
            checks.Add(ReaderCodeReviewCheck(
                "missing",
                fileCode is null
                    ? "لم يتم إعداد رمز المؤسسة الحالية، كما أن رمز المؤسسة غير موجود في الملف."
                    : $"لم يتم إعداد رمز المؤسسة الحالية؛ تعذر التحقق من مطابقة رمز المؤسسة في الملف ({fileCode})."));
        }
        else if (fileCode is null)
        {
            checks.Add(ReaderCodeReviewCheck(
                "unknown",
                "رمز المؤسسة مفقود في الملف؛ تعذر التحقق من مطابقته."));
        }
        else if (!string.Equals(fileCode, contextCode, StringComparison.OrdinalIgnoreCase))
        {
            checks.Add(ReaderCodeReviewCheck(
                "mismatch",
                $"رمز المؤسسة في الملف ({fileCode}) لا يطابق رمز المؤسسة الحالية ({contextCode})."));
        }
        else
        {
            checks.Add(new PreflightCheck("institutionCode", "match", null, "reader", "high"));
        }
    }

    private static PreflightCheck ReaderCodeReviewCheck(string status, string message) =>
        ReviewCheck("institutionCode", status, ImportErrorCodes.InstitutionCodeMismatch, message)
            with { Source = "reader", Confidence = "high" };

    /// <summary>
    /// NotesCC checks (design §4). O5 is authoritative for the cycle, D9 is only a
    /// cross-check, D13 is authoritative for the year, and C5 is the school code.
    /// Returns a switch suggestion only when year/cycle mismatches are the sole
    /// blockers.
    /// </summary>
    private static DestinationSwitch? EvaluateNotesCc(
        List<PreflightCheck> checks,
        string action,
        ImportContext context,
        SheetMetadata metadata)
    {
        IReadOnlyDictionary<string, string?> extra = metadata.Extra;

        // Cycle: O5 prefix, cross-checked with D9.
        NotesCcCycleResolution cycle = NotesCcCycle.Resolve(
            Value(extra, NotesCcMetadataKeys.LevelCode),
            Value(extra, NotesCcMetadataKeys.LevelLabel));

        if (cycle.LabelMismatch)
        {
            checks.Add(new PreflightCheck(
                Key: "notesccConsistency",
                Status: "mismatch",
                Code: ImportErrorCodes.NotesCcInconsistent,
                Source: "sheet",
                Confidence: "high",
                Message: $"بيانات السلك في الملف متناقضة: الخلية O5 ({cycle.Prefix}) تشير إلى {CycleLabelAr(cycle.CycleCode)} بينما المستوى D9 ({Value(extra, NotesCcMetadataKeys.LevelLabel)}) يشير إلى {CycleLabelAr(cycle.LabelCycleCode)}.",
                Decision: PreflightDecision.Block,
                IsBlocking: true));
        }

        if (!cycle.IsKnown)
        {
            checks.Add(new PreflightCheck(
                Key: "cycle",
                Status: "unknown",
                Code: ImportErrorCodes.CycleMismatch,
                Source: "sheet",
                Confidence: "high",
                Message: $"سلك الملف (الخلية O5: {cycle.Prefix}) غير معروف؛ الملفات الابتدائية غير مدعومة حالياً.",
                Decision: PreflightDecision.Block,
                IsBlocking: true));
        }
        else if (!string.Equals(
            cycle.CycleCode,
            CanonicalCycle(context.CycleCode),
            StringComparison.OrdinalIgnoreCase))
        {
            checks.Add(new PreflightCheck(
                Key: "cycle",
                Status: "mismatch",
                Code: ImportErrorCodes.CycleMismatch,
                Source: "sheet",
                Confidence: "high",
                Message: $"سلك الملف ({CycleLabelAr(cycle.CycleCode)}) يختلف عن السلك النشط ({CycleLabelAr(context.CycleCode)}).",
                Decision: PreflightDecision.Block,
                IsBlocking: true));
        }
        else
        {
            checks.Add(new PreflightCheck("cycle", "match", null, "sheet", "high"));
        }

        // Institution code: C5. The name-based check is deliberately skipped.
        string fileCode = Value(extra, NotesCcMetadataKeys.SchoolCode) ?? string.Empty;
        string contextCode = ImportNormalizer.Text(context.InstitutionCode);
        if (contextCode.Length == 0)
        {
            checks.Add(ReviewCheck(
                "institutionCode",
                "missing",
                ImportErrorCodes.InstitutionCodeMismatch,
                $"لم يتم إعداد رمز المؤسسة الحالي؛ تعذر التحقق من مطابقة رمز المؤسسة في الملف ({fileCode})."));
        }
        else if (fileCode.Length == 0)
        {
            checks.Add(ReviewCheck(
                "institutionCode",
                "unknown",
                ImportErrorCodes.InstitutionCodeMismatch,
                "رمز المؤسسة مفقود في الملف؛ تعذر التحقق من مطابقته."));
        }
        else if (!string.Equals(fileCode, contextCode, StringComparison.OrdinalIgnoreCase))
        {
            checks.Add(new PreflightCheck(
                Key: "institutionCode",
                Status: "mismatch",
                Code: ImportErrorCodes.InstitutionCodeMismatch,
                Source: "sheet",
                Confidence: "high",
                Message: $"رمز المؤسسة في الملف ({fileCode}) لا يطابق رمز المؤسسة الحالية ({contextCode}).",
                Decision: PreflightDecision.Block,
                IsBlocking: true));
        }
        else
        {
            checks.Add(new PreflightCheck("institutionCode", "match", null, "sheet", "high"));
        }

        // Year: D13 is authoritative; M5 only warns.
        NotesCcYearResolution year = NotesCcYear.Resolve(
            Value(extra, NotesCcMetadataKeys.YearLabel),
            Value(extra, NotesCcMetadataKeys.YearId));
        string? fileYear = year.SchoolYear;

        if (fileYear is null)
        {
            checks.Add(new PreflightCheck(
                Key: "schoolYear",
                Status: "missing",
                Code: ImportErrorCodes.SchoolYearMismatch,
                Source: "sheet",
                Confidence: "high",
                Message: "تعذر قراءة السنة الدراسية من الخلية D13؛ لا يمكن التحقق من وجهة الحفظ.",
                Decision: PreflightDecision.Block,
                IsBlocking: true));
        }
        else
        {
            string normalizedContextYear =
                ImportNormalizer.NormalizeSchoolYear(context.SchoolYear) ?? context.SchoolYear.Trim();
            if (!string.Equals(fileYear, normalizedContextYear, StringComparison.OrdinalIgnoreCase))
            {
                checks.Add(new PreflightCheck(
                    Key: "schoolYear",
                    Status: "mismatch",
                    Code: ImportErrorCodes.SchoolYearMismatch,
                    Source: "sheet",
                    Confidence: "high",
                    Message: $"السنة الدراسية في الملف ({fileYear}) لا تطابق السنة المختارة ({context.SchoolYear}).",
                    Decision: PreflightDecision.Block,
                    IsBlocking: true));
            }
            else
            {
                checks.Add(new PreflightCheck("schoolYear", "match", null, "sheet", "high"));
            }
        }

        if (year.YearIdMatches == false)
        {
            int expectedId = year.StartYear!.Value - NotesCcYear.YearIdOffset;
            checks.Add(ReviewCheck(
                "yearId",
                "mismatch",
                ImportErrorCodes.YearIdMismatch,
                $"معرّف السنة في الخلية M5 ({year.YearId}) لا يطابق السنة D13 ({fileYear})؛ المتوقع {expectedId}. سيتم اعتماد D13."));
        }

        string teachingType = ImportNormalizer.ToLatinDigits(
            Value(extra, NotesCcMetadataKeys.TeachingType)).Trim();
        if (!string.Equals(teachingType, "1", StringComparison.Ordinal))
        {
            checks.Add(ReviewCheck(
                "teachingType",
                "warning",
                ImportErrorCodes.TeachingTypeUnsupported,
                $"نوع التعليم في الملف ({teachingType}) ليس «عام» (1)."));
        }

        // Subject: K5 first, O11 fallback and label cross-check.
        NotesCcSubjectResolution subject = NotesCcSubjectResolver.Resolve(extra);
        if (!subject.IsResolved)
        {
            PreflightDecision decision = Decide(action, "subject", "missing");
            checks.Add(new PreflightCheck(
                Key: "subject",
                Status: "missing",
                Code: ImportErrorCodes.SubjectUnresolved,
                Source: "sheet",
                Confidence: "high",
                Message: "تعذر تحديد المادة من الخلية K5 أو تسمية O11.",
                Decision: decision,
                IsBlocking: decision == PreflightDecision.Block));
        }
        else
        {
            checks.Add(new PreflightCheck("subject", "match", null, "sheet", "high"));
            if (subject.LabelMismatch)
            {
                checks.Add(ReviewCheck(
                    "subjectLabel",
                    "warning",
                    ImportErrorCodes.SubjectLabelMismatch,
                    $"تسمية المادة في الملف ({Value(extra, NotesCcMetadataKeys.SubjectLabel)}) لا تطابق رمز مسار ({subject.Code}). سيتم اعتماد رمز مسار."));
            }
        }

        // Semester: D11.
        string? semester = NotesCcSemester.Resolve(Value(extra, NotesCcMetadataKeys.Session));
        if (semester is null)
        {
            PreflightDecision decision = Decide(action, "semester", "missing");
            checks.Add(new PreflightCheck(
                Key: "semester",
                Status: "missing",
                Code: ImportErrorCodes.SemesterUnresolved,
                Source: "sheet",
                Confidence: "high",
                Message: $"تعذر تحديد الدورة من الخلية D11 ({Value(extra, NotesCcMetadataKeys.Session)}).",
                Decision: decision,
                IsBlocking: decision == PreflightDecision.Block));
        }
        else
        {
            checks.Add(new PreflightCheck("semester", "match", null, "sheet", "high"));
        }

        // Assessments: every row-15 marker must be known except #100#.
        IReadOnlyList<NotesCcAssessmentColumn> columns = NotesCcMetadata.ReadAssessmentColumns(extra);
        bool hasUnknownMarker = false;
        bool hasActiveAssessment = false;
        var headerMismatches = new List<string>();
        foreach (NotesCcAssessmentColumn column in columns)
        {
            NotesCcAssessment? assessment = NotesCcAssessments.ResolveMarker(column.Marker);
            if (assessment is null)
            {
                hasUnknownMarker = true;
                continue;
            }

            if (assessment.IsIgnored)
            {
                continue;
            }

            hasActiveAssessment = true;
            if (!NotesCcAssessments.HeaderMatches(column.Marker, column.Header))
            {
                headerMismatches.Add(column.Column);
            }
        }

        if (hasUnknownMarker || !hasActiveAssessment)
        {
            string detail = hasUnknownMarker
                ? $"يحتوي الملف على رمز تقييم غير معروف: {string.Join(", ", columns.Select(c => c.Marker).Distinct(StringComparer.Ordinal))}."
                : "لا يحتوي الملف على عمود تقييم معروف (باستثناء ملاحظات الأستاذ).";
            checks.Add(new PreflightCheck(
                Key: "assessment",
                Status: "missing",
                Code: ImportErrorCodes.AssessmentUnresolved,
                Source: "sheet",
                Confidence: "high",
                Message: detail,
                Decision: PreflightDecision.Block,
                IsBlocking: true));
        }
        else
        {
            checks.Add(new PreflightCheck("assessment", "match", null, "sheet", "high"));
        }

        if (headerMismatches.Count > 0)
        {
            checks.Add(ReviewCheck(
                "assessmentLabel",
                "warning",
                ImportErrorCodes.AssessmentLabelMismatch,
                $"عنوان الفرض في الأعمدة ({string.Join("، ", headerMismatches)}) لا يطابق رمز الصف 15. سيتم اعتماد الرمز."));
        }

        return SuggestSwitch(checks, fileYear, cycle.CycleCode, context);
    }

    private static DestinationSwitch? SuggestSwitch(
        IReadOnlyList<PreflightCheck> checks,
        string? fileYear,
        string? fileCycle,
        ImportContext context)
    {
        // Never mislead with a destination switch when the institution itself
        // mismatches, or when a mismatched year/cycle has no resolvable
        // destination (conflicting/unknown evidence, malformed explicit year).
        if (checks.Any(c => c.Key is "institutionName" or "institutionCode"
                && string.Equals(c.Status, "mismatch", StringComparison.Ordinal)))
        {
            return null;
        }

        if (checks.Any(c => c.Key == "schoolYear"
                && string.Equals(c.Status, "mismatch", StringComparison.Ordinal)
                && fileYear is null))
        {
            return null;
        }

        if (checks.Any(c => c.Key == "cycle"
                && !string.Equals(c.Status, "match", StringComparison.Ordinal)
                && fileCycle is null))
        {
            return null;
        }

        List<PreflightCheck> blocking = checks.Where(c => c.IsBlocking).ToList();
        if (blocking.Count == 0
            || blocking.Any(c => c.Key is not ("schoolYear" or "cycle")
                || !string.Equals(c.Status, "mismatch", StringComparison.Ordinal)))
        {
            return null;
        }

        bool yearMismatch = blocking.Any(c => c.Key == "schoolYear");
        bool cycleMismatch = blocking.Any(c => c.Key == "cycle");
        if ((yearMismatch && fileYear is null) || (cycleMismatch && fileCycle is null))
        {
            return null;
        }

        return new DestinationSwitch(
            yearMismatch ? fileYear : null,
            cycleMismatch ? fileCycle : null,
            CycleLabelAr(cycleMismatch ? fileCycle : context.CycleCode));
    }

    private static void AddStaleFileCheck(
        List<PreflightCheck> checks,
        DateTime? fileLastModifiedUtc,
        DateTime? lastImportUtc)
    {
        if (fileLastModifiedUtc.HasValue && lastImportUtc.HasValue && fileLastModifiedUtc.Value < lastImportUtc.Value)
        {
            checks.Add(new PreflightCheck(
                Key: "staleFile",
                Status: "warning",
                Code: "STALE_FILE",
                Source: "mtime",
                Confidence: "high",
                Message: $"هذا الملف قديم يعود لتاريخ {fileLastModifiedUtc.Value:dd/MM/yyyy HH:mm}، بينما آخر استيراد كان بتاريخ {lastImportUtc.Value:dd/MM/yyyy HH:mm}.",
                Decision: PreflightDecision.RequireReview,
                IsBlocking: false));
        }
    }

    private static PreflightResult BuildResult(
        List<PreflightCheck> checks,
        DestinationSwitch? suggestion)
    {
        var blocking = checks.Where(c => c.IsBlocking).ToList();
        var reviewChecks = checks
            .Where(c => !c.IsBlocking && c.Decision == PreflightDecision.RequireReview)
            .ToList();
        var warnings = checks
            .Where(c => !c.IsBlocking
                && (c.Decision == PreflightDecision.RequireReview
                    || string.Equals(c.Status, "warning", StringComparison.Ordinal)))
            .ToList();
        string? primaryCode = blocking.FirstOrDefault()?.Code ?? reviewChecks.FirstOrDefault()?.Code;

        return new PreflightResult(
            CanProceed: blocking.Count == 0,
            IsBlocked: blocking.Count > 0,
            RequiresReview: reviewChecks.Count > 0,
            Checks: checks,
            BlockingChecks: blocking,
            WarningChecks: warnings,
            PrimaryErrorCode: primaryCode)
        {
            Switch = suggestion,
        };
    }

    private static PreflightCheck ReviewCheck(string key, string status, string code, string message) =>
        new(
            Key: key,
            Status: status,
            Code: code,
            Source: "sheet",
            Confidence: "medium",
            Message: message,
            Decision: PreflightDecision.RequireReview,
            IsBlocking: false);

    private static string? Value(IReadOnlyDictionary<string, string?> metadata, string key)
    {
        if (metadata.TryGetValue(key, out string? value))
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        foreach ((string currentKey, string? currentValue) in metadata)
        {
            if (string.Equals(currentKey, key, StringComparison.OrdinalIgnoreCase))
            {
                return string.IsNullOrWhiteSpace(currentValue) ? null : currentValue.Trim();
            }
        }

        return null;
    }

    private static readonly IReadOnlyDictionary<string, string?> EmptyMetadata =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

    public static string CycleLabelAr(string? cycleCode) => CanonicalCycle(cycleCode) switch
    {
        CycleCodes.Collegial => "الثانوي الإعدادي",
        CycleCodes.Qualifiant => "الثانوي التأهيلي",
        CycleCodes.Primary => "الابتدائي",
        _ => cycleCode?.Trim() ?? string.Empty,
    };

    private static HashSet<string> DetectCyclesFromRows(IReadOnlyList<ImportRow> rows)
    {
        var cycles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            if (r.Values.TryGetValue("level", out string? levelVal) && !string.IsNullOrWhiteSpace(levelVal))
            {
                string? cycle = DetectCycleFromLevelLabel(levelVal);
                if (cycle is not null)
                {
                    cycles.Add(cycle);
                }
            }
        }
        return cycles;
    }

    /// <summary>
    /// Maps a free-text level label to its cycle through the shared cycle
    /// evidence classifier, or null when unrecognized or conflicting. Shared
    /// with the NotesCC D9 cross-check (design §3.3), where it is compared
    /// only — the O5 prefix stays authoritative there.
    /// </summary>
    public static string? DetectCycleFromLevelLabel(string? levelLabel)
    {
        if (string.IsNullOrWhiteSpace(levelLabel))
        {
            return null;
        }

        EducationCycleEvidence evidence =
            MassarStudentCycleClassifier.ClassifyEvidence(null, levelLabel);
        return evidence.IsKnown ? evidence.CycleCode : null;
    }

    public static EducationCycleEvidence ResolveMassarCycleEvidence(string? section, string? level) =>
        MassarStudentCycleClassifier.ClassifyEvidence(section, level);

    // Accepts legacy short codes ("collegial"/"qualifiant"/"college") as well as
    // the canonical ones; unrecognized codes pass through trimmed (fail closed
    // at comparison sites, which compare against canonical constants).
    private static string CanonicalCycle(string? cycleCode) =>
        EducationCycles.CanonicalizeCycleCode(cycleCode) ?? cycleCode?.Trim() ?? string.Empty;
}
