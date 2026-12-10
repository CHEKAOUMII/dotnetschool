// M0 minimum settings — users/roles administration (settings-users page).
// Electron sources: main/repos/users.js, main/auth/permissions.js, user_cycle_access.
// Role slugs preserved verbatim: 10 stored roles; 'developer' is never stored.
// All operations are admin-only. Password hashing/verification and login belong to
// the auth package (Application/Auth); this slice covers directory administration:
// create/disable, role assignment, page access and cycle access, including the
// last-usable-cycle guard (a user must keep at least one usable cycle).

using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.Data;

namespace Pencil2.Application.SettingsMin;

/// <summary>Stored role slugs. Delegates to <see cref="Auth.Roles"/> (one vocabulary).</summary>
public static class WellKnownRoles
{
    public const string Admin = Roles.Admin;
    public const string Principal = Roles.Principal;
    public const string Supervisor = Roles.Supervisor;
    public const string ExternalGuardian = Roles.ExternalGuardian;
    public const string InternalGuardian = Roles.InternalGuardian;
    public const string AdminAssistant = Roles.AdminAssistant;
    public const string EducationalSpecialist = Roles.EducationalSpecialist;
    public const string SocialSpecialist = Roles.SocialSpecialist;
    public const string Teacher = Roles.Teacher;
    public const string Viewer = Roles.Viewer;

    /// <summary>Never stored in the DB; bypasses all checks in Electron.</summary>
    public const string Developer = Roles.Developer;

    public static readonly IReadOnlyList<string> Allowed = Roles.AllowedRoles;

    public static readonly IReadOnlyList<string> WriteRoles =
        Allowed.Where(r => r != Viewer).ToList();

    public static bool IsStorable(string? role) => Roles.IsAllowed(role);
}

public sealed record UserAdminDto(
    long Id,
    string Name,
    string Email,
    string Role,
    bool Disabled,
    bool MustChangePassword,
    IReadOnlyList<string> CycleAccess,
    string? LastLoginAt);

public sealed record CreateUserRequest(
    string Name, string Email, string Role, string Password, IReadOnlyList<string> CycleAccess);

/// <summary>
/// User directory administration. Implemented by Infrastructure/Auth (auth package);
/// defined here so the M0 settings-users viewmodels have a stable contract.
/// </summary>
public interface IUserAdminStore
{
    Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default);
    Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default);
    Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default);
    Task SetRoleAsync(long id, string role, CancellationToken ct = default);
    Task SetDisabledAsync(long id, bool disabled, CancellationToken ct = default);
    Task SetCycleAccessAsync(long id, IReadOnlyList<string> cycleCodes, CancellationToken ct = default);
    /// <summary>Stores a hash already computed outside the unit of work.</summary>
    Task ResetPasswordAsync(long id, string passwordHash, bool mustChange, CancellationToken ct = default);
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

public interface IUserAdminOperations : IUserAdminDirectory
{
    Task<long> CreateAsync(CreateUserRequest request, CancellationToken ct = default);
    Task SetRoleAsync(long id, string role, CancellationToken ct = default);
    Task SetDisabledAsync(long id, bool disabled, CancellationToken ct = default);
    Task SetCycleAccessAsync(long id, IReadOnlyList<string> cycleCodes, CancellationToken ct = default);
    Task<PasswordResetResult> ResetPasswordAsync(long id, string newPassword, CancellationToken ct = default);
}

public sealed class UserAdminService : IUserAdminOperations
{
    private static readonly SemaphoreSlim LastAdminGate = new(1, 1);

    private readonly IUserAdminStore _store;
    private readonly IActorProvider _actor;
    private readonly IDatabaseKeyPasswordSlot? _keySlot;
    private readonly IPasswordHasher? _hasher;
    private readonly IUnitOfWork? _unit;
    private readonly Action<Exception, long>? _reportPromotionFailure;

    public UserAdminService(
        IUserAdminStore store,
        IActorProvider actor,
        IDatabaseKeyPasswordSlot? keySlot = null,
        IPasswordHasher? hasher = null,
        IUnitOfWork? unit = null,
        Action<Exception, long>? reportPromotionFailure = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(actor);
        _store = store;
        _actor = actor;
        _keySlot = keySlot;
        _hasher = hasher;
        _unit = unit;
        _reportPromotionFailure = reportPromotionFailure;
    }

