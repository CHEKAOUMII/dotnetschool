using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Application.SettingsMin;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Tenancy.Resources;

/// <summary>How a staged import relates to the current tenant destination.</summary>
public enum TenantImportDestinationStatus
{
    /// <summary>Explicit file evidence matches this tenant, or no evidence contradicts it after confirmation rules below.</summary>
    Allowed,

    /// <summary>The file carries no verifiable tenant evidence (or contradicts only by name for non-roster kinds); the destination identity must be shown and an authorized user must confirm.</summary>
    ConfirmationRequired,

    /// <summary>The file explicitly identifies a different school. Committing it into this tenant is blocked outright.</summary>
    BlockedExplicitMismatch,
}

/// <summary>Structured destination decision for one staged import preview.</summary>
public sealed record TenantImportDestinationDecision(
    TenantImportDestinationStatus Status,
    string? FileInstitutionCode,
    string? FileInstitutionName,
    string? DestinationInstitutionCode,
    string? DestinationInstitutionName,
    string Message)
{
    /// <summary>True when the file carries an official institution code verified against the destination code.</summary>
    public bool HasMatchingOfficialCode { get; init; }

    /// <summary>True when the file contains conflicting school names or codes across sheets/metadata.</summary>
    public bool HasConflictingFileEvidence { get; init; }

    /// <summary>Single consistent school name extracted across all sheets/metadata when verified and non-conflicting.</summary>
    public string? ConsistentFileSchoolName { get; init; }

    /// <summary>Human-readable source label describing where <see cref="ConsistentFileSchoolName"/> was read from.</summary>
    public string? FileSchoolNameSource { get; init; }
}

/// <summary>
/// Tenant destination check for server imports (spec 1.4, T26). The destination
/// name is read from the current tenant's own school identity, never from
/// client-supplied request values. The destination official code is the code
/// registered in the central registry (<see cref="TenantDestination.RegisteredSchoolCode"/>)
/// whenever one exists: the editable school-identity code inside the tenant
/// database is user-controlled data, so clearing or rewriting it can neither
/// downgrade an explicit foreign code to a confirmation prompt nor make a
/// foreign file look like this school's own. Only tenants whose registry row
/// carries no official code (synthetic spaces) fall back to the identity code.
/// A file that explicitly carries another school's code (or, for a Massar
/// roster, another school's name) can never be committed into this tenant,
/// including with <c>ChangesConfirmed</c>. A file without verifiable evidence
/// may only proceed after the destination identity was shown and an authorized
/// user confirmed. Single-school hosting does not register this guard and
/// keeps the existing preflight warning/confirmation flow unchanged.
/// </summary>
public sealed class TenantImportDestinationGuard
{
    private readonly ISchoolIdentityStore _identityStore;
    private readonly TenantOperationScope _tenantScope;

    public TenantImportDestinationGuard(ISchoolIdentityStore identityStore, TenantOperationScope tenantScope)
    {
        _identityStore = identityStore ?? throw new ArgumentNullException(nameof(identityStore));
        _tenantScope = tenantScope ?? throw new ArgumentNullException(nameof(tenantScope));
    }

