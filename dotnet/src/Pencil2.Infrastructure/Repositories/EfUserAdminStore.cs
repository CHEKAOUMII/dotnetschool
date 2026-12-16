using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// User directory administration over the ambient unit of work. Every write takes
/// one transaction-scoped advisory lock first, then re-reads the actor and the
/// target inside the transaction: the active Directeur count and the identifier
/// reservation are always evaluated against committed state, on any number of
/// server instances. The account change, its audit row and the session revocation
/// commit or roll back together.
/// </summary>
public sealed class EfUserAdminStore : IUserAdminStore
{
    public const string CreatedReason = "account-created";
    public const string SessionsRevokedReason = "sessions-revoked";
    public const string ProfileUpdatedReason = "profile-updated";
    public const string RoleChangedReason = "role-changed";
    public const string DisabledReason = "account-disabled";
    public const string EnabledReason = "account-enabled";
    public const string PasswordResetReason = "password-reset";

    private readonly AmbientDbScope _db;
    private readonly IUnitOfWork _unit;
    private readonly TimeProvider _clock;
    private readonly IUserSessionRevocation? _sessions;

    public EfUserAdminStore(
        IDbContextFactory<Pencil2DbContext> factory,
        TimeProvider clock,
        AmbientDbScope? ambient = null,
        IUnitOfWork? unit = null,
        IUserSessionRevocation? sessions = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
        _unit = unit ?? new EfUnitOfWork(_db);
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _sessions = sessions;
    }