    public async Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.UserAdmin);
        return await _store.ListAsync(ct);
    }

    public async Task<long> CreateAsync(
        CreateUserRequest request, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.UserAdmin);
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Email))
        {
            throw new ApplicationValidationException("اسم المستخدم وبريده مطلوبان");
        }

        if (!WellKnownRoles.IsStorable(request.Role))
        {
            throw new ApplicationValidationException($"الدور غير صالح: {request.Role}");
        }

        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 8)
        {
            throw new ApplicationValidationException("كلمة المرور مطلوبة (8 أحرف على الأقل)");
        }

        RequireUsableCycle(request.CycleAccess);
        return await _store.CreateAsync(request with
        {
            Name = request.Name.Trim(),
            Email = request.Email.Trim().ToLowerInvariant(),
            Role = request.Role.Trim(),
        }, ct);
    }

    public async Task SetRoleAsync(
        long id, string role, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.UserAdmin);
        if (id <= 0)
        {
            throw new ApplicationValidationException("معرف المستخدم غير صالح.");
        }

        if (!WellKnownRoles.IsStorable(role))
        {
            throw new ApplicationValidationException($"الدور غير صالح: {role}");
        }

        string nextRole = role.Trim();
        await LastAdminGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ExecuteAsync(async token =>
            {
                UserAdminDto target = await RequireUserAsync(id, token).ConfigureAwait(false);
                if (target is { Disabled: false }
                    && IsAdmin(target.Role)
                    && !IsAdmin(nextRole)
                    && await CountActiveAdminsAsync(token).ConfigureAwait(false) <= 1)
                {
                    throw new ApplicationValidationException(
                        "لا يمكن تغيير دور آخر مدير نشط في التطبيق", "LAST_ADMIN");
                }

                await _store.SetRoleAsync(id, nextRole, token).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            LastAdminGate.Release();
        }
    }

    public async Task SetDisabledAsync(
        long id, bool disabled, CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.UserAdmin);
        if (id <= 0)
        {
            throw new ApplicationValidationException("معرف المستخدم غير صالح.");
        }

        if (disabled && id == actor.UserId)
        {
            throw new ApplicationValidationException("لا يمكن تعطيل الحساب الحالي");
        }

        await LastAdminGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ExecuteAsync(async token =>
            {
                UserAdminDto target = await RequireUserAsync(id, token).ConfigureAwait(false);
                if (disabled
                    && target is { Disabled: false }
                    && IsAdmin(target.Role)
                    && await CountActiveAdminsAsync(token).ConfigureAwait(false) <= 1)
                {
                    throw new ApplicationValidationException(
                        "لا يمكن تعطيل آخر مدير نشط في التطبيق", "LAST_ADMIN");
                }

                await _store.SetDisabledAsync(id, disabled, token).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            LastAdminGate.Release();
        }
    }

    private static bool IsAdmin(string? role) =>
        string.Equals(role?.Trim(), WellKnownRoles.Admin, StringComparison.OrdinalIgnoreCase);

    private async Task<int> CountActiveAdminsAsync(CancellationToken ct)
    {
        IReadOnlyList<UserAdminDto> users = await _store.ListAsync(ct).ConfigureAwait(false);
        return users.Count(u => !u.Disabled && IsAdmin(u.Role));
    }

    private async Task<UserAdminDto> RequireUserAsync(long id, CancellationToken ct)
    {
        return await _store.GetByIdAsync(id, ct).ConfigureAwait(false)
            ?? throw new UserAdminException(UserAdminException.UserNotFoundCode, "المستخدم غير موجود");
    }

    /// <summary>
    /// Last-usable-cycle guard: a user must keep at least one cycle access row.
    /// Removing the final cycle is refused rather than leaving an unusable login.
    /// </summary>
    public async Task SetCycleAccessAsync(
        long id, IReadOnlyList<string> cycleCodes,
        CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.UserAdmin);
        if (id <= 0)
        {
            throw new ApplicationValidationException("معرف المستخدم غير صالح.");
        }

        RequireUsableCycle(cycleCodes);
        await _store.SetCycleAccessAsync(id, cycleCodes, ct);
    }

    /// <summary>
    /// N6: the login hash and the DB-key password slot change together. The slow
    /// hash runs before the unit; the key slot is staged inside it and promoted only
    /// after the commit, so a failed write never leaves the two secrets apart.
    /// </summary>
    public async Task<PasswordResetResult> ResetPasswordAsync(
        long id, string newPassword, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.UserAdmin);
        if (id <= 0)
        {
            throw new ApplicationValidationException("معرف المستخدم غير صالح.");
        }

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8)
        {
            throw new ApplicationValidationException("كلمة المرور مطلوبة (8 أحرف على الأقل)");
        }

        IPasswordHasher hasher = _hasher
            ?? throw new InvalidOperationException("Password hashing is not configured.");
        string newHash = hasher.Hash(newPassword);

        long owner = _keySlot is null
            ? 0
            : await _keySlot.GetOwnerUserIdAsync(ct).ConfigureAwait(false);
        bool stageOwner = _keySlot is not null && owner == id;
        bool staged = false;
        await ExecuteAsync(async token =>
        {
            await RequireUserAsync(id, token).ConfigureAwait(false);
            await _store.ResetPasswordAsync(id, newHash, mustChange: true, token)
                .ConfigureAwait(false);
            if (stageOwner)
            {
                staged = await _keySlot!.StagePasswordAsync(id, newPassword, token)
                    .ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);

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

    private async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct)
    {
        if (_unit is null)
        {
            await work(ct).ConfigureAwait(false);
            return;
        }

        await _unit.ExecuteAsync(work, ct).ConfigureAwait(false);
    }

    private static void RequireUsableCycle(IReadOnlyList<string>? cycleCodes)
    {
        if (cycleCodes is null || cycleCodes.Count == 0)
        {
            throw new ApplicationValidationException(
                "يجب أن يحتفظ المستخدم بسلك تعليمي واحد على الأقل", "LAST_USABLE_CYCLE");
        }
    }
}
