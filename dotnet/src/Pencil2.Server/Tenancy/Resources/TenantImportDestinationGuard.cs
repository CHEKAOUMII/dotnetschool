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
    string Message);

/// <summary>
/// Tenant destination check for server imports (spec 1.4, T26). The destination
/// identity is always read from the current tenant's own school identity, never
/// from client-supplied request values. A file that explicitly carries another
/// school's code (or, for a Massar roster, another school's name) can never be
/// committed into this tenant. A file without verifiable evidence may only proceed
/// after the destination identity was shown and an authorized user confirmed.
/// Single-school hosting does not register this guard and keeps the existing
/// preflight warning/confirmation flow unchanged.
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
        _ = _tenantScope.RequireCurrent();
        SchoolIdentity destination = await _identityStore.GetAsync(ct).ConfigureAwait(false);
        return Evaluate(stage, destination);
    }

    public static TenantImportDestinationDecision Evaluate(ImportStage stage, SchoolIdentity destination)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(destination);

        string? destinationCode = NullIfBlank(destination.SchoolCode);
        string? destinationName = NullIfBlank(destination.SchoolName);

        string? fileCode = FirstMetadataValue(stage.Metadata, "school_code", NotesCcMetadataKeys.SchoolCode);
        List<string> fileNames = CollectFileNames(stage);

        // A matching workbook header cannot override a foreign roster sheet.
        if (stage.Kind == ImportKind.MassarStudents && destinationName is not null
            && fileNames.Find(name => !SchoolNamesMatch(name, destinationName)) is { } foreign)
        {
            return Blocked(fileCode, foreign, destinationCode, destinationName,
                "The roster contains a sheet for another school.");
        }

        if (fileCode is not null)
        {
            if (destinationCode is not null
                && string.Equals(fileCode, destinationCode, StringComparison.OrdinalIgnoreCase))
            {
                return Allowed(fileCode, FirstOrNull(fileNames), destinationCode, destinationName,
                    "The import file belongs to this school.");
            }

            if (destinationCode is not null)
            {
                return Blocked(fileCode, FirstOrNull(fileNames), destinationCode, destinationName,
                    $"The import file carries institution code ({fileCode}) for a different school than the current destination ({destinationCode}).");
            }

            return Confirmation(fileCode, FirstOrNull(fileNames), destinationCode, destinationName,
                "The current school has no institution code configured, so the file code cannot be verified against the destination.");
        }

        if (fileNames.Count > 0)
        {
            bool nameMatchesDestination = destinationName is not null
                && fileNames.Any(name => SchoolNamesMatch(name, destinationName));
            bool anyNameDiffers = destinationName is not null
                && fileNames.Any(name => !SchoolNamesMatch(name, destinationName));

            if (destinationName is not null && nameMatchesDestination && !anyNameDiffers)
            {
                return Allowed(null, FirstOrNull(fileNames), destinationCode, destinationName,
                    "The import file belongs to this school.");
            }

            return Confirmation(null, FirstOrNull(fileNames), destinationCode, destinationName,
                $"The import file school name could not be verified against the destination ({destinationName}); confirm the destination before committing.");
        }

        return Confirmation(null, null, destinationCode, destinationName,
            $"The import file carries no institution code or school name; destination is {(destinationName ?? destinationCode ?? "the current school")}. Confirm the destination before committing.");
    }

    private static TenantImportDestinationDecision Allowed(
        string? fileCode, string? fileName, string? destinationCode, string? destinationName, string message) =>
        new(TenantImportDestinationStatus.Allowed, fileCode, fileName, destinationCode, destinationName, message);

    private static TenantImportDestinationDecision Confirmation(
        string? fileCode, string? fileName, string? destinationCode, string? destinationName, string message) =>
        new(TenantImportDestinationStatus.ConfirmationRequired, fileCode, fileName, destinationCode, destinationName, message);

    private static TenantImportDestinationDecision Blocked(
        string? fileCode, string? fileName, string? destinationCode, string? destinationName, string message) =>
        new(TenantImportDestinationStatus.BlockedExplicitMismatch, fileCode, fileName, destinationCode, destinationName, message);

    private static string? FirstOrNull(List<string> values) => values.Count > 0 ? values[0] : null;

    private static bool SchoolNamesMatch(string? left, string? right) =>
        string.Equals(
            ImportNormalizer.NormalizeSchoolName(left),
            ImportNormalizer.NormalizeSchoolName(right),
            StringComparison.Ordinal);

    private static List<string> CollectFileNames(ImportStage stage)
    {
        var names = new List<string>();
        void Add(string? value)
        {
            string? trimmed = NullIfBlank(value);
            if (trimmed is not null && !names.Contains(trimmed, StringComparer.Ordinal))
            {
                names.Add(trimmed);
            }
        }

        Add(FirstMetadataValue(stage.Metadata, "school_name"));
        Add(FirstMetadataValue(stage.Metadata, "massar.schoolName"));
        foreach (ImportRow row in stage.Rows)
        {
            if (row.Values.TryGetValue("__sheet_school", out string? sheetSchool))
            {
                Add(sheetSchool);
            }

            if (row.Values.TryGetValue("school_name", out string? rowSchool))
            {
                Add(rowSchool);
            }
        }

        return names;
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
