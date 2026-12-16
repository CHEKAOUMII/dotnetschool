// Batch-15 wave-8 platform panel HTTP endpoints (feature 15), wave-9
// separation-of-duties revision: thin, default-off mapping. Mutation routes
// no longer execute directly — renew/extend/suspend CREATE a pending
// dual-control request (202, nothing executed), and execution happens only
// on the approve route by a second operator
// (PlatformDualControlService). When no dual-control service is composed,
// mutation routes answer 503 and never fall back to direct execution.
// MapPlatformPanelEndpoints maps NOTHING while PlatformPanelOptions.Enabled
// is false (the default), so even a coordinator registration mistake cannot
// expose the panel. Every route requires the per-operator MFA session
// header; school sessions/tokens are meaningless here. NOT called from
// Program.cs with a live dual-control composition yet — coordinator wiring
// notes are in the wave-9 agent-5 report.
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>Coordinator-bound panel options. Disabled by default.</summary>
public sealed class PlatformPanelOptions
{
    public const string ProposedConfigurationKey = "Tenancy:PlatformPanelEnabled";

    /// <summary>Session header carrying the per-operator MFA session token.</summary>
    public const string SessionHeaderName = "X-Platform-Session";

    public bool Enabled { get; init; }
}

/// <summary>Renew/extend request body. Every date is caller-supplied; none is defaulted.</summary>
public sealed record PlatformPanelContractRequest(
    Guid OperationId,
    DateTimeOffset PeriodStartUtc,
    DateTimeOffset PeriodEndUtc,
    DateTimeOffset? GraceEndUtc,
    DateTimeOffset? RetentionEndUtc,
    string Reason);

/// <summary>Suspend request body.</summary>
public sealed record PlatformPanelSuspendRequest(Guid OperationId, string Reason);

/// <summary>Approve/reject request body (dual control). The factor proof is
/// optional on the wire: without a composed provider it is ignored (wave-9
/// session-only approvals); with one, approval requires a fresh proof for
/// the approving operator (wave-10 binding) and fails closed without it.</summary>
public sealed record PlatformPanelApprovalRequest(string Reason, string? FactorProofTotpCode = null);

/// <summary>Minimal response DTO for an applied (or replayed) mutation.</summary>
public sealed record PlatformPanelMutationResponse(
    Guid TenantId,
    string StoredState,
    DateTimeOffset? PeriodStartUtc,
    DateTimeOffset? PeriodEndUtc,
    DateTimeOffset? GraceEndUtc,
    DateTimeOffset? RetentionEndUtc,
    long Revision,
    bool AlreadyApplied);

/// <summary>Minimal response DTO for the subscription view.</summary>
public sealed record PlatformPanelViewResponse(
    Guid TenantId,
    string? StoredState,
    string EffectiveState,
    bool IsGraceWarningRequired,
    string ReasonCode,
    DateTimeOffset? PeriodStartUtc,
    DateTimeOffset? PeriodEndUtc,
    DateTimeOffset? GraceEndUtc,
    DateTimeOffset? RetentionEndUtc);

/// <summary>Response DTO for a created/read dual-control request. Nothing has executed yet.</summary>
public sealed record PlatformPanelDualControlResponse(
    Guid OperationId,
    Guid TenantId,
    string Action,
    string Status,
    Guid RequesterOperatorId,
    DateTimeOffset ExpiresAtUtc,
    bool AlreadyApplied);

/// <summary>
/// Isolated panel endpoints. The coordinator must map them OUTSIDE the
/// tenant-authentication pipeline (like feature-14 invitations): platform
/// operators own no school session, so tenant middleware would reject them.
/// </summary>
public static class PlatformPanelEndpoints
{
    public static void MapPlatformPanelEndpoints(
        this IEndpointRouteBuilder endpoints,
        PlatformPanelService panel,
        PlatformPanelOptions options,
        PlatformOperatorMfaService? mfa,
        Func<Guid, CancellationToken, Task<TenantOperationalState>>? operationalResolver = null,
        PlatformDualControlService? dualControl = null,
        IPlatformOperatorMfaProvider? mfaProvider = null,
        IPlatformAdminAuditSink? auditSink = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return;
        }

        RouteGroupBuilder group = endpoints.MapGroup("/api/v1/platform/subscriptions");

        group.MapGet("/{tenantId:guid}", async (
            Guid tenantId,
            HttpContext http,
            CancellationToken ct) =>
        {
            if (!TryResolveOperator(mfa, http, out Guid operatorId, out string? token))
            {
                return Results.Unauthorized();
            }

            TenantOperationalState operational = operationalResolver is null
                ? TenantOperationalState.Unknown
                : await operationalResolver(tenantId, ct).ConfigureAwait(false);
            try
            {
                PlatformPanelSubscriptionView view = await panel.GetSubscriptionViewAsync(
                    operatorId, token, tenantId, operational, ct).ConfigureAwait(false);
                return Results.Ok(ToViewResponse(view));
            }
            catch (PlatformPanelAccessDeniedException)
            {
                return Results.Unauthorized();
            }
        });

