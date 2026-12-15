using System.Security.Cryptography;
using System.Text;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// Request-scoped verified office binding carried in an <see cref="AsyncLocal{T}"/>
/// so both HTTP handlers and <see cref="OfficeBoundOpaqueSessionStore"/> can pin
/// newly minted sessions and verify presented sessions against the active binding.
/// </summary>
internal sealed record OfficeBindingRequestContext(
    Guid BindingId,
    Guid TenantId,
    string OfficeLabel)
{
    private static readonly AsyncLocal<OfficeBindingRequestContext?> CurrentScope = new();

    public static OfficeBindingRequestContext? Current => CurrentScope.Value;

    public static IDisposable Enter(OfficeBindingRequestContext? context)
    {
        OfficeBindingRequestContext? previous = CurrentScope.Value;
        CurrentScope.Value = context;
        return new ScopeRestorer(previous);
    }

    private sealed class ScopeRestorer(OfficeBindingRequestContext? previous) : IDisposable
    {
        public void Dispose() => CurrentScope.Value = previous;
    }
}

/// <summary>
/// Decorates <see cref="IOpaqueSessionStore"/> so sessions issued while a verified
/// office binding is active are durably pinned to that <c>BindingId</c> in the
/// school's database, and every subsequent HTTP or SignalR validation fails closed
/// if the binding was revoked or mismatched.
/// </summary>
internal sealed class OfficeBoundOpaqueSessionStore(
    IOpaqueSessionStore inner,
    OfficeBindingStore bindings,
    TenantOperationScope? tenantScope = null,
    Microsoft.Extensions.Options.IOptions<OfficeBindingOptions>? options = null) : IOpaqueSessionStore
{
    private readonly IOpaqueSessionStore _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly OfficeBindingStore _bindings = bindings ?? throw new ArgumentNullException(nameof(bindings));
    private readonly TenantOperationScope? _tenantScope = tenantScope;
    private readonly Microsoft.Extensions.Options.IOptions<OfficeBindingOptions>? _options = options;

    public async Task<(string RawToken, OpaqueSessionRecord Session)> CreateAsync(
        long userId,
        string userName,
        string? email,
        string role,
        IReadOnlyList<string> allowedCycles,
        CancellationToken ct = default)
    {
        (string RawToken, OpaqueSessionRecord Session) created = await _inner
            .CreateAsync(userId, userName, email, role, allowedCycles, ct)
            .ConfigureAwait(false);
        await TryPinSessionAsync(created.Session, ct).ConfigureAwait(false);
        return created;
    }

    public async Task<(string RawToken, OpaqueSessionRecord Session)> ReplaceAllAsync(
        long userId,
        string userName,
        string? email,
        string role,
        IReadOnlyList<string> allowedCycles,
        CancellationToken ct = default)
    {
        (string RawToken, OpaqueSessionRecord Session) replaced = await _inner
            .ReplaceAllAsync(userId, userName, email, role, allowedCycles, ct)
            .ConfigureAwait(false);
        await TryPinSessionAsync(replaced.Session, ct).ConfigureAwait(false);
        return replaced;
    }

    public Task<OpaqueSessionRecord?> ValidateAndTouchAsync(string rawToken, CancellationToken ct = default) =>
        ValidateCoreAsync(rawToken, touch: true, ct);

    public Task<OpaqueSessionRecord?> ValidateWithoutTouchAsync(string rawToken, CancellationToken ct = default) =>
        ValidateCoreAsync(rawToken, touch: false, ct);

    public async Task RevokeAsync(string rawToken, CancellationToken ct = default)
    {
        await _inner.RevokeAsync(rawToken, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(rawToken) && TryGetCurrentTenantId(out _))
        {
            await _bindings.UnpinSessionAsync(HashToken(rawToken), ct).ConfigureAwait(false);
        }
    }

    public Task RevokeAllForUserAsync(long userId, CancellationToken ct = default) =>
        _inner.RevokeAllForUserAsync(userId, ct);

    private async Task<OpaqueSessionRecord?> ValidateCoreAsync(
        string rawToken,
        bool touch,
        CancellationToken ct)
    {
        if (!TryGetCurrentTenantId(out Guid tenantId))
        {
            return await (touch ? _inner.ValidateAndTouchAsync(rawToken, ct)
                : _inner.ValidateWithoutTouchAsync(rawToken, ct)).ConfigureAwait(false);
        }

        // A mismatched office must neither extend nor revoke the original session.
        OpaqueSessionRecord? session = await _inner.ValidateWithoutTouchAsync(rawToken, ct).ConfigureAwait(false);
        if (session is null)
        {
            return null;
        }

        Guid? presentedBindingId = OfficeBindingRequestContext.Current?.BindingId;
        bool requireBinding = _options?.Value.RequireOfficeBinding == true;
        bool valid = await _bindings.ValidateSessionBindingAsync(
            tenantId,
            session.TokenHash,
            presentedBindingId,
            requireBinding,
            ct).ConfigureAwait(false);
        if (!valid)
        {
            return null;
        }

        return touch ? await _inner.ValidateAndTouchAsync(rawToken, ct).ConfigureAwait(false) : session;
    }

    private async Task TryPinSessionAsync(OpaqueSessionRecord session, CancellationToken ct)
    {
        if (OfficeBindingRequestContext.Current is not { } bindingContext)
        {
            return;
        }

        if (!TryGetCurrentTenantId(out Guid tenantId) || bindingContext.TenantId != tenantId)
        {
            return;
        }

        await _bindings.PinSessionToBindingAsync(tenantId, session.TokenHash, bindingContext.BindingId, ct)
            .ConfigureAwait(false);
    }

    private bool TryGetCurrentTenantId(out Guid tenantId)
    {
        tenantId = Guid.Empty;
        if (_tenantScope is null)
        {
            return false;
        }

        try
        {
            tenantId = _tenantScope.RequireCurrent().TenantId;
            return tenantId != Guid.Empty;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static string HashToken(string rawToken) =>
        OfficeBindingToken.ComputeSha256Hex(rawToken);
}
