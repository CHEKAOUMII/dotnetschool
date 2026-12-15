using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pencil2.Contracts.Tenancy;

namespace Pencil2.Migrator.Schools;

// Only non-secret, synthetic metadata belongs here. Resource names are bound
// to a stable identifier, never derived from a user-supplied school code.
internal sealed record SchoolManifest(Guid TenantId, Guid OperationId, string Code, string Name,
    string SchoolCode, string Year, string Director, string Actor, string Reason, string Kind)
{
    internal string DatabaseName => $"p2_school_{TenantId:N}";
    internal string RuntimeRole => $"p2_run_{TenantId:N}";
    internal string OwnerRole => $"p2_owner_{TenantId:N}";
    internal string CredentialRef => $"school/{TenantId:N}/runtime";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.General)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    internal static SchoolManifest Parse(string json)
    {
        var value = JsonSerializer.Deserialize<SchoolManifest>(json, Options)
            ?? throw new InvalidDataException();
        if (value.TenantId == Guid.Empty || value.OperationId == Guid.Empty ||
            value.Kind is not ("Demo" or "Training" or "Trial") ||
            new[] { value.Name, value.Director, value.Actor, value.Reason, value.SchoolCode }.Any(
                text => string.IsNullOrWhiteSpace(text) || text.Length > 160 || text.Any(char.IsControl) || text.Trim() != text) ||
            value.Year.Length != 9 || value.Year[4] != '/' ||
            !int.TryParse(value.Year.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out int start) ||
            !int.TryParse(value.Year.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out int end) ||
            start < 2000 || end != start + 1 || value.Code.Length > 64)
        {
            throw new InvalidDataException();
        }

        return value with { Code = LoginCode.Normalize(value.Code) };
    }
}

/// <summary>
/// Strict manifest for the separate production adoption path (<c>--production</c>).
/// Never accepts synthetic kinds (<c>Demo</c>/<c>Training</c>/<c>Trial</c>),
/// unknown keys (such as inline passwords or connection strings), or duplicate
/// properties, and requires explicit destination, separated owner/runtime roles,
/// verified official school code, existing directeur username, and explicit
/// <c>DraftsUsed</c> declaration.
/// </summary>
internal sealed record ProductionAdoptionManifest(
    Guid TenantId,
    Guid OperationId,
    string Code,
    string Name,
    string SchoolCode,
    DateTimeOffset SchoolCodeVerifiedAtUtc,
    string Year,
    string Director,
    string Actor,
    string Reason,
    string Kind,
    string ClusterId,
    string DatabaseName,
    string OwnerRole,
    string RuntimeRole,
    string CredentialRef,
    bool DraftsUsed,
    Guid? DraftInstitutionId = null,
    string? NewCredentialRef = null)
{
    private static readonly HashSet<string> ReservedIdentifiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "postgres",
        "template0",
        "template1",
        "public",
        "pg_database_owner",
        "pg_read_all_data",
        "pg_write_all_data",
    };

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.General)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    internal static ProductionAdoptionManifest Parse(string json)
    {
        var value = JsonSerializer.Deserialize<ProductionAdoptionManifest>(json, Options)
            ?? throw new InvalidDataException();
        if (value.TenantId == Guid.Empty
            || value.OperationId == Guid.Empty
            || value.Kind != "Production"
            || string.Equals(value.ClusterId, "local-synthetic", StringComparison.OrdinalIgnoreCase)
            || new[]
            {
                value.Name, value.SchoolCode, value.Director, value.Actor,
                value.Reason, value.ClusterId, value.CredentialRef,
            }.Any(IsInvalidText)
            || (value.NewCredentialRef is not null && IsInvalidText(value.NewCredentialRef))
            || value.SchoolCodeVerifiedAtUtc == default
            || value.SchoolCodeVerifiedAtUtc > DateTimeOffset.UtcNow.AddMinutes(5)
            || !IsSafeIdentifier(value.DatabaseName)
            || !IsSafeIdentifier(value.OwnerRole)
            || !IsSafeIdentifier(value.RuntimeRole)
            || string.Equals(value.OwnerRole, value.RuntimeRole, StringComparison.OrdinalIgnoreCase)
            || value.Year.Length != 9
            || value.Year[4] != '/'
            || !int.TryParse(value.Year.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out int start)
            || !int.TryParse(value.Year.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out int end)
            || start < 2000
            || end != start + 1
            || value.Code.Length > 64
            || value.SchoolCode.Length > 64)
        {
            throw new InvalidDataException();
        }

        return value with
        {
            Code = LoginCode.Normalize(value.Code),
            SchoolCode = value.SchoolCode.Trim().ToUpperInvariant(),
        };
    }

    private static bool IsInvalidText(string text) =>
        string.IsNullOrWhiteSpace(text)
        || text.Length > 160
        || text.Any(char.IsControl)
        || text.Trim() != text;

    private static bool IsSafeIdentifier(string identifier) =>
        identifier.Length is >= 1 and <= 63
        && (identifier[0] is (>= 'a' and <= 'z') or '_')
        && identifier.All(static ch => ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_')
        && !ReservedIdentifiers.Contains(identifier);
}

