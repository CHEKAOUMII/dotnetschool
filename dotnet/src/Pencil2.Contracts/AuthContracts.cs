namespace Pencil2.Contracts;

/// <summary>Credentials payload for session sign-in.</summary>
public sealed record LoginRequest(string UserName, string Password);

/// <summary>Authenticated session token and user context returned on sign-in.</summary>
public sealed record LoginResponse(
    string SessionToken,
    DateTimeOffset ExpiresAtUtc,
    SessionInfoDto Session);

/// <summary>Active user session metadata and cycle/year scope.</summary>
public sealed record SessionInfoDto(
    long UserId,
    string UserName,
    string? Email,
    string Role,
    bool MustChangePassword,
    IReadOnlyList<string> AllowedCycles,
    string DefaultSchoolYear,
    long ConfigVersion);

/// <summary>Server health and configuration status payload.</summary>
public sealed record HealthStatusResponse(
    string Status,
    string Provider,
    DateTimeOffset ServerTimeUtc,
    long ConfigVersion);