        // Wave-9: mutations CREATE pending dual-control requests (202).
        // Execution requires the approve route below by a second operator.
        group.MapPost("/{tenantId:guid}/renew", async (
            Guid tenantId,
            PlatformPanelContractRequest request,
            HttpContext http,
            CancellationToken ct) =>
        {
            if (dualControl is null)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            if (!TryResolveOperator(mfa, http, out Guid operatorId, out string? token))
            {
                return Results.Unauthorized();
            }

            try
            {
                PlatformDualControlRequestView pending = await dualControl.RequestRenewAsync(
                    operatorId, token, tenantId, request.OperationId,
                    request.PeriodStartUtc, request.PeriodEndUtc,
                    request.GraceEndUtc, request.RetentionEndUtc,
                    request.Reason, ct).ConfigureAwait(false);
                return Results.Accepted(
                    $"/api/v1/platform/subscriptions/{tenantId}/dual-control/{request.OperationId}",
                    ToDualControlResponse(pending, alreadyApplied: false));
            }
            catch (LegacySubscriptionFrozenException)
            {
                return Results.Conflict(new { code = "LEGACY_SUBSCRIPTION_FROZEN" });
            }
            catch (PlatformDualControlDeniedException ex)
            {
                return DeniedResult(ex);
            }
        });

        group.MapPost("/{tenantId:guid}/extend", async (
            Guid tenantId,
            PlatformPanelContractRequest request,
            HttpContext http,
            CancellationToken ct) =>
        {
            if (dualControl is null)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            if (!TryResolveOperator(mfa, http, out Guid operatorId, out string? token))
            {
                return Results.Unauthorized();
            }

            try
            {
                PlatformDualControlRequestView pending = await dualControl.RequestExtendAsync(
                    operatorId, token, tenantId, request.OperationId,
                    request.PeriodStartUtc, request.PeriodEndUtc,
                    request.GraceEndUtc, request.RetentionEndUtc,
                    request.Reason, ct).ConfigureAwait(false);
                return Results.Accepted(
                    $"/api/v1/platform/subscriptions/{tenantId}/dual-control/{request.OperationId}",
                    ToDualControlResponse(pending, alreadyApplied: false));
            }
            catch (LegacySubscriptionFrozenException)
            {
                return Results.Conflict(new { code = "LEGACY_SUBSCRIPTION_FROZEN" });
            }
            catch (PlatformDualControlDeniedException ex)
            {
                return DeniedResult(ex);
            }
        });

        group.MapPost("/{tenantId:guid}/suspend", async (
            Guid tenantId,
            PlatformPanelSuspendRequest request,
            HttpContext http,
            CancellationToken ct) =>
        {
            if (dualControl is null)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            if (!TryResolveOperator(mfa, http, out Guid operatorId, out string? token))
            {
                return Results.Unauthorized();
            }

            try
            {
                PlatformDualControlRequestView pending = await dualControl.RequestSuspendAsync(
                    operatorId, token, tenantId, request.OperationId,
                    request.Reason, ct).ConfigureAwait(false);
                return Results.Accepted(
                    $"/api/v1/platform/subscriptions/{tenantId}/dual-control/{request.OperationId}",
                    ToDualControlResponse(pending, alreadyApplied: false));
            }
            catch (LegacySubscriptionFrozenException)
            {
                return Results.Conflict(new { code = "LEGACY_SUBSCRIPTION_FROZEN" });
            }
            catch (PlatformDualControlDeniedException ex)
            {
                return DeniedResult(ex);
            }
        });

        group.MapPost("/{tenantId:guid}/dual-control/{operationId:guid}/approve", async (
            Guid tenantId,
            Guid operationId,
            PlatformPanelApprovalRequest request,
            HttpContext http,
            CancellationToken ct) =>
        {
            if (dualControl is null)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            if (!TryResolveOperator(mfa, http, out Guid operatorId, out string? token))
            {
                return Results.Unauthorized();
            }

            try
            {
                // Wave-10 MFA binding: with a provider composed, approval
                // additionally requires the approver's own fresh factor
                // proof (audited step-up inside the helper); without one
                // this is exactly the wave-9 session-only call.
                PlatformSubscriptionMutationResult result = mfaProvider is null
                    ? await dualControl.ApproveAndExecuteAsync(
                        operatorId, token, tenantId, operationId, request.Reason, ct).ConfigureAwait(false)
                    : await dualControl.ApproveWithFreshFactorAsync(
                        mfaProvider, auditSink, operatorId, token,
                        request.FactorProofTotpCode, tenantId, operationId,
                        request.Reason, ct).ConfigureAwait(false);
                return Results.Ok(ToMutationResponse(result));
            }
            catch (LegacySubscriptionFrozenException)
            {
                return Results.Conflict(new { code = "LEGACY_SUBSCRIPTION_FROZEN" });
            }
            catch (PlatformDualControlDeniedException ex)
            {
                return DeniedResult(ex);
            }
            catch (RegistrySubscriptionConcurrencyException)
            {
                return Results.Conflict();
            }
        });

