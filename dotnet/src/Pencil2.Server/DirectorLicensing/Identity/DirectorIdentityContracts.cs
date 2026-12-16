using System.Text.Json.Serialization;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Contact-challenge purposes stored in <c>director.contact_challenges</c> (case-sensitive).</summary>
internal static class DirectorIdentityPurposes
{
    internal const string Verify = "Verify";
    internal const string Recovery = "Recovery";
    internal const string StepUp = "StepUp";
}

/// <summary>Director account statuses mirrored from the shared <c>director.accounts</c> table.</summary>
internal static class DirectorIdentityAccountStatuses
{
    internal const string Pending = "Pending";
    internal const string Active = "Active";
    internal const string Closed = "Closed";
}

/// <summary>POST /api/v1/director/accounts body. JSON: fullName, contact, password.</summary>
internal sealed record DirectorIdentityRegisterRequest(string? FullName, string? Contact, string? Password);

/// <summary>POST /api/v1/director/verify body. JSON: contact, code.</summary>
internal sealed record DirectorIdentityVerifyRequest(string? Contact, string? Code);

/// <summary>POST /api/v1/director/login body. JSON: contact, password, deviceKey?, displayName?.</summary>
internal sealed record DirectorIdentityLoginRequest(
    string? Contact,
    string? Password,
    string? DeviceKey = null,
    string? DisplayName = null);

/// <summary>
/// Login success body. JSON includes <c>token</c> (and its alias <c>sessionToken</c> with the same
/// value, matching the existing pilot-client naming) so the desktop client can store the bearer
/// token returned in the response body. <c>deviceKey</c> is returned only when a new personal
/// device is auto-enrolled on first login within the active device limit.
/// </summary>
internal sealed record DirectorIdentityLoginResponse(
    string Token,
    string SessionToken,
    Guid DirectorId,
    DateTimeOffset ExpiresAtUtc,
    bool Verified,
    string Status,
    Guid DeviceId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DeviceKey = null);

/// <summary>POST /api/v1/director/recovery/start and /recovery/manual body. JSON: contact.</summary>
internal sealed record DirectorIdentityRecoveryStartRequest(string? Contact);

/// <summary>POST /api/v1/director/recovery/complete body. JSON: contact, code, newPassword.</summary>
internal sealed record DirectorIdentityRecoveryCompleteRequest(string? Contact, string? Code, string? NewPassword);

/// <summary>POST /api/v1/director/devices body. JSON: displayName, stepUpCode, revokeDeviceId.</summary>
internal sealed record DirectorIdentityDeviceRegisterRequest(
    string? DisplayName,
    string? StepUpCode,
    Guid? RevokeDeviceId);

/// <summary>POST /api/v1/director/account/close body. JSON: password (fresh proof for closure).</summary>
internal sealed record DirectorIdentityCloseRequest(string? Password);

/// <summary>Director profile returned by GET /api/v1/director/me.</summary>
internal sealed record DirectorIdentityMeResponse(
    Guid Id,
    string FullName,
    string Contact,
    bool Verified,
    string Status,
    long SecurityVersion,
    DateTimeOffset CreatedAtUtc,
    int ActiveDeviceCount);

/// <summary>One personal device as listed by GET /api/v1/director/devices. The raw device key is never returned here.</summary>
internal sealed record DirectorIdentityDeviceResponse(
    Guid Id,
    string DisplayName,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastUsedAtUtc);

/// <summary>Result of registering a personal device; <c>deviceKey</c> is shown exactly once.</summary>
internal sealed record DirectorIdentityDeviceRegisteredResponse(
    Guid Id,
    string DisplayName,
    string Status,
    string DeviceKey,
    DateTimeOffset CreatedAtUtc);
