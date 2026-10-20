// Preflight policy and context validation before file validation.
// Ported from js/import-center/import-preflight-policy.js and import-context.js.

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
    string? PrimaryErrorCode = null);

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

        // 2. School year comparison
        string? fileYear = ImportNormalizer.NormalizeSchoolYear(fileMetadata?.SchoolYear);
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
                var dec = Decide(action, "schoolYear", "mismatch", "high", source);
                checks.Add(new PreflightCheck(
                    Key: "schoolYear",
                    Status: "mismatch",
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

        // 3. Institution Code / Name check
        if (!string.IsNullOrWhiteSpace(fileMetadata?.SchoolName))
        {
            // M4: compare the file's school *name* with the configured school
            // name, never with the institution code.
            string fileSchool = ImportNormalizer.NormalizeSchoolName(fileMetadata.SchoolName);
            string ctxSchool = ImportNormalizer.NormalizeSchoolName(context.InstitutionName);
            if (!string.IsNullOrEmpty(ctxSchool) && !string.IsNullOrEmpty(fileSchool) && fileSchool != ctxSchool)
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

        // 4. Cycle check based on parsed levels if available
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

        var blocking = checks.Where(c => c.IsBlocking).ToList();
        var warnings = checks.Where(c => !c.IsBlocking && c.Decision == PreflightDecision.RequireReview).ToList();
        string? primaryCode = blocking.FirstOrDefault()?.Code ?? warnings.FirstOrDefault()?.Code;

        return new PreflightResult(
            CanProceed: blocking.Count == 0,
            IsBlocked: blocking.Count > 0,
            RequiresReview: warnings.Count > 0,
            Checks: checks,
            BlockingChecks: blocking,
            WarningChecks: warnings,
            PrimaryErrorCode: primaryCode);
    }

    private static HashSet<string> DetectCyclesFromRows(IReadOnlyList<ImportRow> rows)
    {
        var cycles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows)
        {
            if (r.Values.TryGetValue("level", out string? levelVal) && !string.IsNullOrWhiteSpace(levelVal))
            {
                string key = ImportNormalizer.NormalizeKey(levelVal);
                if (key.Contains("اعدادي") || key.Contains("apic") || key.Contains("1ac") || key.Contains("2ac") || key.Contains("3ac"))
                {
                    cycles.Add(CycleCodes.Collegial);
                }
                else if (key.Contains("تاهيلي") || key.Contains("باكالوريا") || key.Contains("bac") || key.Contains("جذع") || key.Contains("tc"))
                {
                    cycles.Add(CycleCodes.Qualifiant);
                }
                else if (key.Contains("ابتدائي") || key.Contains("primary"))
                {
                    cycles.Add(CycleCodes.Primary);
                }
            }
        }
        return cycles;
    }

    // Accepts legacy short codes ("collegial"/"qualifiant") as well as the canonical ones.
    private static string CanonicalCycle(string? cycleCode) => cycleCode?.Trim().ToLowerInvariant() switch
    {
        "collegial" => CycleCodes.Collegial,
        "qualifiant" => CycleCodes.Qualifiant,
        var other => other ?? string.Empty
    };
}
