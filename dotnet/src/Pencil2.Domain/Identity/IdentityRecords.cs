// M0 persistence records: users, key/value settings, school identity, and
// login-attempt state. Reference/config tables: plain POCOs (no soft delete); the
// access-control tables are audited (Task 7). Users are disabled via `Disabled`,
// never deleted; login-attempt state is transient and deliberately not audited.
// `page_role_access` and `user_cycle_access` are retained as inert history: the
// fixed role matrix (ADR 0004) neither reads nor writes them.

using Pencil2.Domain.Common;

namespace Pencil2.Domain.Identity;

public sealed class UserAccount : IAudited
{
    public long Id { get; set; }

    /// <summary>Sign-in username (<c>users.name</c>). The login identifier, distinct from the display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Display name. An account created without one uses its username.</summary>
    public string FullName { get; set; } = string.Empty;

    /// <summary>Optional second sign-in identifier. Blank is stored as null.</summary>
    public string? Email { get; set; }

    /// <summary>One of the four stored role slugs. There is no default: a role is always chosen.</summary>
    public string Role { get; set; } = string.Empty;

    public string? PasswordHash { get; set; }

    public bool Disabled { get; set; }

    public bool MustChangePassword { get; set; }

    /// <summary>
    /// Expiry of the temporary password while <see cref="MustChangePassword"/> is set
    /// (spec 3.2 step 6: issued with a 72-hour validity). Null means the credential
    /// carries no recorded expiry (accounts issued before the expiry column) and is
    /// cleared again when the mandatory change completes.
    /// </summary>
    public DateTime? TemporaryPasswordExpiresAtUtc { get; set; }

    public DateTime? LastLoginAt { get; set; }

    /// <summary>
    /// Permanent personal director identity linked to this local account
    /// (director personal license, unit 02). Null for locally managed
    /// accounts that predate the personal-license conversion; the migration
    /// never backfills an assumed identity onto existing rows.
    /// </summary>
    public Guid? DirectorAccountId { get; set; }

    /// <summary>
    /// True only for a <c>directeur</c> account whose sign-in is governed by
    /// the linked personal director identity instead of the local password.
    /// Enforced by database check constraints together with
    /// <see cref="DirectorAccountId"/>.
    /// </summary>
    public bool IsPersonallyManagedDirector { get; set; }

    /// <summary>
    /// Advanced by every administrative edit. A client sends back the revision it
    /// loaded so a stale save is refused instead of overwriting newer data. Ordinary
    /// sign-in stamps do not touch it.
    /// </summary>
    public long Revision { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>Retired per-account cycle grant. Kept unread as history (ADR 0004).</summary>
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

/// <summary>Retired per-page role override. Kept unread as history (ADR 0004).</summary>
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
