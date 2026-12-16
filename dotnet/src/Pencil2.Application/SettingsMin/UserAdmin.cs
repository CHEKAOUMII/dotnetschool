// User account administration (settings-users page). ADR 0004: only a Directeur
// administers accounts, each account holds one of the four stored roles, and the
// username (users.name) plus an optional email are the sign-in identifiers.
// Password hashing and login belong to Auth; this slice covers the directory:
// create, edit, role change, disable, reactivate, reset, sign-out and history.
// Every write is persisted by IUserAdminStore inside one unit of work.

using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Domain.Common;

namespace Pencil2.Application.SettingsMin;

/// <summary>Stored role slugs. Delegates to <see cref="Auth.Roles"/> (one vocabulary).</summary>
public static class WellKnownRoles
{
    public const string Directeur = Roles.Directeur;
    public const string Censeur = Roles.Censeur;
    public const string Surveillant = Roles.Surveillant;
    public const string Specialiste = Roles.Specialiste;

    /// <summary>Every role an account may hold, most to least privileged.</summary>
    public static readonly IReadOnlyList<string> Allowed = Roles.All;

    public static bool IsStorable(string? role) => Roles.IsStored(role);
}

/// <summary>
/// Login identifier rules shared by account administration and sign-in. Both the
/// username and the optional email identify an account case-insensitively after
/// trimming, so both are reserved under one comparison key.
/// </summary>
public static class AccountIdentifier
{
    public const int MaxLength = 128;

    /// <summary>Trims an optional identifier; blank becomes null so it is never reserved.</summary>
    public static string? NormalizeOptional(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}

/// <summary>One account as the directory shows it. Credentials never appear here.</summary>
public sealed record UserAdminDto(
    long Id,
    string Name,
    string FullName,
    string? Email,
    string Role,
    bool Disabled,
    bool MustChangePassword,
    string? LastLoginAt,
    long Revision);

/// <summary>Creation input. The role must be chosen; nothing is selected by default.</summary>
public sealed record CreateUserRequest(
    string FullName, string Name, string Role, string Password, string? Email = null);

/// <summary>A validated account as the store persists it. The password travels only as a hash.</summary>
public sealed record NewUserAccount(string FullName, string Name, string Role, string? Email);

/// <summary>Edits full name, username and optional email. ID, role, password and state stay unchanged.</summary>
public sealed record UpdateUserProfileRequest(string FullName, string Name, string? Email, long ExpectedRevision);

/// <summary>Sets one canonical role. The expected revision rejects a stale save.</summary>
public sealed record ChangeUserRoleRequest(string Role, long ExpectedRevision);

/// <summary>
/// Disables the account, or reactivates it. Reactivation requires the role chosen
/// in the same request: a stored placeholder never enables an account on its own.
/// </summary>
public sealed record SetUserDisabledRequest(bool Disabled, long ExpectedRevision, string? Role = null);

/// <summary>Replaces the password with a temporary one that must be changed at next sign-in.</summary>
public sealed record ResetUserPasswordRequest(string NewPassword, long ExpectedRevision);

/// <summary>One permitted change of one account field. Secret fields carry no values.</summary>
public sealed record UserAccountChange(string Field, string? NewValue, string? OldValue);

/// <summary>One account history entry, already reduced to permitted fields.</summary>
public sealed record UserAccountHistoryEntry(
    int Id,
    DateTime UtcAt,
    long? ActorUserId,
    AuditAction Action,
    string? Reason,
    IReadOnlyList<UserAccountChange> Changes);

/// <summary>One page of an account's history, newest first.</summary>
public sealed record UserAccountHistoryPage(
    long UserId,
    int Page,
    int PageSize,
    IReadOnlyList<UserAccountHistoryEntry> Entries,
    bool HasMore);

/// <summary>
/// User directory persistence. Implemented by Infrastructure; every write runs in
/// one unit of work that re-reads actor and target, checks the expected revision,
/// guards the last active Directeur, reserves identifiers, audits the change and
/// revokes sessions together with it.
/// </summary>
public interface IUserAdminStore
{
    Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default);

    Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default);

    Task<long> CreateAsync(
        NewUserAccount account, string passwordHash, long actorUserId, CancellationToken ct = default);

    Task<UserAdminDto> UpdateProfileAsync(
        long id, UpdateUserProfileRequest request, long actorUserId, CancellationToken ct = default);

    Task<UserAdminDto> SetRoleAsync(
        long id, ChangeUserRoleRequest request, long actorUserId, CancellationToken ct = default);

    Task<UserAdminDto> SetDisabledAsync(
        long id, SetUserDisabledRequest request, long actorUserId, CancellationToken ct = default);

    /// <summary>
    /// Stores a hash already computed outside the unit of work and flags it as temporary.
    /// <paramref name="stageWithinUnit"/> runs inside the same transaction after the
    /// password is saved, so a companion secret never drifts from it.
    /// </summary>
    Task<UserAdminDto> ResetPasswordAsync(
        long id,
        string passwordHash,
        long expectedRevision,
        long actorUserId,
        Func<CancellationToken, Task>? stageWithinUnit = null,
        CancellationToken ct = default);

    Task RevokeSessionsAsync(long id, long actorUserId, CancellationToken ct = default);
}

