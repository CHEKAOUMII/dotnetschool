using System.Globalization;
using System.Text.RegularExpressions;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.ImportCenter.Ppr;

public sealed class PprTeachersValidator : IKindImportValidator
{
    private static readonly IReadOnlyDictionary<string, string?> EmptyMetadata =
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex PprPattern = new(@"^[0-9]{5,9}$", RegexOptions.Compiled);
    private static readonly Regex LeadingYearPattern = new(@"^(\d{4})", RegexOptions.Compiled);
    private static readonly Regex TrailingYearPattern = new(@"(\d{4})$", RegexOptions.Compiled);
    private static readonly string[] DateRangeFlags =
    [
        "date_out_of_range",
        "birth_date_out_of_range",
        "hire_date_out_of_range",
    ];
    private static readonly string[] DateFields =
    [
        "birth_date",
        "birth_date_raw",
        "hire_date",
        "hire_date_raw",
        "birth_year",
        "hire_year",
        "AN_NAIS",
        "DATE_REC",
    ];

    private readonly ITeacherRepository _teachers;
    private readonly IAffiliationRepository _affiliations;

    public PprTeachersValidator(
        ITeacherRepository teachers,
        IAffiliationRepository affiliations)
    {
        ArgumentNullException.ThrowIfNull(teachers);
        ArgumentNullException.ThrowIfNull(affiliations);
        _teachers = teachers;
        _affiliations = affiliations;
    }

    public ImportKind Kind => ImportKind.PprTeachers;

    public Task<ImportReviewReport> ValidateAsync(
        IReadOnlyList<ImportRow> rows,
        string fileName,
        ImportContext context,
        CancellationToken ct = default) =>
        ValidateAsync(rows, fileName, context, EmptyMetadata, ct);

    public async Task<ImportReviewReport> ValidateAsync(
        IReadOnlyList<ImportRow> rows,
        string fileName,
        ImportContext context,
        IReadOnlyDictionary<string, string?> metadata,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(context);

        IReadOnlyList<Teacher> storedTeachers = ListStoredTeachers(context.SchoolYear, ct);
        IReadOnlyDictionary<string, Teacher> storedByPpr = IndexStoredTeachers(storedTeachers);
        IReadOnlyDictionary<string, bool> institutionCycles =
            await LoadInstitutionCyclesAsync(rows, ct).ConfigureAwait(false);
        var validationContext = new ValidationContext(
            ReadField(metadata ?? EmptyMetadata, "school_code"),
            storedByPpr,
            institutionCycles);
        ValidationSummary summary = ValidateRows(rows, validationContext, ct);
        summary.Warnings.AddRange(BuildMissingTeacherWarnings(storedTeachers, summary.FilePprs));
        return BuildReview(fileName, rows.Count, context.SchoolYear, summary);
    }

    private List<Teacher> ListStoredTeachers(string schoolYear, CancellationToken ct) =>
        _teachers.List(schoolYear, ct)
            .Where(teacher => teacher.DeletedAt is null)
            .OrderBy(teacher => teacher.Id)
            .ToList();

    private static Dictionary<string, Teacher> IndexStoredTeachers(
        IReadOnlyList<Teacher> storedTeachers)
    {
        var storedByPpr = new Dictionary<string, Teacher>(StringComparer.Ordinal);
        foreach (Teacher teacher in storedTeachers)
        {
            string ppr = NormalizePpr(teacher.Ppr);
            if (ppr.Length > 0)
            {
                storedByPpr.TryAdd(ppr, teacher);
            }
        }

        return storedByPpr;
    }

    private async Task<IReadOnlyDictionary<string, bool>> LoadInstitutionCyclesAsync(
        IReadOnlyList<ImportRow> rows,
        CancellationToken ct)
    {
        string[] cycles = rows
            .Select(ReadCycles)
            .SelectMany(parsedCycles => parsedCycles.Mapped)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(cycle => cycle, StringComparer.Ordinal)
            .ToArray();
        var institutionCycles = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (string cycle in cycles)
        {
            ct.ThrowIfCancellationRequested();
            institutionCycles[cycle] = await _affiliations
                .IsInstitutionCycleAsync(cycle, ct)
                .ConfigureAwait(false);
        }

        return institutionCycles;
    }

    private static ValidationSummary ValidateRows(
        IReadOnlyList<ImportRow> rows,
        ValidationContext context,
        CancellationToken ct)
    {
        var summary = new ValidationSummary();
        var seenPprs = new HashSet<string>(StringComparer.Ordinal);
        foreach (ImportRow row in rows)
        {
            ct.ThrowIfCancellationRequested();
            summary.Add(ValidateRow(row, context, seenPprs));
        }

        return summary;
    }

