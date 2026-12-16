using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Pencil2.Contracts.Tenancy;

/// <summary>Error codes returned by office device-binding endpoints and request guards.</summary>
public static class OfficeBindingErrorCodes
{
    public const string OfficeBindingRequired = "OFFICE_BINDING_REQUIRED";
    public const string OfficeBindingInvalid = "OFFICE_BINDING_INVALID";
    public const string OfficeBindingRevoked = "OFFICE_BINDING_REVOKED";
    public const string EnrollmentInvalid = "OFFICE_ENROLLMENT_INVALID";
    public const string BindingNotFound = "OFFICE_BINDING_NOT_FOUND";
    public const string DirecteurOnly = "OFFICE_BINDING_DIRECTEUR_ONLY";
    public const string PreviouslyRevoked = "OFFICE_BINDING_PREVIOUSLY_REVOKED";
    public const string NotSuspended = "OFFICE_BINDING_NOT_SUSPENDED";
    public const string AlreadyReapproved = "OFFICE_BINDING_ALREADY_REAPPROVED";
    public const string SuccessorRequired = "OFFICE_REAPPROVAL_REQUIRES_SUCCESSOR";
    public const string InvalidInput = "INVALID_INPUT";
}

/// <summary>Lifecycle states of a bound office workstation.</summary>
public static class OfficeBindingStatuses
{
    public const string Active = "Active";
    public const string Suspended = "Suspended";
    public const string Revoked = "Revoked";
}

/// <summary>Lifecycle states of a one-time office enrollment code.</summary>
public static class OfficeEnrollmentStatuses
{
    public const string Issued = "Issued";
    public const string Consumed = "Consumed";
    public const string Revoked = "Revoked";
}

/// <summary>
/// Parses and formats the <c>X-Office-Binding</c> header (<c>{bindingId:N}.{secret}</c>),
/// where <c>bindingId</c> is a 32-hex-char non-empty GUID and <c>secret</c> is a
/// 43-character URL-safe base64 256-bit secret.
/// </summary>
public static class OfficeBindingToken
{
    public const int SecretLength = 43;

    public static string Format(Guid bindingId, string secret)
    {
        if (bindingId == Guid.Empty)
        {
            throw new ArgumentException("Binding id must not be empty.", nameof(bindingId));
        }

        if (!IsValidSecretShape(secret))
        {
            throw new ArgumentException("Binding secret shape is invalid.", nameof(secret));
        }

        return string.Concat(bindingId.ToString("N"), ".", secret.Trim());
    }

    public static bool TryParse(string? raw, out Guid bindingId, out string secret)
    {
        bindingId = Guid.Empty;
        secret = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        int dotIndex = trimmed.IndexOf('.');
        if (dotIndex != 32 || dotIndex != trimmed.LastIndexOf('.'))
        {
            return false;
        }

        string idPart = trimmed[..dotIndex];
        string secretPart = trimmed[(dotIndex + 1)..];
        if (!Guid.TryParseExact(idPart, "N", out Guid parsedId)
            || parsedId == Guid.Empty
            || !IsValidSecretShape(secretPart))
        {
            return false;
        }

        bindingId = parsedId;
        secret = secretPart;
        return true;
    }

    public static bool IsValidSecretShape(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return false;
        }

        string trimmed = secret.Trim();
        if (trimmed.Length != SecretLength)
        {
            return false;
        }

        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (!char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_')
            {
                return false;
            }
        }

        return true;
    }

    public static string ComputeSha256Hex(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(value);
        return Convert.ToHexString(SHA256.HashData(utf8));
    }
}

/// <summary>
/// First-device or director-authenticated workstation binding request.
/// Restricted to an enabled <c>directeur</c> of the routed school.
/// </summary>
public sealed record BindDirecteurOfficeRequest(
    string OfficeLabel,
    string UserName,
    string Password)
{
    public override string ToString() =>
        $"BindDirecteurOfficeRequest(OfficeLabel={OfficeLabel}, UserName={UserName}, Password=<redacted>)";
}

/// <summary>
/// Additional-office binding request redeeming a one-time enrollment token
/// issued by the school's <c>directeur</c>.
/// </summary>
public sealed record RedeemOfficeBindingRequest(
    string EnrollmentToken,
    string OfficeLabel)
{
    public override string ToString() =>
        $"RedeemOfficeBindingRequest(OfficeLabel={OfficeLabel}, EnrollmentToken=<redacted>)";
}