/// <summary>Reads an account's audit history, projected to permitted fields only.</summary>
public interface IUserAccountHistoryReader
{
    /// <summary>Returns up to pageSize entries plus one lookahead entry for HasMore.</summary>
    Task<IReadOnlyList<UserAccountHistoryEntry>> ListAsync(
        long userId, int page, int pageSize, CancellationToken ct = default);
}

/// <summary>
/// D3: keeps the database-key password slot in step with the login password of the
/// account that owns it (the first-run admin). Implemented over the key file.
/// </summary>
public interface IDatabaseKeyPasswordSlot
{
    /// <summary>Owning user id; 0 when encryption is off or no owner is recorded.</summary>
    Task<long> GetOwnerUserIdAsync(CancellationToken ct = default);

    /// <summary>
    /// Writes the new password slot as pending without touching the live DB key.
    /// The caller promotes it only after the login-hash unit commits.
    /// </summary>
    Task<bool> StagePasswordAsync(long userId, string newPassword, CancellationToken ct = default);

    /// <summary>
    /// Promotes a previously staged password slot and rotates the live DB key.
    /// A failure leaves the pending slot for the next unlock to promote.
    /// </summary>
    Task<bool> PromoteStagedPasswordAsync(long userId, CancellationToken ct = default);
}

/// <summary>D3 outcome of a password reset, for the warning the UI shows.</summary>
public sealed record PasswordResetResult(bool KeySlotRewrapped, bool KeySlotOwnerMismatch);

public interface IUserAdminDirectory
{
    Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default);
}

/// <summary>
/// Optional tenant-mode guard for local-director account administration (B3).
/// Absent in single-school or legacy hosts; when registered, Personal/Frozen
/// mode blocks local creation, promotion, reactivation, or password reset of
/// <c>directeur</c> accounts from UserAdminService itself.
/// </summary>
public interface ILocalDirectorAdminPolicy
{
    Task EnsureLocalDirectorCreateAllowedAsync(CancellationToken ct = default);

    Task EnsureLocalDirectorRoleTransitionAllowedAsync(long targetUserId, string targetRole, CancellationToken ct = default);

    Task EnsureLocalDirectorPasswordResetAllowedAsync(long targetUserId, CancellationToken ct = default);
}

public interface IUserAdminOperations : IUserAdminDirectory
{
    Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default);

    Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default);

    Task<UserAdminDto> UpdateProfileAsync(
        long id, UpdateUserProfileRequest request, CancellationToken ct = default);

    Task<UserAdminDto> SetRoleAsync(long id, ChangeUserRoleRequest request, CancellationToken ct = default);

    Task<UserAdminDto> SetDisabledAsync(
        long id, SetUserDisabledRequest request, CancellationToken ct = default);

    Task<PasswordResetResult> ResetPasswordAsync(
        long id, ResetUserPasswordRequest request, CancellationToken ct = default);

    Task RevokeSessionsAsync(long id, CancellationToken ct = default);

    Task<UserAccountHistoryPage> GetHistoryAsync(
        long id, int page = 1, int pageSize = UserAdminService.DefaultHistoryPageSize, CancellationToken ct = default);
}

public sealed class UserAdminService : IUserAdminOperations
{
    public const int MinPasswordLength = 8;
    public const int MaxHistoryPageSize = 100;
    public const int DefaultHistoryPageSize = 25;

    private readonly IUserAdminStore _store;
    private readonly IActorProvider _actor;
    private readonly IDatabaseKeyPasswordSlot? _keySlot;
    private readonly IPasswordHasher? _hasher;
    private readonly Action<Exception, long>? _reportPromotionFailure;
    private readonly IUserAccountHistoryReader? _history;
    private readonly ILocalDirectorAdminPolicy? _localDirectorPolicy;

    public UserAdminService(
        IUserAdminStore store,
        IActorProvider actor,
        IDatabaseKeyPasswordSlot? keySlot = null,
        IPasswordHasher? hasher = null,
        Action<Exception, long>? reportPromotionFailure = null,
        IUserAccountHistoryReader? history = null,
        ILocalDirectorAdminPolicy? localDirectorPolicy = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(actor);
        _store = store;
        _actor = actor;
        _keySlot = keySlot;
        _hasher = hasher;
        _reportPromotionFailure = reportPromotionFailure;
        _history = history;
        _localDirectorPolicy = localDirectorPolicy;
    }

