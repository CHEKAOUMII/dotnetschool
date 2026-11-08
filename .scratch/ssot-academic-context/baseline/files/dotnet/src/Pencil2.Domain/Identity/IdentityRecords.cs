// M0 persistence records: users, per-cycle access, key/value settings, school identity,
// page-role overrides and login-attempt state. Reference/config tables: plain POCOs
// (no soft delete); the five access-control tables are audited (Task 7). Users are
// disabled via `Disabled`, never deleted; login-attempt state is transient and
// deliberately not audited.

using Pencil2.Domain.Common;

namespace Pencil2.Domain.Identity;

public sealed class UserAccount : IAudited
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Email { get; set; }
    public string Role { get; set; } = "viewer";
    public string? PasswordHash { get; set; }
    public bool Disabled { get; set; }
    public bool MustChangePassword { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class UserCycleAccessRow : IAudited
{
    public long UserId { get; set; }
    public string CycleCode { get; set; } = string.Empty;
}

public sealed class SettingRow : IAudited
{
    public string Key { get; set; } = string.Empty;
    public string? Value { get; set; }
}

public sealed class SchoolIdentityRow : IAudited
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class PageRoleAccessRow : IAudited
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