    private static RowOutcome ValidateRow(
        ImportRow row,
        ValidationContext context,
        HashSet<string> seenPprs)
    {
        IdentityValidation identity = ValidatePpr(row, seenPprs);
        var rejects = identity.Rejects.ToList();
        if (ReadField(row.Values, "full_name") is null
            && ReadField(row.Values, "full_name_fr") is null)
        {
            rejects.Add(new RowReject(row.RowNumber, ImportErrorCodes.TeacherNameMissing, "اسم الأستاذ مفقود."));
        }

        PprChangeKind? change = rejects.Count == 0
            ? ClassifyChange(context.StoredByPpr, identity.Ppr, row)
            : null;
        return new RowOutcome(
            identity.Ppr,
            rejects,
            BuildRowWarnings(row, context),
            change);
    }

    private static IdentityValidation ValidatePpr(ImportRow row, HashSet<string> seenPprs)
    {
        string ppr = NormalizePpr(ReadField(row.Values, "ppr"));
        var rejects = new List<RowReject>();
        if (ppr.Length == 0)
        {
            rejects.Add(new RowReject(row.RowNumber, ImportErrorCodes.PprMissing, "رقم التأجير PPR مفقود."));
        }
        else if (!PprPattern.IsMatch(ppr))
        {
            rejects.Add(new RowReject(
                row.RowNumber,
                ImportErrorCodes.PprInvalid,
                $"رقم التأجير PPR ({ppr}) يجب أن يتكون من 5 إلى 9 أرقام."));
        }
        else if (!seenPprs.Add(ppr))
        {
            rejects.Add(new RowReject(
                row.RowNumber,
                ImportErrorCodes.PprDuplicate,
                $"رقم التأجير PPR ({ppr}) مكرر؛ تم اعتماد ظهوره الأول فقط."));
        }

        return new IdentityValidation(ppr, rejects);
    }

    private static PprChangeKind ClassifyChange(
        IReadOnlyDictionary<string, Teacher> storedByPpr,
        string ppr,
        ImportRow row)
    {
        if (!storedByPpr.TryGetValue(ppr, out Teacher? storedTeacher))
        {
            return PprChangeKind.New;
        }

        return HasImportChanges(storedTeacher, row)
            ? PprChangeKind.Updated
            : PprChangeKind.Unchanged;
    }

    private static List<RowReject> BuildRowWarnings(ImportRow row, ValidationContext context)
    {
        var warnings = BuildCycleWarnings(row, context.InstitutionCycles);
        warnings.AddRange(BuildFunctionWarnings(row));
        warnings.AddRange(BuildOtherSchoolWarnings(row, context.SchoolCode));
        warnings.AddRange(BuildDateWarnings(row));
        return warnings;
    }

    private static List<RowReject> BuildCycleWarnings(
        ImportRow row,
        IReadOnlyDictionary<string, bool> institutionCycles)
    {
        ParsedCycleCodes parsedCycles = ReadCycles(row);
        var warnings = new List<RowReject>();
        AddEmptyCycleWarning(row, parsedCycles, warnings);
        AddUnknownCycleWarning(row, parsedCycles.Unknown, warnings);
        AddForeignCycleWarnings(row, parsedCycles.Mapped, institutionCycles, warnings);
        return warnings;
    }

    private static void AddEmptyCycleWarning(
        ImportRow row,
        ParsedCycleCodes parsedCycles,
        List<RowReject> warnings)
    {
        if (parsedCycles.Mapped.Count == 0 && parsedCycles.Unknown.Count == 0)
        {
            warnings.Add(new RowReject(
                row.RowNumber,
                ImportErrorCodes.PprCycleEmpty,
                "لا يتضمن ملف الوزارة سلكاً تعليمياً معروفاً لهذا الأستاذ."));
        }
    }

    private static void AddUnknownCycleWarning(
        ImportRow row,
        IReadOnlyList<string> unknownCycles,
        List<RowReject> warnings)
    {
        if (unknownCycles.Count > 0)
        {
            warnings.Add(new RowReject(
                row.RowNumber,
                ImportErrorCodes.PprCycleUnknown,
                $"رموز الأسلاك التالية غير معروفة: {string.Join(", ", unknownCycles)}."));
        }
    }