    public async Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.UserAdmin);
        return await _store.ListAsync(ct).ConfigureAwait(false);
    }

    public async Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.UserAdmin);
        return await _store.GetByIdAsync(id, ct).ConfigureAwait(false);
    }

    public async Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.UserAdmin);
        ArgumentNullException.ThrowIfNull(request);

        string role = RequireRole(request.Role);
        RequirePassword(request.Password);
        if (_localDirectorPolicy is not null && string.Equals(role, WellKnownRoles.Directeur, StringComparison.Ordinal))
        {
            await _localDirectorPolicy.EnsureLocalDirectorCreateAllowedAsync(ct).ConfigureAwait(false);
        }

        // The slow hash runs before the unit so no write lock is held during it.
        return await _store.CreateAsync(
            new NewUserAccount(
                FullName: RequireFullName(request.FullName),
                Name: RequireUserName(request.Name),
                Role: role,
                Email: NormalizeEmail(request.Email)),
            Hash(request.Password),
            _actor.Current.UserId,
            ct).ConfigureAwait(false);
    }

    public async Task<UserAdminDto> UpdateProfileAsync(
        long id, UpdateUserProfileRequest request, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.UserAdmin);
        ArgumentNullException.ThrowIfNull(request);
        RequireId(id);

        return await _store.UpdateProfileAsync(
            id,
            request with
            {
                FullName = RequireFullName(request.FullName),
                Name = RequireUserName(request.Name),
                Email = NormalizeEmail(request.Email),
            },
            _actor.Current.UserId,
            ct).ConfigureAwait(false);
    }

    public async Task<UserAdminDto> SetRoleAsync(
        long id, ChangeUserRoleRequest request, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.UserAdmin);
        ArgumentNullException.ThrowIfNull(request);
        RequireId(id);

        string canonicalRole = RequireRole(request.Role);
        if (_localDirectorPolicy is not null)
        {
            await _localDirectorPolicy.EnsureLocalDirectorRoleTransitionAllowedAsync(id, canonicalRole, ct)
                .ConfigureAwait(false);
        }

        return await _store.SetRoleAsync(
            id, request with { Role = canonicalRole }, _actor.Current.UserId, ct).ConfigureAwait(false);
    }

    public async Task<UserAdminDto> SetDisabledAsync(
        long id, SetUserDisabledRequest request, CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.UserAdmin);
        ArgumentNullException.ThrowIfNull(request);
        RequireId(id);

        if (request.Disabled && id == actor.UserId)
        {
            throw new UserAdminException(UserAdminException.SelfDisableCode, "لا يمكن تعطيل الحساب الحالي");
        }

        // A boolean-only request can never enable an account: the role is mandatory,
        // and it is meaningless when disabling.
        string? role = null;
        if (request.Disabled)
        {
            if (!string.IsNullOrWhiteSpace(request.Role))
            {
                throw new ApplicationValidationException(
                    "لا يمكن تحديد الدور عند تعطيل الحساب", "ROLE_UNEXPECTED");
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.Role))
            {
                throw new UserAdminException(
                    UserAdminException.RoleRequiredCode, "اختر دور الحساب عند تفعيله");
            }

            role = RequireRole(request.Role);
        }

        if (_localDirectorPolicy is not null)
        {
            await _localDirectorPolicy.EnsureLocalDirectorRoleTransitionAllowedAsync(
                id, role ?? string.Empty, ct).ConfigureAwait(false);
        }

        return await _store.SetDisabledAsync(
            id, request with { Role = role }, actor.UserId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// N6: the login hash and the DB-key password slot change together. The slow
    /// hash runs before the unit; the key slot is staged inside it and promoted only
    /// after the commit, so a failed write never leaves the two secrets apart.
    /// </summary>
    public async Task<PasswordResetResult> ResetPasswordAsync(
        long id, ResetUserPasswordRequest request, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.UserAdmin);
        ArgumentNullException.ThrowIfNull(request);
        RequireId(id);
        RequirePassword(request.NewPassword);
        if (_localDirectorPolicy is not null)
        {
            await _localDirectorPolicy.EnsureLocalDirectorPasswordResetAllowedAsync(id, ct).ConfigureAwait(false);
        }

        long owner = _keySlot is null
            ? 0
            : await _keySlot.GetOwnerUserIdAsync(ct).ConfigureAwait(false);
        bool staged = false;
        Func<CancellationToken, Task>? stageWithinUnit = null;
        if (_keySlot is not null && owner == id)
        {
            IDatabaseKeyPasswordSlot keySlot = _keySlot;
            stageWithinUnit = async token => staged = await keySlot
                .StagePasswordAsync(id, request.NewPassword, token).ConfigureAwait(false);
        }

        await _store.ResetPasswordAsync(
            id, Hash(request.NewPassword), request.ExpectedRevision, _actor.Current.UserId, stageWithinUnit, ct)
            .ConfigureAwait(false);

        bool promoted = false;
        if (staged)
        {
            try
            {
                // The hash is committed: promotion failures stay pending and the
                // next unlock with the new password picks the slot up (D-RF18).
                promoted = await _keySlot!
                    .PromoteStagedPasswordAsync(id, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _reportPromotionFailure?.Invoke(ex, id);
            }
        }

        return new PasswordResetResult(
            promoted, _keySlot is not null && owner > 0 && owner != id);
    }

    public async Task RevokeSessionsAsync(long id, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.UserAdmin);
        RequireId(id);
        await _store.RevokeSessionsAsync(id, _actor.Current.UserId, ct).ConfigureAwait(false);
    }

    public async Task<UserAccountHistoryPage> GetHistoryAsync(
        long id, int page = 1, int pageSize = DefaultHistoryPageSize, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.UserAdmin);
        RequireId(id);
        IUserAccountHistoryReader history = _history
            ?? throw new InvalidOperationException("Account history is not configured.");

        int resolvedPage = Math.Max(1, page);
        int resolvedSize = Math.Clamp(pageSize, 1, MaxHistoryPageSize);
        _ = await _store.GetByIdAsync(id, ct).ConfigureAwait(false)
            ?? throw new UserAdminException(UserAdminException.UserNotFoundCode, "المستخدم غير موجود");

        IReadOnlyList<UserAccountHistoryEntry> entries = await history
            .ListAsync(id, resolvedPage, resolvedSize, ct).ConfigureAwait(false);
        bool hasMore = entries.Count > resolvedSize;
        return new UserAccountHistoryPage(
            id,
            resolvedPage,
            resolvedSize,
            hasMore ? entries.Take(resolvedSize).ToArray() : entries,
            hasMore);
    }

    private string Hash(string password) =>
        (_hasher ?? throw new InvalidOperationException("Password hashing is not configured."))
        .Hash(password);

    /// <summary>Accepts a stored role by its canonical slug; everything else is refused.</summary>
    private static string RequireRole(string? role) =>
        Roles.Normalize(role) is { } canonical
            ? canonical
            : throw new UserAdminException(
                UserAdminException.InvalidRoleCode, "الدور غير صالح. اختر أحد الأدوار الأربعة.");

    private static void RequireId(long id)
    {
        if (id <= 0)
        {
            throw new ApplicationValidationException("معرف المستخدم غير صالح.", "INVALID_USER_ID");
        }
    }

    private static string RequireFullName(string? fullName)
    {
        string trimmed = (fullName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ApplicationValidationException("الاسم الكامل مطلوب", "FULL_NAME_REQUIRED");
        }

        if (trimmed.Length > AccountIdentifier.MaxLength)
        {
            throw new ApplicationValidationException("الاسم الكامل طويل جدًا", "FULL_NAME_TOO_LONG");
        }

        return trimmed;
    }

    private static string RequireUserName(string? userName)
    {
        string trimmed = (userName ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new ApplicationValidationException("اسم المستخدم مطلوب", "USERNAME_REQUIRED");
        }

        if (trimmed.Length > AccountIdentifier.MaxLength || trimmed.Any(char.IsWhiteSpace))
        {
            throw new ApplicationValidationException("اسم المستخدم غير صالح", "USERNAME_INVALID");
        }

        return trimmed;
    }

    private static string? NormalizeEmail(string? email)
    {
        string? trimmed = AccountIdentifier.NormalizeOptional(email);
        if (trimmed is null)
        {
            return null;
        }

        int at = trimmed.IndexOf('@');
        if (trimmed.Length > AccountIdentifier.MaxLength
            || at <= 0
            || at == trimmed.Length - 1
            || at != trimmed.LastIndexOf('@')
            || trimmed.Any(char.IsWhiteSpace))
        {
            throw new ApplicationValidationException("البريد الإلكتروني غير صالح", "EMAIL_INVALID");
        }

        // Sign-in matches the email case-insensitively; one stored spelling keeps it reserved.
        return trimmed.ToLowerInvariant();
    }

    private static void RequirePassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < MinPasswordLength)
        {
            throw new ApplicationValidationException(
                "كلمة المرور مطلوبة (8 أحرف على الأقل)", "PASSWORD_TOO_SHORT");
        }
    }
}
