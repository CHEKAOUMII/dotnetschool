// Wave-9 platform-operator MFA endpoints (feature 15 completion): the
// login that actually issues the per-operator session the panel already
// required since wave 8, plus logout. Default-off twice over: maps NOTHING
// unless PlatformOperatorAuthOptions.Enabled is true AND the MFA service
// itself is enabled. Login delegates all credential work to
// PlatformOperatorMfaService (PBKDF2 + TOTP, replay protection, per-operator
// attempt window); every success/failure is audited through the wave-9
// audit sink (failures never record the supplied username). A successful
// login whose audit append fails is revoked again and answered 503 — an
// unaudited admin session is never handed out. NOT called from Program.cs;
// coordinator wiring notes are in the wave-9 agent-5 report. Production
// transport (HTTPS termination, source throttling in front of this route)
// stays coordinator-owned, exactly as for the monitoring auth pattern.
// Wave-10: an optional per-operator MFA provider may be composed; when
// it is, a disabled provider maps nothing and a login whose operator
// factor stands revoked is denied (and any just-issued session revoked)
// even if the underlying service minted one — defense in depth behind
// the service-level revocation. Absent provider = wave-9 behavior.
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>Coordinator-bound operator-auth options. Disabled by default.</summary>
public sealed class PlatformOperatorAuthOptions
{
    public const string ProposedConfigurationKey = "Tenancy:PlatformOperatorAuthEnabled";

    public bool Enabled { get; init; }
}

/// <summary>MFA login body. All fields are caller-supplied; none is logged.</summary>
public sealed record PlatformOperatorLoginRequest(string? Username, string? Password, string? TotpCode);

/// <summary>
/// Successful login response. The token is shown exactly once here; only its
/// SHA-256 hash is retained server-side (PlatformOperatorMfaService).
/// </summary>
public sealed record PlatformOperatorLoginResponse(Guid OperatorId, string Token, DateTimeOffset ExpiresAtUtc);

/// <summary>Default-off operator MFA login/logout endpoints.</summary>
public static class PlatformOperatorAuthEndpoints
{
    public static void MapPlatformOperatorAuthEndpoints(
        this IEndpointRouteBuilder endpoints,
        PlatformOperatorMfaService? mfa,
        PlatformOperatorAuthOptions options,
        IPlatformAdminAuditSink? auditSink = null,
        IPlatformOperatorMfaProvider? mfaProvider = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled || mfa is null || !mfa.Enabled
            || (mfaProvider is not null && !mfaProvider.Enabled))
        {
            return;
        }

        endpoints.MapPost("/api/v1/platform/auth/login", async (
            PlatformOperatorLoginRequest? request,
            CancellationToken ct) =>
        {
            PlatformOperatorSession? session = request is null
                ? null
                : mfa.Authenticate(request.Username, request.Password, request.TotpCode);
            if (session is not null && mfaProvider is not null
                && mfaProvider.IsOperatorFactorRevoked(session.OperatorId))
            {
                // Provider says this operator's factor stands revoked:
                // kill the just-minted session and deny as a failed login.
                mfa.Revoke(session.OperatorId, session.Token);
                session = null;
            }

            if (session is null)
            {
                await AuditQuietlyAsync(auditSink, new PlatformAdminAuditEvent(
                    Guid.NewGuid(), Guid.Empty,
                    PlatformAdminAuditActors.Unauthenticated,
                    PlatformAdminAuditActions.PlatformAuthLogin, "Authentication failed",
                    PlatformAdminAuditOutcomes.Denied), ct).ConfigureAwait(false);
                return Results.Unauthorized();
            }

            try
            {
                await AuditAsync(auditSink, new PlatformAdminAuditEvent(
                    Guid.NewGuid(), Guid.Empty,
                    PlatformAdminAuditActors.ForOperator(session.OperatorId),
                    PlatformAdminAuditActions.PlatformAuthLogin, "Authentication succeeded",
                    PlatformAdminAuditOutcomes.Authenticated), ct).ConfigureAwait(false);
            }
            catch
            {
                // Fail closed: no unaudited admin session leaves the server.
                mfa.Revoke(session.OperatorId, session.Token);
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            return Results.Ok(new PlatformOperatorLoginResponse(session.OperatorId, session.Token, session.ExpiresAtUtc));
        });

        endpoints.MapPost("/api/v1/platform/auth/logout", async (
            HttpContext http,
            CancellationToken ct) =>
        {
            string token = http.Request.Headers[PlatformPanelOptions.SessionHeaderName].ToString();
            Guid operatorId = Guid.Empty;
            if (!string.IsNullOrEmpty(token) && mfa.TryGetOperatorId(token, out Guid resolved))
            {
                operatorId = resolved;
                mfa.Revoke(resolved, token);
            }

            // Idempotent: unknown/expired tokens still answer 204. Only a
            // token that actually resolved to a live session is audited.
            if (operatorId != Guid.Empty)
            {
                await AuditQuietlyAsync(auditSink, new PlatformAdminAuditEvent(
                    Guid.NewGuid(), Guid.Empty,
                    PlatformAdminAuditActors.ForOperator(operatorId),
                    PlatformAdminAuditActions.PlatformAuthLogout, "Session revoked",
                    PlatformAdminAuditOutcomes.LoggedOut), ct).ConfigureAwait(false);
            }

            return Results.NoContent();
        });
    }

    private static Task AuditAsync(
        IPlatformAdminAuditSink? sink, PlatformAdminAuditEvent auditEvent, CancellationToken ct) =>
        sink?.AppendAsync(auditEvent, ct) ?? Task.CompletedTask;

    private static async Task AuditQuietlyAsync(
        IPlatformAdminAuditSink? sink, PlatformAdminAuditEvent auditEvent, CancellationToken ct)
    {
        try
        {
            await AuditAsync(sink, auditEvent, ct).ConfigureAwait(false);
        }
        catch
        {
            // The outcome being audited (a denial, or an idempotent logout)
            // already stands; a broken sink must not widen access here.
        }
    }
}