    private static void AddForeignCycleWarnings(
        ImportRow row,
        IReadOnlyList<string> mappedCycles,
        IReadOnlyDictionary<string, bool> institutionCycles,
        List<RowReject> warnings)
    {
        foreach (string cycle in mappedCycles.Where(cycle => !institutionCycles[cycle]))
        {
            warnings.Add(new RowReject(
                row.RowNumber,
                ImportErrorCodes.PprCycleNotInInstitution,
                $"السلك {cycle} المرتبط بالأستاذ غير مهيأ لهذه المؤسسة."));
        }
    }

    private static ParsedCycleCodes ReadCycles(ImportRow row)
    {
        var mappedCycles = new List<string>();
        var unknownCycles = new List<string>();
        foreach (string rawCycle in SplitCodes(ReadField(row.Values, "cycle_codes")))
        {
            string? mappedCycle = MapCycle(rawCycle);
            AddDistinct(mappedCycle ?? rawCycle, mappedCycle is null ? unknownCycles : mappedCycles);
        }

        foreach (string unknownCycle in SplitCodes(ReadField(row.Values, "unknown_cycle_codes")))
        {
            AddDistinct(unknownCycle, unknownCycles);
        }

        return new ParsedCycleCodes(mappedCycles, unknownCycles);
    }

    private static void AddDistinct(string cycle, List<string> cycles)
    {
        if (!cycles.Contains(cycle, StringComparer.OrdinalIgnoreCase))
        {
            cycles.Add(cycle);
        }
    }

    private static List<RowReject> BuildFunctionWarnings(ImportRow row)
    {
        string? functionCode = ReadField(row.Values, "function_code");
        if (functionCode is null)
        {
            return [new RowReject(row.RowNumber, ImportErrorCodes.PprFunctionEmpty, "رمز الوظيفة فارغ.")];
        }

        return string.Equals(functionCode, "E001", StringComparison.OrdinalIgnoreCase)
            && !HasService(row.Values)
                ? [new RowReject(
                    row.RowNumber,
                    ImportErrorCodes.PprTeacherNoService,
                    "الأستاذ مصنف للتدريس في ملف الوزارة لكنه لا يملك حصص خدمة.")]
                : new List<RowReject>();
    }

    private static List<RowReject> BuildOtherSchoolWarnings(ImportRow row, string? schoolCode)
    {
        string? lastSchoolCode = ReadField(row.Values, "last_etab");
        if (schoolCode is null
            || lastSchoolCode is null
            || string.Equals(lastSchoolCode, schoolCode, StringComparison.OrdinalIgnoreCase))
        {
            return new List<RowReject>();
        }

        return [new RowReject(
            row.RowNumber,
            ImportErrorCodes.PprOtherSchool,
            $"آخر مؤسسة مسجلة للأستاذ ({lastSchoolCode}) تختلف عن مؤسسة الملف ({schoolCode}).")];
    }

    private static List<RowReject> BuildDateWarnings(ImportRow row) =>
        HasOutOfRangeDate(row.Values)
            ? [new RowReject(
                row.RowNumber,
                ImportErrorCodes.PprDateOutOfRange,
                "تاريخ الازدياد أو التوظيف خارج النطاق المقبول (1900–2100) وتم تجاهله.")]
            : new List<RowReject>();

    private static List<RowReject> BuildMissingTeacherWarnings(
        IReadOnlyList<Teacher> storedTeachers,
        HashSet<string> filePprs) =>
        storedTeachers
            .Where(teacher => teacher.Source == TeacherQuery.SourceMinistryFile)
            .Where(teacher => IsMissingFromFile(teacher, filePprs))
            .OrderBy(teacher => NormalizePpr(teacher.Ppr), StringComparer.Ordinal)
            .ThenBy(teacher => teacher.Id)
            .Select(teacher => new RowReject(
                0,
                ImportErrorCodes.PprNotInFile,
                $"الأستاذ «{teacher.FullName}» ذو رقم التأجير PPR ({NormalizePpr(teacher.Ppr)}) محفوظ من ملف الوزارة لكنه غير موجود في الملف الحالي."))
            .ToList();

    private static bool IsMissingFromFile(Teacher teacher, HashSet<string> filePprs)
    {
        string ppr = NormalizePpr(teacher.Ppr);
        return ppr.Length > 0 && !filePprs.Contains(ppr);
    }

    private static ImportReviewReport BuildReview(
        string fileName,
        int totalRows,
        string schoolYear,
        ValidationSummary summary)
    {
        // The current review contract exposes the shared import-count summary through GradeDiff.
        var diff = new GradeDiff(
            Destination: $"أساتذة الوزارة · {schoolYear}",
            Assessments: Array.Empty<string>(),
            New: summary.New,
            Changed: summary.Updated,
            Unchanged: summary.Unchanged,
            Kept: 0,
            RejectedCells: 0,
            Changes: Array.Empty<GradeChange>());

        return new ImportReviewReport(
            ImportKind.PprTeachers,
            fileName,
            totalRows,
            summary.ValidRows,
            summary.Rejects,
            Array.Empty<string>(),
            CanCommit: summary.ValidRows > 0)
        {
            Warnings = summary.Warnings,
            Diff = diff,
        };
    }

