// Batch-15 wave-8 platform panel HTTP endpoints (feature 15): thin,
// default-off mapping over PlatformPanelService. MapPlatformPanelEndpoints
// maps NOTHING while PlatformPanelOptions.Enabled is false (the default),
// so even a coordinator registration mistake cannot expose the panel. When
// enabled, every route requires the per-operator MFA session header; school
// sessions/tokens are meaningless here (the token resolves inside
// PlatformOperatorMfaService only). NOT called from Program.cs — the
// coordinator patches registration, route exemption from the tenant
// pipeline, and the operational-state resolver (wave-8 agent-5 report).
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
        Func<Guid, CancellationToken, Task<TenantOperationalState>>? operationalResolver = null)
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

        group.MapPost("/{tenantId:guid}/renew", async (
            Guid tenantId,
            PlatformPanelContractRequest request,
            HttpContext http,
            CancellationToken ct) =>
        {
            if (!TryResolveOperator(mfa, http, out Guid operatorId, out string? token))
            {
                return Results.Unauthorized();
            }

            try
            {
                PlatformSubscriptionMutationResult result = await panel.RenewAsync(
                    operatorId, token, tenantId, request.OperationId,
                    request.PeriodStartUtc, request.PeriodEndUtc,
                    request.GraceEndUtc, request.RetentionEndUtc,
                    request.Reason, ct).ConfigureAwait(false);
                return Results.Ok(ToMutationResponse(result));
            }
            catch (PlatformPanelAccessDeniedException)
            {
                return Results.Unauthorized();
            }
            catch (RegistrySubscriptionConcurrencyException)
            {
                return Results.Conflict();
            }
        });

        group.MapPost("/{tenantId:guid}/extend", async (
            Guid tenantId,
            PlatformPanelContractRequest request,
            HttpContext http,
            CancellationToken ct) =>
        {
            if (!TryResolveOperator(mfa, http, out Guid operatorId, out string? token))
            {
                return Results.Unauthorized();
            }

            try
            {
                PlatformSubscriptionMutationResult result = await panel.ExtendAsync(
                    operatorId, token, tenantId, request.OperationId,
                    request.PeriodStartUtc, request.PeriodEndUtc,
                    request.GraceEndUtc, request.RetentionEndUtc,
                    request.Reason, ct).ConfigureAwait(false);
                return Results.Ok(ToMutationResponse(result));
            }
            catch (PlatformPanelAccessDeniedException)
            {
                return Results.Unauthorized();
            }
            catch (RegistrySubscriptionConcurrencyException)
            {
                return Results.Conflict();
            }
        });

        group.MapPost("/{tenantId:guid}/suspend", async (
            Guid tenantId,
            PlatformPanelSuspendRequest request,
            HttpContext http,
            CancellationToken ct) =>
        {
            if (!TryResolveOperator(mfa, http, out Guid operatorId, out string? token))
            {
                return Results.Unauthorized();
            }

            try
            {
                PlatformSubscriptionMutationResult result = await panel.SuspendSubscriptionAsync(
                    operatorId, token, tenantId, request.OperationId, request.Reason, ct)
                    .ConfigureAwait(false);
                return Results.Ok(ToMutationResponse(result));
            }
            catch (PlatformPanelAccessDeniedException)
            {
                return Results.Unauthorized();
            }
            catch (RegistrySubscriptionConcurrencyException)
            {
                return Results.Conflict();
            }
        });
    }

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
}