/// <summary>
/// Issued workstation binding credentials returned once upon successful binding.
/// The <see cref="BindingSecret"/> is never stored in plaintext on the server and
/// must be protected at rest on the workstation separately from "Remember me".
/// </summary>
public sealed record OfficeBindingCredentialsResponse(
    Guid TenantId,
    string SchoolCode,
    string? SchoolDisplayName,
    string? LogoBase64,
    Guid BindingId,
    string BindingSecret,
    string OfficeLabel,
    DateTimeOffset BoundAtUtc)
{
    public override string ToString() =>
        $"OfficeBindingCredentialsResponse(TenantId={TenantId:D}, SchoolCode={SchoolCode}, BindingId={BindingId:D}, BindingSecret=<redacted>)";
}

/// <summary>
/// Public school identity summary returned only to a workstation that proves
/// possession of an active <c>X-Office-Binding</c> for that exact school.
/// </summary>
public sealed record OfficeBindingCurrentResponse(
    Guid TenantId,
    string SchoolCode,
    string? SchoolDisplayName,
    string? LogoBase64,
    Guid BindingId,
    string OfficeLabel,
    string Status);

/// <summary>Director-only request to issue a one-time enrollment token for an office.</summary>
public sealed record CreateOfficeEnrollmentRequest(
    string OfficeLabel,
    int? ExpiresInHours = null);

/// <summary>
/// Director-only response containing the one-time enrollment token to deliver
/// out-of-band to the target office workstation.
/// </summary>
public sealed record CreateOfficeEnrollmentResponse(
    Guid EnrollmentId,
    string SchoolCode,
    string OfficeLabel,
    string EnrollmentToken,
    DateTimeOffset ExpiresAtUtc)
{
    public override string ToString() =>
        $"CreateOfficeEnrollmentResponse(EnrollmentId={EnrollmentId:D}, SchoolCode={SchoolCode}, EnrollmentToken=<redacted>)";
}

/// <summary>Secret-free summary of a bound office workstation.</summary>
public sealed record OfficeBindingSummaryDto(
    Guid BindingId,
    string OfficeLabel,
    string Status,
    DateTimeOffset CreatedAtUtc,
    long CreatedByUserId,
    string CreatedByUserName,
    DateTimeOffset? LastUsedAtUtc,
    DateTimeOffset? RevokedAtUtc,
    long? RevokedByUserId);

/// <summary>Secret-free summary of a one-time office enrollment invitation.</summary>
public sealed record OfficeEnrollmentSummaryDto(
    Guid EnrollmentId,
    string OfficeLabel,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? ConsumedAtUtc,
    Guid? ConsumedBindingId);

/// <summary>Director-only directory of office bindings and enrollments for the active school.</summary>
public sealed record OfficeBindingDirectoryResponse(
    IReadOnlyList<OfficeBindingSummaryDto> Bindings,
    IReadOnlyList<OfficeEnrollmentSummaryDto> Enrollments);

/// <summary>Result of revoking an office binding and its active sessions.</summary>
public sealed record RevokeOfficeBindingResponse(
    Guid BindingId,
    string Status,
    DateTimeOffset RevokedAtUtc,
    int RevokedSessionCount,
    long ConfigVersion);

/// <summary>Secret-free summary of a suspended (or previously revoked) office awaiting successor review.</summary>
public sealed record SuspendedOfficeBindingDto(
    Guid BindingId,
    string OfficeLabel,
    string Status,
    string PreviousStatus,
    Guid SuspendedByAssignmentId,
    long SuspendedByAssignmentVersion,
    DateTimeOffset SuspendedAtUtc,
    string SuspensionReason,
    long CreatedByUserId,
    string CreatedByUserName,
    bool CanReapprove);

/// <summary>Response for GET /api/v1/admin/offices/suspended.</summary>
public sealed record SuspendedOfficesResponse(IReadOnlyList<SuspendedOfficeBindingDto> Offices);

/// <summary>Reapproval returns a one-time CreateOfficeEnrollmentResponse, never a workstation secret.</summary>
public sealed record ReapproveOfficeRequest(string? OfficeLabel = null);