    private static bool HasImportChanges(Teacher teacher, ImportRow row) =>
        HasIdentityChanges(teacher, row)
        || HasProfileChanges(teacher, row)
        || HasAssignmentChanges(teacher, row)
        || HasSubjectChange(teacher, row)
        || HasMinistryOwnedStateChange(teacher, row);

    private static bool HasIdentityChanges(Teacher teacher, ImportRow row) =>
        HasStringChange(teacher.FullName, row, "full_name")
        || HasStringChange(teacher.FullNameFr, row, "full_name_fr")
        || HasStringChange(teacher.Ppr, row, "ppr")
        || HasStringChange(teacher.Cin, row, "cin");

    private static bool HasProfileChanges(Teacher teacher, ImportRow row) =>
        HasStringChange(teacher.Gender, row, "gender")
        || HasStringChange(teacher.BirthDate, row, "birth_date")
        || HasStringChange(teacher.BirthPlace, row, "birth_place")
        || HasStringChange(teacher.Email, row, "email")
        || HasStringChange(teacher.Phone, row, "phone")
        || HasStringChange(teacher.Address, row, "address")
        || HasStringChange(teacher.HireDate, row, "hire_date")
        || HasStringChange(teacher.Grade, row, "grade")
        || HasStringChange(teacher.Cadre, row, "cadre")
        || HasStringChange(teacher.MaritalStatus, row, "marital_status")
        || HasEchelonChange(teacher, row);

    private static bool HasAssignmentChanges(Teacher teacher, ImportRow row) =>
        HasStringChange(teacher.FunctionCode, row, "function_code")
        || HasStringChange(teacher.FunctionTitle, row, "function_title")
        || HasStringChange(teacher.SpecialtySubject, row, "specialty_subject")
        || HasStringChange(teacher.Position, row, "position")
        || HasStringChange(teacher.Statut, row, "statut")
        || HasSurplusChange(teacher, row)
        || HasScopeChange(teacher, row);

    private static bool HasEchelonChange(Teacher teacher, ImportRow row) =>
        int.TryParse(
            ReadField(row.Values, "echelon"),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out int incomingEchelon)
        && teacher.Echelon != incomingEchelon;

    private static bool HasSurplusChange(Teacher teacher, ImportRow row) =>
        teacher.IsSurplus != (TryBoolean(ReadField(row.Values, "is_surplus"), out bool incomingSurplus)
            && incomingSurplus);

    private static bool HasScopeChange(Teacher teacher, ImportRow row)
    {
        string? incomingScope = ReadField(row.Values, "scope_type");
        string? functionCode = ReadField(row.Values, "function_code");
        string? expectedScope = incomingScope
            ?? (functionCode is null ? null : ScopeFor(functionCode));
        return expectedScope is not null
            && !string.Equals(teacher.ScopeType, expectedScope, StringComparison.Ordinal);
    }

    private static bool HasSubjectChange(Teacher teacher, ImportRow row)
    {
        string? incomingSubject = ReadField(row.Values, "subject")
            ?? ReadField(row.Values, "specialty_subject");
        return string.IsNullOrWhiteSpace(teacher.Subject)
            && !string.IsNullOrWhiteSpace(incomingSubject);
    }

    private static bool HasMinistryOwnedStateChange(Teacher teacher, ImportRow row) =>
        teacher.Source != TeacherQuery.SourceMinistryFile || !teacher.Active;

    private static bool HasStringChange(string? stored, ImportRow row, string fieldName)
    {
        string? incoming = ReadField(row.Values, fieldName);
        return incoming is not null
            && !string.Equals(stored?.Trim(), incoming, StringComparison.Ordinal);
    }

    private static string ScopeFor(string? functionCode) =>
        MinistryFunctionClassifier.Classify(functionCode).ScopeType == TeacherScopeType.InstitutionWide
            ? "institution_wide"
            : "teaching_assignment";

