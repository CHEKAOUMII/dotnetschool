using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy;

namespace Pencil2.Server.DirectorLicensing;

internal sealed class LocalDirectorAdminUnavailableException(string message, Exception innerException)
    : Exception(message, innerException);

/// <summary>
/// Enforces B3 (P1-4) inside <see cref="UserAdminService"/>: when a school
/// tenant is in <c>Personal</c> or <c>Frozen</c> mode, local creation,
/// promotion, reactivation or password reset of <c>directeur</c> accounts is
/// refused (403), while <c>Legacy</c>/<c>Shadow</c> and staff management
/// keep working normally.
/// </summary>
internal sealed class TenantLocalDirectorAdminPolicy(
    ISchoolSessionAssignmentValidator validator,
    IDbContextFactory<Pencil2DbContext> schoolFactory,
    TenantOperationScope? tenantScope = null,
    IHttpContextAccessor? httpContextAccessor = null) : ILocalDirectorAdminPolicy
{
    private readonly ISchoolSessionAssignmentValidator _validator = validator ?? throw new ArgumentNullException(nameof(validator));
    private readonly IDbContextFactory<Pencil2DbContext> _schoolFactory = schoolFactory ?? throw new ArgumentNullException(nameof(schoolFactory));
    private readonly TenantOperationScope? _tenantScope = tenantScope;
    private readonly IHttpContextAccessor? _httpContextAccessor = httpContextAccessor;

    public async Task EnsureLocalDirectorCreateAllowedAsync(CancellationToken ct = default)
    {
        if (!await IsEnforcedTenantAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        throw Forbidden("لا يمكن إنشاء حساب مدير محلي في وضع الترخيص الشخصي.");
    }

    public async Task EnsureLocalDirectorRoleTransitionAllowedAsync(
        long targetUserId, string targetRole, CancellationToken ct = default)
    {
        if (!await IsEnforcedTenantAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        if (string.Equals(Roles.Normalize(targetRole), Roles.Directeur, StringComparison.Ordinal))
        {
            throw Forbidden("لا يمكن ترقية أو تفعيل حساب بدور مدير في وضع الترخيص الشخصي.");
        }

        await EnsureTargetNotProtectedDirecteurAsync(
            targetUserId,
            "لا يمكن تعديل دور أو حالة حساب المدير المرتبط بالترخيص الشخصي محلياً.",
            ct).ConfigureAwait(false);
    }

    public async Task EnsureLocalDirectorPasswordResetAllowedAsync(long targetUserId, CancellationToken ct = default)
    {
        if (!await IsEnforcedTenantAsync(ct).ConfigureAwait(false))
        {
            return;
        }

        await EnsureTargetNotProtectedDirecteurAsync(
            targetUserId,
            "لا يمكن إعادة تعيين كلمة مرور المدير المرتبط بالترخيص الشخصي محلياً.",
            ct).ConfigureAwait(false);
    }

    private async Task EnsureTargetNotProtectedDirecteurAsync(
        long targetUserId, string message, CancellationToken ct)
    {
        await using Pencil2DbContext db = await _schoolFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        UserAccount? target = await db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == targetUserId, ct)
            .ConfigureAwait(false);
        if (target is not null
            && (target.IsPersonallyManagedDirector
                || string.Equals(Roles.Normalize(target.Role), Roles.Directeur, StringComparison.Ordinal)))
        {
            throw Forbidden(message);
        }
    }

    private async Task<bool> IsEnforcedTenantAsync(CancellationToken ct)
    {
        Guid? tenantId = ResolveTenantId();
        if (tenantId is not { } resolved || resolved == Guid.Empty)
        {
            return false;
        }

        string? mode;
        try
        {
            mode = await _validator.GetModeAsync(resolved, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is DbException or TimeoutException or InvalidOperationException)
        {
            throw new LocalDirectorAdminUnavailableException(
                "Unable to verify tenant entitlement mode for local director administration.", ex);
        }

        return SchoolSessionPolicy.IsEnforcedMode(mode);
    }

    private Guid? ResolveTenantId()
    {
        if (_tenantScope is not null)
        {
            try
            {
                return _tenantScope.RequireCurrent().TenantId;
            }
            catch (InvalidOperationException)
            {
                // No active tenant operation; check HttpContext fallback below.
            }
        }

        return _httpContextAccessor?.HttpContext?.GetTenantBinding()?.TenantId;
    }

    private static AuthorizationException Forbidden(string message) =>
        new("DIRECTOR_LOCAL_ADMIN_FORBIDDEN", message);
}