    public async Task<TenantImportDestinationDecision> EvaluateAsync(ImportStage stage, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stage);
        // Fail closed: without an entered tenant operation there is no destination to check against.
        TenantDestination current = _tenantScope.RequireCurrent();
        SchoolIdentity destination = await _identityStore.GetAsync(ct).ConfigureAwait(false);
        return Evaluate(stage, destination, current.RegisteredSchoolCode);
    }

    /// <summary>
    /// Legacy evaluation without registry data: the identity code is the only
    /// destination code available, which is exactly the pre-registry behaviour
    /// synthetic tenants (no registered official code) keep.
    /// </summary>
    public static TenantImportDestinationDecision Evaluate(ImportStage stage, SchoolIdentity destination) =>
        Evaluate(stage, destination, registeredSchoolCode: null);

    /// <summary>
    /// Evaluates <paramref name="stage"/> against the tenant identity and, when
    /// <paramref name="registeredSchoolCode"/> is present, the official code from
    /// the central registry. A registered code always wins over the editable
    /// identity code; a divergent identity code is ignored for the code decision.
    /// </summary>
    public static TenantImportDestinationDecision Evaluate(
        ImportStage stage, SchoolIdentity destination, string? registeredSchoolCode)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(destination);

        string? registeredCode = NullIfBlank(registeredSchoolCode);
        string? destinationCode = registeredCode ?? NullIfBlank(destination.SchoolCode);
        string? destinationName = NullIfBlank(SchoolIdentity.NormalizeDocumentSchoolName(destination.SchoolName));
        bool destinationNameIsProvisional = destination.IsSchoolNameProvisional;

        List<string> fileCodes = CollectFileCodes(stage);
        List<FileSchoolNameEvidence> fileNameEvidence = CollectFileNames(stage);
        string? firstFileName = fileNameEvidence.Count > 0 ? fileNameEvidence[0].RawName : null;

        if (fileCodes.Count > 1)
        {
            return Blocked(fileCodes[0], firstFileName, destinationCode, destinationName,
                "The import file contains conflicting institution codes.",
                hasConflictingFileEvidence: true);
        }

        string? fileCode = fileCodes.Count == 1 ? fileCodes[0] : null;

        if (fileCode is not null && destinationCode is not null
            && !SchoolIdentityService.SchoolCodesMatch(fileCode, destinationCode))
        {
            return Blocked(fileCode, firstFileName, destinationCode, destinationName,
                $"The import file carries institution code ({fileCode}) for a different school than the current destination ({destinationCode}).");
        }

        if (fileNameEvidence.Count > 1)
        {
            return Blocked(fileCode, firstFileName, destinationCode, destinationName,
                "The import file contains conflicting school names across sheets.",
                hasConflictingFileEvidence: true);
        }

        string? singleFileName = fileNameEvidence.Count == 1 ? fileNameEvidence[0].RawName : null;
        string? singleFileNameSource = fileNameEvidence.Count == 1 ? fileNameEvidence[0].SourceLabel : null;

        // A matching workbook header cannot override a foreign roster sheet:
        // when the destination already has a confirmed document name, an
        // uncoded roster sheet (or cover-only code) with a different name
        // stays blocked. Only sheets that carry their own matching official
        // code, or a destination with an unset/provisional name, proceed.
        if (stage.Kind == ImportKind.MassarStudents
            && singleFileName is not null
            && destinationName is not null
            && !destinationNameIsProvisional
            && !SchoolNamesMatch(singleFileName, destinationName)
            && !EveryNamedRowHasMatchingSheetCode(stage.Rows, destinationCode))
        {
            return Blocked(fileCode, singleFileName, destinationCode, destinationName,
                "The roster contains a sheet for another school.");
        }

        if (fileCode is not null)
        {
            if (destinationCode is not null
                && SchoolIdentityService.SchoolCodesMatch(fileCode, destinationCode))
            {
                return Allowed(
                    fileCode,
                    singleFileName,
                    destinationCode,
                    destinationName,
                    "The import file belongs to this school.",
                    hasMatchingOfficialCode: true,
                    consistentFileSchoolName: singleFileName,
                    fileSchoolNameSource: singleFileNameSource);
            }

            return Confirmation(fileCode, singleFileName, destinationCode, destinationName,
                "The current school has no institution code configured, so the file code cannot be verified against the destination.");
        }

        if (singleFileName is not null)
        {
            if (destinationName is not null
                && !destinationNameIsProvisional
                && SchoolNamesMatch(singleFileName, destinationName))
            {
                return Allowed(null, singleFileName, destinationCode, destinationName,
                    "The import file belongs to this school.",
                    hasMatchingOfficialCode: false);
            }

            return Confirmation(null, singleFileName, destinationCode, destinationName,
                $"The import file school name could not be verified against the destination ({destinationName ?? SchoolIdentity.UnsetDisplayLabel}); confirm the destination before committing.");
        }

        return Confirmation(null, null, destinationCode, destinationName,
            $"The import file carries no institution code or school name; destination is {(destinationName ?? destinationCode ?? "the current school")}. Confirm the destination before committing.");
    }

    private sealed record FileSchoolNameEvidence(string RawName, string NormalizedName, string SourceLabel);

    private static TenantImportDestinationDecision Allowed(
        string? fileCode,
        string? fileName,
        string? destinationCode,
        string? destinationName,
        string message,
        bool hasMatchingOfficialCode = false,
        string? consistentFileSchoolName = null,
        string? fileSchoolNameSource = null) =>
        new(TenantImportDestinationStatus.Allowed, fileCode, fileName, destinationCode, destinationName, message)
        {
            HasMatchingOfficialCode = hasMatchingOfficialCode,
            ConsistentFileSchoolName = consistentFileSchoolName,
            FileSchoolNameSource = fileSchoolNameSource,
        };

    private static TenantImportDestinationDecision Confirmation(
        string? fileCode, string? fileName, string? destinationCode, string? destinationName, string message) =>
        new(TenantImportDestinationStatus.ConfirmationRequired, fileCode, fileName, destinationCode, destinationName, message);

    private static TenantImportDestinationDecision Blocked(
        string? fileCode,
        string? fileName,
        string? destinationCode,
        string? destinationName,
        string message,
        bool hasConflictingFileEvidence = false) =>
        new(TenantImportDestinationStatus.BlockedExplicitMismatch, fileCode, fileName, destinationCode, destinationName, message)
        {
            HasConflictingFileEvidence = hasConflictingFileEvidence,
        };

    private static bool SchoolNamesMatch(string? left, string? right) =>
        string.Equals(
            ImportNormalizer.NormalizeSchoolName(left),
            ImportNormalizer.NormalizeSchoolName(right),
            StringComparison.Ordinal);

    private static List<string> CollectFileCodes(ImportStage stage)
    {
        var codes = new List<string>();
        void Add(string? value)
        {
            string? trimmed = NullIfBlank(value);
            if (trimmed is not null && !codes.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                codes.Add(trimmed);
            }
        }

        Add(FirstMetadataValue(stage.Metadata, "school_code", NotesCcMetadataKeys.SchoolCode));
        foreach (ImportRow row in stage.Rows)
        {
            if (TryGetRowValue(row.Values, "__sheet_school_code", out string? sheetCode))
            {
                Add(sheetCode);
            }

            if (TryGetRowValue(row.Values, "school_code", out string? rowCode))
            {
                Add(rowCode);
            }
        }

        return codes;
    }

    private static bool EveryNamedRowHasMatchingSheetCode(IReadOnlyList<ImportRow> rows, string? destinationCode)
    {
        if (string.IsNullOrWhiteSpace(destinationCode))
        {
            return false;
        }

        bool sawNamedRow = false;
        foreach (ImportRow row in rows)
        {
            bool hasRowName =
                (TryGetRowValue(row.Values, "__sheet_school", out string? sheetSchool) && NullIfBlank(sheetSchool) is not null)
                || (TryGetRowValue(row.Values, "school_name", out string? rowSchool) && NullIfBlank(rowSchool) is not null)
                || (TryGetRowValue(row.Values, "schoolName", out string? camelSchool) && NullIfBlank(camelSchool) is not null);
            if (!hasRowName)
            {
                continue;
            }

            sawNamedRow = true;
            string? rowCode =
                (TryGetRowValue(row.Values, "__sheet_school_code", out string? sheetCode) ? NullIfBlank(sheetCode) : null)
                ?? (TryGetRowValue(row.Values, "school_code", out string? directCode) ? NullIfBlank(directCode) : null);
            if (rowCode is null || !SchoolIdentityService.SchoolCodesMatch(rowCode, destinationCode))
            {
                return false;
            }
        }

        return sawNamedRow;
    }

    private static List<FileSchoolNameEvidence> CollectFileNames(ImportStage stage)
    {
        var names = new List<FileSchoolNameEvidence>();
        void Add(string? value, string sourceLabel)
        {
            string? trimmed = NullIfBlank(value);
            if (trimmed is null || SchoolIdentity.IsPlaceholderSchoolName(trimmed))
            {
                return;
            }

            string normalized = ImportNormalizer.NormalizeSchoolName(trimmed);
            if (normalized.Length == 0)
            {
                return;
            }

            if (!names.Any(existing => string.Equals(existing.NormalizedName, normalized, StringComparison.Ordinal)))
            {
                names.Add(new FileSchoolNameEvidence(trimmed, normalized, sourceLabel));
            }
        }

        Add(FirstMetadataValue(stage.Metadata, "massar.schoolName"), "ترويسة لائحة النقط (الخلية O7)");
        Add(FirstMetadataValue(stage.Metadata, "school_name"), MetadataSourceLabel(stage.Kind));
        string? fetInstitution = FirstMetadataValue(stage.Metadata, "institution_name");
        if (fetInstitution is not null && !string.Equals(fetInstitution, "Default institution", StringComparison.OrdinalIgnoreCase))
        {
            Add(fetInstitution, "بيانات المؤسسة في ملف FET");
        }

        foreach (ImportRow row in stage.Rows)
        {
            string? sheetName = TryGetRowValue(row.Values, "__sheet", out string? rawSheet) ? NullIfBlank(rawSheet) : null;
            string rowSource = sheetName is not null
                ? $"ورقة «{sheetName}»"
                : MetadataSourceLabel(stage.Kind);

            if (TryGetRowValue(row.Values, "__sheet_school", out string? sheetSchool))
            {
                Add(sheetSchool, rowSource);
            }

            if (TryGetRowValue(row.Values, "school_name", out string? rowSchool))
            {
                Add(rowSchool, rowSource);
            }

            if (TryGetRowValue(row.Values, "schoolName", out string? camelSchool))
            {
                Add(camelSchool, rowSource);
            }
        }

        return names;
    }

    private static string MetadataSourceLabel(ImportKind kind) => kind switch
    {
        ImportKind.Grades => "ترويسة لائحة النقط (الخلية O7)",
        ImportKind.Absences => "ترويسة ملف الغياب",
        ImportKind.FetTimetable => "بيانات المؤسسة في ملف FET",
        ImportKind.MassarStudents => "ترويسة لائحة التلاميذ (مسار)",
        ImportKind.StudentStatus => "ترويسة ملف وضعية التلاميذ",
        ImportKind.StudentArrivals or ImportKind.StudentDepartures => "ترويسة لائحة التحويلات",
        _ => "بيانات الملف المستورد",
    };

    private static bool TryGetRowValue(
        IReadOnlyDictionary<string, string?> values,
        string key,
        out string? value)
    {
        if (values.TryGetValue(key, out value))
        {
            return true;
        }

        foreach ((string existingKey, string? existingValue) in values)
        {
            if (string.Equals(existingKey, key, StringComparison.OrdinalIgnoreCase))
            {
                value = existingValue;
                return true;
            }
        }

        value = null;
        return false;
    }

    private static string? FirstMetadataValue(
        IReadOnlyDictionary<string, string?>? metadata,
        params string[] keys)
    {
        if (metadata is null)
        {
            return null;
        }

        foreach (string key in keys)
        {
            if (metadata.TryGetValue(key, out string? value) && NullIfBlank(value) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static string? NullIfBlank(string? value)
    {
        string? trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