    private static bool HasService(IReadOnlyDictionary<string, string?> rowValues)
    {
        string? serviceFlag = ReadField(rowValues, "has_service");
        if (serviceFlag is not null)
        {
            return TryBoolean(serviceFlag, out bool hasService) && hasService;
        }

        string? serviceRows = ReadField(rowValues, "service_json");
        return !string.IsNullOrWhiteSpace(serviceRows)
            && !string.Equals(serviceRows, "[]", StringComparison.Ordinal)
            && !string.Equals(serviceRows, "null", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasOutOfRangeDate(IReadOnlyDictionary<string, string?> rowValues) =>
        DateRangeFlags.Any(field => IsSet(ReadField(rowValues, field)))
        || DateFields.Any(field => IsOutOfRangeYear(ReadField(rowValues, field)));

    private static bool IsSet(string? flag) =>
        TryBoolean(flag, out bool isSet) && isSet;

    private static bool IsOutOfRangeYear(string? rawDate)
    {
        if (rawDate is null)
        {
            return false;
        }

        Match yearMatch = LeadingYearPattern.Match(rawDate);
        if (!yearMatch.Success)
        {
            yearMatch = TrailingYearPattern.Match(rawDate);
        }

        return yearMatch.Success
            && int.TryParse(
                yearMatch.Groups[1].Value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int year)
            && (year < 1900 || year > 2100);
    }

    private static bool TryBoolean(string? booleanText, out bool parsed)
    {
        if (bool.TryParse(booleanText, out parsed))
        {
            return true;
        }

        if (booleanText is "1" or "yes" or "y")
        {
            parsed = true;
            return true;
        }

        if (booleanText is "0" or "no" or "n")
        {
            parsed = false;
            return true;
        }

        parsed = false;
        return false;
    }

    private static string? MapCycle(string cycleCode) => cycleCode.Trim().ToLowerInvariant() switch
    {
        "2a" or "collegial" or "secondary_collegial" => CycleCodes.Collegial,
        "3a" or "qualifiant" or "secondary_qualifiant" => CycleCodes.Qualifiant,
        "00" or "10" or "primary" => CycleCodes.Primary,
        _ => null,
    };

    private static List<string> SplitCodes(string? codes) =>
        string.IsNullOrWhiteSpace(codes)
            ? new List<string>()
            : codes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(code => code.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

    private static string NormalizePpr(string? rawPpr) =>
        ImportNormalizer.ToLatinDigits(rawPpr).Trim();

    private static string? ReadField(
        IReadOnlyDictionary<string, string?> rowValues,
        string fieldName)
    {
        if (rowValues.TryGetValue(fieldName, out string? exactText))
        {
            return NormalizeText(exactText);
        }

        foreach ((string currentFieldName, string? rawFieldText) in rowValues)
        {
            if (string.Equals(currentFieldName, fieldName, StringComparison.OrdinalIgnoreCase))
            {
                return NormalizeText(rawFieldText);
            }
        }

        return null;
    }

    private static string? NormalizeText(string? rawText)
    {
        string normalizedText = ImportNormalizer.Text(rawText);
        return normalizedText.Length == 0 ? null : normalizedText;
    }

    private sealed record ValidationContext(
        string? SchoolCode,
        IReadOnlyDictionary<string, Teacher> StoredByPpr,
        IReadOnlyDictionary<string, bool> InstitutionCycles);

    private sealed record IdentityValidation(string Ppr, IReadOnlyList<RowReject> Rejects);

    private sealed record ParsedCycleCodes(
        IReadOnlyList<string> Mapped,
        IReadOnlyList<string> Unknown);

    private sealed record RowOutcome(
        string Ppr,
        IReadOnlyList<RowReject> Rejects,
        IReadOnlyList<RowReject> Warnings,
        PprChangeKind? Change);

    private enum PprChangeKind
    {
        New,
        Updated,
        Unchanged,
    }

    private sealed class ValidationSummary
    {
        public List<RowReject> Rejects { get; } = new();
        public List<RowReject> Warnings { get; } = new();
        public HashSet<string> FilePprs { get; } = new(StringComparer.Ordinal);
        public int ValidRows { get; private set; }
        public int New { get; private set; }
        public int Updated { get; private set; }
        public int Unchanged { get; private set; }

        public void Add(RowOutcome outcome)
        {
            Rejects.AddRange(outcome.Rejects);
            Warnings.AddRange(outcome.Warnings);
            if (outcome.Ppr.Length > 0)
            {
                FilePprs.Add(outcome.Ppr);
            }

            if (outcome.Change is not PprChangeKind change)
            {
                return;
            }

            ValidRows++;
            switch (change)
            {
                case PprChangeKind.New:
                    New++;
                    break;
                case PprChangeKind.Updated:
                    Updated++;
                    break;
                case PprChangeKind.Unchanged:
                    Unchanged++;
                    break;
            }
        }
    }

}
