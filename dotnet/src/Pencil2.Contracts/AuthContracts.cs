namespace Pencil2.Contracts;

/// <summary>Credentials payload for session sign-in.</summary>
public sealed record LoginRequest(string UserName, string Password);

/// <summary>Credentials for replacing a temporary password before sign-in completes.</summary>
public sealed record ChangePasswordRequest(
    string UserName,
    string CurrentPassword,
    string NewPassword)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PasswordChangeReference { get; init; }
}

/// <summary>Authenticated session token and user context returned on sign-in.</summary>
public sealed record LoginResponse(
    string SessionToken,
    DateTimeOffset ExpiresAtUtc,
    SessionInfoDto Session)
{
    // Older servers omit this capability. Never send a heartbeat to an unrecognised route.
    public bool OfficeTelemetryEnabled { get; init; }
}

/// <summary>Active user session metadata and cycle/year scope.</summary>
public sealed record SessionInfoDto(
    long UserId,
    string UserName,
    string? Email,
    string Role,
    bool MustChangePassword,
    IReadOnlyList<string> AllowedCycles,
    string DefaultSchoolYear,
    long ConfigVersion)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SchoolSessionIdentity? School { get; init; }
}

public sealed record SchoolSessionIdentity(Guid TenantId, string LoginCode, long AccessGeneration)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TenantKind { get; init; }
}

/// <summary>Server health and configuration status payload.</summary>
public sealed record HealthStatusResponse(
    string Status,
    string Provider,
    DateTimeOffset ServerTimeUtc,
    long ConfigVersion);