/// <summary>
/// Manifest for a brand-new production school (<c>provision-awaiting</c>).
/// It never carries a director username, an inline secret, or
/// <c>DraftsUsed=true</c>: those belong to existing-school adoption, and a
/// new school stops in <c>AwaitingActivation</c> with no account.
/// </summary>
internal sealed record ProductionProvisionManifest(
    Guid TenantId,
    Guid OperationId,
    string Code,
    string Name,
    string SchoolCode,
    DateTimeOffset SchoolCodeVerifiedAtUtc,
    string Year,
    string Actor,
    string Reason,
    string Kind,
    string ClusterId,
    string DatabaseName,
    string OwnerRole,
    string RuntimeRole,
    string CredentialRef,
    bool DraftsUsed)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.General)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    internal static ProductionProvisionManifest Parse(string json)
    {
        var value = JsonSerializer.Deserialize<ProductionProvisionManifest>(json, Options)
            ?? throw new InvalidDataException();
        if (value.TenantId == Guid.Empty
            || value.OperationId == Guid.Empty
            || value.Kind != "Production"
            || value.DraftsUsed
            || string.Equals(value.ClusterId, "local-synthetic", StringComparison.OrdinalIgnoreCase)
            || !IsClusterToken(value.ClusterId)
            || new[] { value.Name, value.SchoolCode, value.Actor, value.Reason, value.CredentialRef }.Any(IsInvalidProvisionText)
            || value.CredentialRef.Contains(';', StringComparison.Ordinal)
            || value.CredentialRef.Contains("Password=", StringComparison.OrdinalIgnoreCase)
            || value.SchoolCodeVerifiedAtUtc == default
            || value.SchoolCodeVerifiedAtUtc > DateTimeOffset.UtcNow.AddMinutes(5)
            || !IsProvisionIdentifier(value.DatabaseName)
            || !IsProvisionIdentifier(value.OwnerRole)
            || !IsProvisionIdentifier(value.RuntimeRole)
            || string.Equals(value.OwnerRole, value.RuntimeRole, StringComparison.OrdinalIgnoreCase)
            || value.Year.Length != 9
            || value.Year[4] != '/'
            || !int.TryParse(value.Year.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out int start)
            || !int.TryParse(value.Year.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out int end)
            || start < 2000
            || end != start + 1
            || value.Code.Length > 64
            || value.SchoolCode.Length > 64)
        {
            throw new InvalidDataException();
        }

        return value with
        {
            Code = LoginCode.Normalize(value.Code),
            SchoolCode = value.SchoolCode.Trim().ToUpperInvariant(),
        };
    }

    private static bool IsInvalidProvisionText(string text) =>
        string.IsNullOrWhiteSpace(text)
        || text.Length > 160
        || text.Any(char.IsControl)
        || text.Trim() != text;

    private static bool IsProvisionIdentifier(string identifier) =>
        identifier.Length is >= 1 and <= 63
        && (identifier[0] is (>= 'a' and <= 'z') or '_')
        && identifier.All(static ch => ch is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_')
        && identifier is not ("postgres" or "template0" or "template1" or "public" or "pg_database_owner");

    private static bool IsClusterToken(string value) =>
        value.Length is >= 1 and <= 64
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(static ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-');
}
