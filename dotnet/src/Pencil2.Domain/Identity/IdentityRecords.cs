// M0 persistence records: users, per-cycle access, key/value settings, school identity,
// page-role overrides and login-attempt state. Reference/config tables: plain POCOs
// (no soft delete, no audit); users are disabled via `Disabled`, never deleted.

namespace Pencil2.Domain.Identity;

public sealed class UserAccount
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string Role { get; set; } = "viewer";
    public string? PasswordHash { get; set; }
    public bool Disabled { get; set; }
    public bool MustChangePassword { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class UserCycleAccessRow
{
    public long UserId { get; set; }
    public string CycleCode { get; set; } = string.Empty;
}

public sealed class SettingRow
{
    public string Key { get; set; } = string.Empty;
    public string? Value { get; set; }
}

public sealed class SchoolIdentityRow
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class PageRoleAccessRow
{
    public string PageKey { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public bool Allowed { get; set; } = true;
}

public sealed class LoginAttemptRow
{
    public long UserId { get; set; }
    public long Attempts { get; set; }
    public long LockedUntilMs { get; set; }
    public long UpdatedAtMs { get; set; }
}