        group.MapPost("/{tenantId:guid}/dual-control/{operationId:guid}/reject", async (
            Guid tenantId,
            Guid operationId,
            PlatformPanelApprovalRequest request,
            HttpContext http,
            CancellationToken ct) =>
        {
            if (dualControl is null)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            if (!TryResolveOperator(mfa, http, out Guid operatorId, out string? token))
            {
                return Results.Unauthorized();
            }

            try
            {
                PlatformDualControlRequestView rejected = await dualControl.RejectAsync(
                    operatorId, token, tenantId, operationId, request.Reason, ct).ConfigureAwait(false);
                return Results.Ok(ToDualControlResponse(rejected, alreadyApplied: false));
            }
            catch (PlatformDualControlDeniedException ex)
            {
                return DeniedResult(ex);
            }
        });

        group.MapGet("/{tenantId:guid}/dual-control/{operationId:guid}", async (
            Guid tenantId,
            Guid operationId,
            HttpContext http,
            CancellationToken ct) =>
        {
            if (dualControl is null)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            if (!TryResolveOperator(mfa, http, out Guid operatorId, out string? token))
            {
                return Results.Unauthorized();
            }

            try
            {
                PlatformDualControlRequestView status = await dualControl.GetStatusAsync(
                    operatorId, token, operationId, ct).ConfigureAwait(false);
                if (status.TenantId != tenantId)
                {
                    return Results.NotFound();
                }

                return Results.Ok(ToDualControlResponse(status, alreadyApplied: false));
            }
            catch (PlatformDualControlDeniedException ex)
            {
                return DeniedResult(ex);
            }
        });
    }

    private static IResult DeniedResult(PlatformDualControlDeniedException ex) =>
        // Wave-10: missing/failed fresh factor proof is an authentication
        // failure (401), like a missing session — not a 403 authorization.
        ex.ReasonCode is PlatformDualControlDeniedException.NoSessionCode
            or PlatformDualControlDeniedException.DisabledCode
            or PlatformDualControlDeniedException.AssertionRequiredCode
            or PlatformDualControlDeniedException.AssertionVerificationFailedCode
            ? Results.Unauthorized()
            : Results.StatusCode(StatusCodes.Status403Forbidden);

    private static bool TryResolveOperator(
        PlatformOperatorMfaService? mfa,
        HttpContext http,
        out Guid operatorId,
        out string? token)
    {
        operatorId = Guid.Empty;
        token = http.Request.Headers[PlatformPanelOptions.SessionHeaderName].ToString();
        if (mfa is null || string.IsNullOrEmpty(token))
        {
            return false;
        }

        return mfa.TryGetOperatorId(token, out operatorId);
    }

    private static PlatformPanelMutationResponse ToMutationResponse(PlatformSubscriptionMutationResult result) =>
        new(
            result.Subscription.TenantId,
            result.Subscription.StoredState.ToString(),
            result.Subscription.PeriodStartUtc,
            result.Subscription.PeriodEndUtc,
            result.Subscription.GraceEndUtc,
            result.Subscription.RetentionEndUtc,
            result.Subscription.Revision,
            result.AlreadyApplied);

    private static PlatformPanelViewResponse ToViewResponse(PlatformPanelSubscriptionView view) =>
        new(
            view.TenantId,
            view.Subscription?.StoredState.ToString(),
            view.EffectiveSubscriptionState.ToString(),
            view.IsGraceWarningRequired,
            view.ReasonCode,
            view.Subscription?.PeriodStartUtc,
            view.Subscription?.PeriodEndUtc,
            view.Subscription?.GraceEndUtc,
            view.Subscription?.RetentionEndUtc);

    private static PlatformPanelDualControlResponse ToDualControlResponse(
        PlatformDualControlRequestView view, bool alreadyApplied) =>
        new(
            view.OperationId,
            view.TenantId,
            view.Action.ToString(),
            view.Status.ToString(),
            view.RequesterOperatorId,
            view.ExpiresAtUtc,
            alreadyApplied);
}