    public async Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        List<UserAccount> users = await lease.Context.Users.AsNoTracking()
            .OrderBy(u => u.Name)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return users.Select(ToDto).ToArray();
    }

    public async Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        UserAccount? user = await lease.Context.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == id, ct)
            .ConfigureAwait(false);
        return user is null ? null : ToDto(user);
    }

    public Task<long> CreateAsync(
        NewUserAccount account, string passwordHash, long actorUserId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentException.ThrowIfNullOrWhiteSpace(passwordHash);

        return _unit.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = _db.Lease();
            Pencil2DbContext db = lease.Context;
            await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, token).ConfigureAwait(false);
            await RequireActiveDirecteurAsync(db, actorUserId, token).ConfigureAwait(false);
            if (IsDirecteur(account.Role) && await HasPersonallyManagedDirectorAsync(db, token).ConfigureAwait(false))
            {
                throw new AuthorizationException(
                    "DIRECTOR_LOCAL_ADMIN_FORBIDDEN",
                    "لا يمكن إنشاء حساب مدير محلي في وضع الترخيص الشخصي.");
            }
            await RequireIdentifiersAvailableAsync(db, excludingId: null, account.Name, account.Email, token)
                .ConfigureAwait(false);

            UserAccount user = new()
            {
                Name = account.Name,
                FullName = account.FullName,
                Email = account.Email,
                Role = account.Role,
                PasswordHash = passwordHash,
                MustChangePassword = true,
                TemporaryPasswordExpiresAtUtc = NewTemporaryPasswordExpiry(),
            };
            db.Users.Add(user);
            using (AuditSaveChangesInterceptor.WithReason(CreatedReason))
            {
                await db.SaveChangesAsync(token).ConfigureAwait(false);
            }

            return user.Id;
        }, ct);
    }

    public Task<UserAdminDto> UpdateProfileAsync(
        long id, UpdateUserProfileRequest request, long actorUserId, CancellationToken ct = default) =>
        ChangeAsync(actorUserId, id, request.ExpectedRevision, new AccountChange(
            ProfileUpdatedReason,
            RevokesSessions: false,
            GuardsLastDirecteur: false,
            async (db, target, token) =>
            {
                await RequireIdentifiersAvailableAsync(db, target.Id, request.Name, request.Email, token)
                    .ConfigureAwait(false);
                target.FullName = request.FullName;
                target.Name = request.Name;
                target.Email = request.Email;
            }), ct);

    public Task<UserAdminDto> SetRoleAsync(
        long id, ChangeUserRoleRequest request, long actorUserId, CancellationToken ct = default) =>
        ChangeAsync(actorUserId, id, request.ExpectedRevision, new AccountChange(
            RoleChangedReason,
            RevokesSessions: true,
            GuardsLastDirecteur: true,
            async (db, target, token) =>
            {
                if (target.IsPersonallyManagedDirector
                    || (IsDirecteur(request.Role) && await HasPersonallyManagedDirectorAsync(db, token).ConfigureAwait(false)))
                {
                    throw new AuthorizationException(
                        "DIRECTOR_LOCAL_ADMIN_FORBIDDEN",
                        "لا يمكن ترقية حساب إلى دور مدير أو تغيير دور المدير المرتبط بالترخيص الشخصي محلياً.");
                }

                target.Role = request.Role;
            }), ct);

    public Task<UserAdminDto> SetDisabledAsync(
        long id, SetUserDisabledRequest request, long actorUserId, CancellationToken ct = default) =>
        ChangeAsync(actorUserId, id, request.ExpectedRevision, new AccountChange(
            request.Disabled ? DisabledReason : EnabledReason,
            RevokesSessions: request.Disabled,
            GuardsLastDirecteur: true,
            async (db, target, token) =>
            {
                if (target.IsPersonallyManagedDirector
                    || (!request.Disabled && IsDirecteur(request.Role!) && await HasPersonallyManagedDirectorAsync(db, token).ConfigureAwait(false)))
                {
                    throw new AuthorizationException(
                        "DIRECTOR_LOCAL_ADMIN_FORBIDDEN",
                        "لا يمكن تفعيل أو تعديل حالة مدير مرتبط بالترخيص الشخصي محلياً.");
                }

                if (target.Disabled == request.Disabled)
                {
                    throw new UserAdminException(UserAdminException.RevisionConflictCode,
                        "حالة الحساب لا تسمح بهذا التغيير. أعد تحميل البيانات.");
                }

                if (request.Disabled && target.Id == actorUserId)
                {
                    throw new UserAdminException(UserAdminException.SelfDisableCode, "لا يمكن تعطيل الحساب الحالي");
                }

                // The role and the enabled state are one change: reactivation always
                // applies the role the Directeur chose in the same request.
                target.Disabled = request.Disabled;
                target.Role = request.Disabled ? target.Role : request.Role!;
            }), ct);

    public Task<UserAdminDto> ResetPasswordAsync(
        long id,
        string passwordHash,
        long expectedRevision,
        long actorUserId,
        Func<CancellationToken, Task>? stageWithinUnit = null,
        CancellationToken ct = default) =>
        ChangeAsync(actorUserId, id, expectedRevision, new AccountChange(
            PasswordResetReason,
            RevokesSessions: true,
            GuardsLastDirecteur: false,
            async (db, target, token) =>
            {
                if (target.IsPersonallyManagedDirector)
                {
                    throw new AuthorizationException(
                        "DIRECTOR_LOCAL_ADMIN_FORBIDDEN",
                        "لا يمكن إعادة تعيين كلمة مرور المدير المرتبط بالترخيص الشخصي محلياً.");
                }

                // Reissue: the new hash and a fresh 72-hour expiry replace the old
                // secret together. Password-change references are bound to the
                // previous hash and revision, so outstanding ones stop matching.
                // A settings-table deadline from first-Directeur provisioning is
                // superseded by the column value written here and removed in the
                // same unit (ExecuteDelete keeps bookkeeping out of audit rows).
                target.PasswordHash = passwordHash;
                target.MustChangePassword = true;
                target.TemporaryPasswordExpiresAtUtc = NewTemporaryPasswordExpiry();
                if (stageWithinUnit is not null)
                {
                    await stageWithinUnit(token).ConfigureAwait(false);
                }
            }), ct);

    public Task RevokeSessionsAsync(long id, long actorUserId, CancellationToken ct = default) =>
        _unit.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = _db.Lease();
            Pencil2DbContext db = lease.Context;
            await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, token).ConfigureAwait(false);
            await RequireActiveDirecteurAsync(db, actorUserId, token).ConfigureAwait(false);
            UserAccount target = await RequireTargetAsync(db, id, token).ConfigureAwait(false);

            await RevokeSessionsOfAsync(target.Id, token).ConfigureAwait(false);

            // The sign-out changes no account column, so the interceptor has nothing
            // to record: write the event explicitly.
            db.AuditLog.Add(new AuditLogEntry
            {
                UtcAt = _clock.GetUtcNow().UtcDateTime,
                ActorUserId = actorUserId,
                Action = AuditAction.SessionsRevoked,
                EntityType = nameof(UserAccount),
                EntityId = target.Id.ToString(CultureInfo.InvariantCulture),
                AfterJson = "{\"SessionsRevoked\":true}",
                Reason = SessionsRevokedReason,
            });
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);

    /// <summary>What one administrative edit does to an account.</summary>
    private sealed record AccountChange(
        string Reason,
        bool RevokesSessions,
        bool GuardsLastDirecteur,
        Func<Pencil2DbContext, UserAccount, CancellationToken, Task> Apply);

    private async Task<UserAdminDto> ChangeAsync(
        long actorUserId, long targetId, long expectedRevision, AccountChange change, CancellationToken ct)
    {
        return await _unit.ExecuteAsync(async token =>
        {
            await using DbContextLease lease = _db.Lease();
            Pencil2DbContext db = lease.Context;

            // One lock for every account write: the checks below see committed state.
            await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, token).ConfigureAwait(false);
            await RequireActiveDirecteurAsync(db, actorUserId, token).ConfigureAwait(false);
            UserAccount target = await RequireTargetAsync(db, targetId, token).ConfigureAwait(false);

            if (target.Revision != expectedRevision)
            {
                throw new UserAdminException(
                    UserAdminException.RevisionConflictCode,
                    "تغير هذا الحساب منذ تحميله. أعد تحميل البيانات ثم أعد المحاولة.");
            }

            bool wasActiveDirecteur = !target.Disabled && IsDirecteur(target.Role);
            await change.Apply(db, target, token).ConfigureAwait(false);
            if (change.GuardsLastDirecteur && wasActiveDirecteur)
            {
                await RequireStaysActiveOrAnotherDirecteurAsync(db, target, token).ConfigureAwait(false);
            }

            target.Revision = checked(target.Revision + 1);
            using (AuditSaveChangesInterceptor.WithReason(change.Reason))
            {
                await db.SaveChangesAsync(token).ConfigureAwait(false);
            }

            if (change.RevokesSessions)
            {
                await RevokeSessionsOfAsync(target.Id, token).ConfigureAwait(false);
            }

            return ToDto(target);
        }, ct).ConfigureAwait(false);
    }

    private DateTime NewTemporaryPasswordExpiry() =>
        _clock.GetUtcNow().UtcDateTime.Add(LoginService.TemporaryPasswordLifetime);

    private async Task RevokeSessionsOfAsync(long userId, CancellationToken ct)
    {
        if (_sessions is not null)
        {
            await _sessions.RevokeAllForUserAsync(userId, ct).ConfigureAwait(false);
        }
    }

    private static bool IsDirecteur(string role) => Roles.Normalize(role) == Roles.Directeur;

    private static Task<bool> HasPersonallyManagedDirectorAsync(Pencil2DbContext db, CancellationToken ct) =>
        db.Users.AsNoTracking().AnyAsync(u => u.IsPersonallyManagedDirector, ct);

    /// <summary>
    /// The actor is re-read under the lock: a Directeur demoted or disabled by a
    /// concurrent request can no longer administer accounts.
    /// </summary>
    private static async Task RequireActiveDirecteurAsync(Pencil2DbContext db, long actorUserId, CancellationToken ct)
    {
        UserAccount? actor = await db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == actorUserId, ct)
            .ConfigureAwait(false);
        if (actor is null || actor.Disabled || !IsDirecteur(actor.Role))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }
    }

    private static async Task<UserAccount> RequireTargetAsync(Pencil2DbContext db, long id, CancellationToken ct) =>
        await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct).ConfigureAwait(false)
        ?? throw new UserAdminException(UserAdminException.UserNotFoundCode, "المستخدم غير موجود");

    /// <summary>
    /// An account that was an active Directeur before the change must still be one
    /// afterwards, unless another active Directeur remains.
    /// </summary>
    private static async Task RequireStaysActiveOrAnotherDirecteurAsync(
        Pencil2DbContext db, UserAccount target, CancellationToken ct)
    {
        bool staysActiveDirecteur = !target.Disabled && IsDirecteur(target.Role);
        if (staysActiveDirecteur)
        {
            return;
        }

        bool another = await db.Users.AsNoTracking()
            .AnyAsync(u => u.Id != target.Id && !u.Disabled && u.Role == Roles.Directeur, ct)
            .ConfigureAwait(false);
        if (!another)
        {
            throw new UserAdminException(
                UserAdminException.LastDirecteurCode,
                "لا يمكن تغيير دور أو تعطيل آخر مدير مؤسسة نشط");
        }
    }

    /// <summary>
    /// Reserves the username and the optional email across every account, enabled
    /// or disabled, including the cross-field case of one account's username equal
    /// to another account's email.
    /// </summary>
    private static async Task RequireIdentifiersAvailableAsync(
        Pencil2DbContext db, long? excludingId, string name, string? email, CancellationToken ct)
    {
        // Compare in the database with the same collation as sign-in. ICU also
        // recognizes equivalent Unicode spellings that an ordinal comparison misses.
        var accounts = db.Users.AsNoTracking().Where(u => u.Id != excludingId);
        var identifiers = db.Database.IsNpgsql()
            ? accounts.Select(u => new { u.Name, Email = EF.Functions.Collate(u.Email!, "pencil2_nocase") })
            : accounts.Select(u => new { u.Name, Email = EF.Functions.Collate(u.Email!, "NOCASE") });
        bool taken = await identifiers.AnyAsync(u =>
            u.Name == name || u.Email == name
            || (email != null && (u.Name == email || u.Email == email)), ct).ConfigureAwait(false);
        if (taken)
        {
            throw new UserAdminException(
                UserAdminException.IdentifierTakenCode,
                "اسم المستخدم أو البريد الإلكتروني مستخدم بالفعل من طرف حساب آخر، بما في ذلك الحسابات المعطلة");
        }
    }

    private static UserAdminDto ToDto(UserAccount user) =>
        new(
            user.Id,
            user.Name,
            user.FullName,
            user.Email,
            user.Role,
            user.Disabled,
            user.MustChangePassword,
            user.LastLoginAt?.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            user.Revision);
}
