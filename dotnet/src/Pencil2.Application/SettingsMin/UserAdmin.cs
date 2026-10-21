// M0 minimum settings — users/roles administration (settings-users page).
// Electron sources: main/repos/users.js, main/auth/permissions.js, user_cycle_access.
// Role slugs preserved verbatim: 10 stored roles; 'developer' is never stored.
// All operations are admin-only. Password hashing/verification and login belong to
// the auth package (Application/Auth); this slice covers directory administration:
// create/disable, role assignment, page access and cycle access, including the
// last-usable-cycle guard (a user must keep at least one usable cycle).

using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;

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
    Task ResetPasswordAsync(long id, string newPassword, bool mustChange, CancellationToken ct = default);
}

/// <summary>
/// D3: keeps the database-key password slot in step with the login password of the
/// account that owns it (the first-run admin). Implemented over the key file.
/// </summary>
public interface IDatabaseKeyPasswordSlot
{
    /// <summary>Owning user id; 0 when encryption is off or no owner is recorded.</summary>
    Task<long> GetOwnerUserIdAsync(CancellationToken ct = default);

    /// <summary>Re-wraps the DB-key password slot when <paramref name="userId"/> owns it.</summary>
    Task<bool> RewrapAsync(long userId, string newPassword, CancellationToken ct = default);
}

/// <summary>D3 outcome of a password reset, for the warning the UI shows.</summary>
public sealed record PasswordResetResult(bool KeySlotRewrapped, bool KeySlotOwnerMismatch);

public sealed class UserAdminService
{
    private readonly IUserAdminStore _store;
    private readonly IActorProvider _actor;
    private readonly IDatabaseKeyPasswordSlot? _keySlot;

    public UserAdminService(
        IUserAdminStore store, IActorProvider actor, IDatabaseKeyPasswordSlot? keySlot = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(actor);
        _store = store;
        _actor = actor;
        _keySlot = keySlot;
    }

    public async Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Permission.UserAdmin);
        return await _store.ListAsync(ct);
    }

    public async Task<long> CreateAsync(
        CreateUserRequest request, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Permission.UserAdmin);
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Email))
        {
            throw new StudentValidationException("اسم المستخدم وبريده مطلوبان");
        }

        if (!WellKnownRoles.IsStorable(request.Role))
        {
            throw new StudentValidationException($"الدور غير صالح: {request.Role}");
        }

        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 8)
        {
            throw new StudentValidationException("كلمة المرور مطلوبة (8 أحرف على الأقل)");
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
        AccessPolicy.Require(_actor.Current, Permission.UserAdmin);
        if (id <= 0)
        {
            throw new StudentValidationException("Invalid user id");
        }

        if (!WellKnownRoles.IsStorable(role))
        {
            throw new StudentValidationException($"الدور غير صالح: {role}");
        }

        UserAdminDto? target = await _store.GetByIdAsync(id, ct);
        string nextRole = role.Trim();
        if (target is { Disabled: false }
            && IsAdmin(target.Role)
            && !IsAdmin(nextRole)
            && await CountActiveAdminsAsync(ct) <= 1)
        {
            throw new StudentValidationException("لا يمكن تغيير دور آخر مدير نشط في التطبيق");
        }

        await _store.SetRoleAsync(id, nextRole, ct);
    }

    public async Task SetDisabledAsync(
        long id, bool disabled, CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Permission.UserAdmin);
        if (id <= 0)
        {
            throw new StudentValidationException("Invalid user id");
        }

        if (disabled && id == actor.UserId)
        {
            throw new StudentValidationException("لا يمكن تعطيل الحساب الحالي");
        }

        UserAdminDto? target = await _store.GetByIdAsync(id, ct);
        if (disabled
            && target is { Disabled: false }
            && IsAdmin(target.Role)
            && await CountActiveAdminsAsync(ct) <= 1)
        {
            throw new StudentValidationException("لا يمكن تعطيل آخر مدير نشط في التطبيق");
        }

        await _store.SetDisabledAsync(id, disabled, ct);
    }

    private static bool IsAdmin(string? role) =>
        string.Equals(role?.Trim(), WellKnownRoles.Admin, StringComparison.OrdinalIgnoreCase);

    private async Task<int> CountActiveAdminsAsync(CancellationToken ct)
    {
        IReadOnlyList<UserAdminDto> users = await _store.ListAsync(ct);
        return users.Count(u => !u.Disabled && IsAdmin(u.Role));
    }

    /// <summary>
    /// Last-usable-cycle guard: a user must keep at least one cycle access row.
    /// Removing the final cycle is refused rather than leaving an unusable login.
    /// </summary>
    public async Task SetCycleAccessAsync(
        long id, IReadOnlyList<string> cycleCodes,
        CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Permission.UserAdmin);
        if (id <= 0)
        {
            throw new StudentValidationException("Invalid user id");
        }

        RequireUsableCycle(cycleCodes);
        await _store.SetCycleAccessAsync(id, cycleCodes, ct);
    }

    public async Task<PasswordResetResult> ResetPasswordAsync(
        long id, string newPassword, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Permission.UserAdmin);
        if (id <= 0)
        {
            throw new StudentValidationException("Invalid user id");
        }

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8)
        {
            throw new StudentValidationException("كلمة المرور مطلوبة (8 أحرف على الأقل)");
        }

        long owner = _keySlot is null ? 0 : await _keySlot.GetOwnerUserIdAsync(ct).ConfigureAwait(false);
        bool rewrapped = false;
        if (_keySlot is not null && owner == id)
        {
            // D3: re-wrap before the login hash changes. If this fails, the reset
            // is aborted and the two secrets never drift apart.
            rewrapped = await _keySlot.RewrapAsync(id, newPassword, ct).ConfigureAwait(false);
        }

        await _store.ResetPasswordAsync(id, newPassword, mustChange: true, ct).ConfigureAwait(false);
        return new PasswordResetResult(rewrapped, _keySlot is not null && owner > 0 && owner != id);
    }

    private static void RequireUsableCycle(IReadOnlyList<string>? cycleCodes)
    {
        if (cycleCodes is null || cycleCodes.Count == 0)
        {
            throw new StudentValidationException(
                "يجب أن يحتفظ المستخدم بسلك تعليمي واحد على الأقل", "LAST_USABLE_CYCLE");
        }
    }
}
