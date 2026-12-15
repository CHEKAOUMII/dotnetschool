using System.Globalization;
using Pencil2.Server.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Reliability;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Subscriptions;

namespace Pencil2.Server.Security;

/// <summary>
/// Stamps client/config version headers on every response, enforces minimum client version,
/// authenticates opaque session tokens, validates requested cycle access, and binds ambient request identity.
/// </summary>
public sealed class ServerContextMiddleware(RequestDelegate next)
{
    private readonly RequestDelegate _next = next ?? throw new ArgumentNullException(nameof(next));

    public async Task InvokeAsync(
        HttpContext context,
        IOpaqueSessionStore sessionStore,
        IDbContextFactory<Pencil2DbContext> dbContextFactory,
        ServerRequestContextAccessor requestContextAccessor,
        AmbientCurrentUser ambientCurrentUser,
        IConfigVersionService configVersion,
        IOptions<ServerOptions> options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sessionStore);
        ArgumentNullException.ThrowIfNull(dbContextFactory);
        ArgumentNullException.ThrowIfNull(requestContextAccessor);
        ArgumentNullException.ThrowIfNull(ambientCurrentUser);
        ArgumentNullException.ThrowIfNull(configVersion);
        ArgumentNullException.ThrowIfNull(options);

        ServerOptions serverOptions = options.Value;
        bool isExempt = IsExemptRoute(context.Request.Path);
        bool hideConfigVersion = IsHealthRoute(context.Request.Path)
            && context.RequestServices.GetRequiredService<IHostEnvironment>().IsProduction();
        TenantRequestBinding? tenantBinding = context.GetTenantBinding();

        string effectiveMinText = serverOptions.MinClientVersion;
        Version? effectiveMinVersion = Version.TryParse(effectiveMinText, out Version? parsed) ? parsed : null;

        if (tenantBinding is null)
        {
            TryStampVersionHeaders(context.Response, serverOptions, configVersion, isExempt, hideConfigVersion);

            context.Response.OnStarting(() =>
            {
                TryStampVersionHeaders(context.Response, serverOptions, configVersion, isExempt, hideConfigVersion);
                return Task.CompletedTask;
            });
        }
        else
        {
            context.Response.Headers[Pencil2HttpHeaders.AppMinVersion] = effectiveMinText;
        }

        List<string> appVersions = ReadHeaderValues(context.Request.Headers, Pencil2HttpHeaders.AppVersion);
        foreach (string rawAppVersion in appVersions)
        {
            if (!Version.TryParse(rawAppVersion, out Version? clientVersion))
            {
                await WriteErrorAsync(
                    context,
                    StatusCodes.Status400BadRequest,
                    "APP_VERSION_INVALID",
                    $"Header '{Pencil2HttpHeaders.AppVersion}' value '{rawAppVersion}' is not a valid version.")
                    .ConfigureAwait(false);
                return;
            }

            if (effectiveMinVersion is not null && clientVersion < effectiveMinVersion)
            {
                context.RequestServices.GetService<Monitoring.OfficeMetrics>()?.RejectVersion();
                await WriteErrorAsync(
                    context,
                    StatusCodes.Status426UpgradeRequired,
                    "APP_VERSION_OUTDATED",
                    $"Client version '{clientVersion}' is below the minimum supported version '{effectiveMinText}'.")
                    .ConfigureAwait(false);
                return;
            }
        }

        if (isExempt)
        {
            // TenantAuthentication enforces the mandatory tenant client version
            // before school resolution. Preserve legacy single-school sign-in.
            await _next(context).ConfigureAwait(false);
            return;
        }

        string? rawToken = ReadOptionalHeader(context.Request.Headers, Pencil2HttpHeaders.SessionToken);
        if (rawToken is null)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                "UNAUTHENTICATED",
                "Authentication session token is required.")
                .ConfigureAwait(false);
            return;
        }

        bool passive = context.Request.Path.StartsWithSegments(OfficeTelemetry.Path)
            || OfficeRealtimeHub.IsPassiveRequest(context.Request);
        OpaqueSessionRecord? session = await (passive
            ? sessionStore.ValidateWithoutTouchAsync(rawToken, context.RequestAborted)
            : sessionStore.ValidateAndTouchAsync(rawToken, context.RequestAborted)).ConfigureAwait(false);
        if (session is null)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                "UNAUTHENTICATED",
                "Session token is invalid or expired.")
                .ConfigureAwait(false);
            return;
        }

        if (appVersions.Count == 0)
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status400BadRequest,
                "APP_VERSION_REQUIRED",
                $"Header '{Pencil2HttpHeaders.AppVersion}' is required.")
                .ConfigureAwait(false);
            return;
        }

        // Validate live account state (disabled, password-change required and role) on
        // every request so a direct account change takes effect on active tokens.
        LiveAuthorization live = await RefreshLiveAuthorizationAsync(
            dbContextFactory, session, context.RequestAborted).ConfigureAwait(false);
        if (live.Session is null)
        {
            await sessionStore.RevokeAsync(rawToken, context.RequestAborted).ConfigureAwait(false);
            if (live.PasswordChangeRequired)
            {
                await WriteErrorAsync(
                    context,
                    StatusCodes.Status403Forbidden,
                    LoginService.PasswordChangeRequiredCode,
                    "Password change is required before this session can continue.")
                    .ConfigureAwait(false);
            }
            else
            {
                await WriteErrorAsync(
                    context,
                    StatusCodes.Status401Unauthorized,
                    "ACCOUNT_DISABLED",
                    "User account is disabled or no longer active.")
                    .ConfigureAwait(false);
            }

            return;
        }

        session = live.Session;

        // The session row lives in the routed school's database, but its issuance
        // binding must also match the live registry decision: a raised access
        // generation (suspension, restore, destination switch) revokes it here.
        if (tenantBinding is not null
            && (session.TenantId != tenantBinding.TenantId
                || session.AccessGeneration != tenantBinding.AccessGeneration))
        {
            await sessionStore.RevokeAsync(rawToken, context.RequestAborted).ConfigureAwait(false);
            await WriteErrorAsync(
                context,
                StatusCodes.Status401Unauthorized,
                "UNAUTHENTICATED",
                "Session token is invalid or expired.")
                .ConfigureAwait(false);
            return;
        }

        // Stage 11 (director personal licence): in a migrated tenant the
        // assignment is re-checked live in the registry on every request
        // (session identity/version, assignment window + cutoff, school
        // operational/entitlement state, then profile/archive/licence). No
        // validator registered (feature not wired) or a Legacy/Shadow tenant
        // keeps today's behaviour exactly. An expired licence with a still
        // valid assignment keeps reads/exports alive but refuses writes the
        // subscription inventory gates; a registry outage answers retryable
        // 503 and never falls back to a cached allow.
        ISchoolSessionAssignmentValidator? assignmentValidator =
            context.RequestServices.GetService<ISchoolSessionAssignmentValidator>();
        if (tenantBinding is not null && assignmentValidator is not null)
        {
            SchoolSessionDecision assignmentDecision = await assignmentValidator.ValidateAsync(
                session, tenantBinding.TenantId, tenantBinding.AccessGeneration, context.RequestAborted)
                .ConfigureAwait(false);
            switch (assignmentDecision.Kind)
            {
                case SchoolSessionDecisionKind.Denied:
                case SchoolSessionDecisionKind.NotFound:
                    await sessionStore.RevokeAsync(rawToken, context.RequestAborted).ConfigureAwait(false);
                    await WriteErrorAsync(
                        context,
                        StatusCodes.Status403Forbidden,
                        assignmentDecision.ReasonCode,
                        "School session is no longer authorized for this school.")
                        .ConfigureAwait(false);
                    return;
                case SchoolSessionDecisionKind.Unavailable:
                    await WriteErrorAsync(
                        context,
                        StatusCodes.Status503ServiceUnavailable,
                        assignmentDecision.ReasonCode,
                        "School session could not be verified. Please retry.")
                        .ConfigureAwait(false);
                    return;
                case SchoolSessionDecisionKind.ReadOnlyLicenseExpired:
                    SubscriptionWriteClassification classification = SubscriptionWritePolicy.Classify(
                        context.Request.Method, context.Request.Path.Value);
                    if (classification.Outcome is SubscriptionWriteClassificationOutcome.WriteGated
                        or SubscriptionWriteClassificationOutcome.UnknownSchoolWrite)
                    {
                        await WriteErrorAsync(
                            context,
                            StatusCodes.Status403Forbidden,
                            assignmentDecision.ReasonCode,
                            "The personal licence has expired; this write is not permitted.")
                            .ConfigureAwait(false);
                        return;
                    }

                    break;
                default:
                    break;
            }
        }

        string? requestedCycle = ReadOptionalHeader(context.Request.Headers, Pencil2HttpHeaders.CycleCode);
        string? activeCycleCode;
        if (requestedCycle is not null)
        {
            if (!IsCycleAuthorized(session, requestedCycle))
            {
                await WriteErrorAsync(
                    context,
                    StatusCodes.Status403Forbidden,
                    "CYCLE_FORBIDDEN",
                    "The active session is not authorized for the requested education cycle.")
                    .ConfigureAwait(false);
                return;
            }

            activeCycleCode = requestedCycle;
        }
        else if (session.AllowedCycles.Count == 1)
        {
            activeCycleCode = session.AllowedCycles[0];
        }
        else
        {
            activeCycleCode = null;
        }

        string? selectedSchoolYear = ReadOptionalHeader(context.Request.Headers, Pencil2HttpHeaders.SchoolYear);
        string? operationId = ReadOptionalHeader(context.Request.Headers, Pencil2HttpHeaders.OperationId);

        ServerRequestContext requestContext = new(session, activeCycleCode, selectedSchoolYear, operationId);
        using IDisposable userScope = ambientCurrentUser.BeginScope(new RequestCurrentUser(session.UserId, session.UserName));
        using IDisposable requestScope = requestContextAccessor.BeginScope(requestContext);

        if (tenantBinding is not null)
        {
            // Context and authorization are proven: capture this school's config
            // version now and stamp the captured value when the response starts.
            long capturedConfigVersion = configVersion.CurrentVersion;
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.TryAdd(Pencil2HttpHeaders.ConfigVersion,
                    capturedConfigVersion.ToString(CultureInfo.InvariantCulture));
                return Task.CompletedTask;
            });
        }

        await _next(context).ConfigureAwait(false);
    }

    internal readonly record struct LiveAuthorization(OpaqueSessionRecord? Session, bool PasswordChangeRequired);

    /// <summary>
    /// Every stored role may work in every supported education cycle (ADR 0004);
    /// legacy <c>user_cycle_access</c> rows are inert history and are never read.
    /// </summary>
    private static readonly string[] SupportedCycles =
    [
        Pencil2.Domain.Grading.CycleCodes.Primary,
        Pencil2.Domain.Grading.CycleCodes.Collegial,
        Pencil2.Domain.Grading.CycleCodes.Qualifiant,
    ];

    internal static async Task<LiveAuthorization> RefreshLiveAuthorizationAsync(
        IDbContextFactory<Pencil2DbContext> dbContextFactory,
        OpaqueSessionRecord session,
        CancellationToken ct)
    {
        await using Pencil2DbContext db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        UserAccount? user = await db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == session.UserId, ct)
            .ConfigureAwait(false);
        if (user is null || user.Disabled)
        {
            return new LiveAuthorization(null, PasswordChangeRequired: false);
        }

        if (user.MustChangePassword)
        {
            return new LiveAuthorization(null, PasswordChangeRequired: true);
        }

        // A role change can commit between token validation and this read.
        // Never transfer the new role's grants to the session issued for the old one.
        if (Roles.Normalize(user.Role) is not { } liveRole
            || !string.Equals(session.Role, liveRole, StringComparison.Ordinal))
        {
            return new LiveAuthorization(null, PasswordChangeRequired: false);
        }

        return new LiveAuthorization(session with
        {
            UserName = user.Name,
            Email = user.Email,
            Role = liveRole,
            AllowedCycles = SupportedCycles,
        }, PasswordChangeRequired: false);
    }

    private static bool IsExemptRoute(PathString path) =>
        IsHealthRoute(path)
        || path.Equals("/api/v1/auth/login", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/v1/auth/change-password", StringComparison.OrdinalIgnoreCase)
        // Wave-8: invitation routes carry no school session (AwaitingActivation
        // tenants cannot have one), but the client-version floor above still
        // applies to them; the exempt branch returns before session checks.
        || path.StartsWithSegments("/api/v1/auth/invitations", StringComparison.OrdinalIgnoreCase);

    private static bool IsHealthRoute(PathString path) =>
        path.Equals("/healthz", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/readyz", StringComparison.OrdinalIgnoreCase);

    private static bool IsCycleAuthorized(OpaqueSessionRecord session, string cycleCode) =>
        session.AllowedCycles.Contains(cycleCode, StringComparer.Ordinal);

    private static List<string> ReadHeaderValues(IHeaderDictionary headers, string headerName)
    {
        if (!headers.TryGetValue(headerName, out StringValues values) || values.Count == 0)
        {
            return [];
        }

        List<string> parsed = new(values.Count);
        for (int i = 0; i < values.Count; i++)
        {
            string? value = values[i];
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            foreach (string part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                parsed.Add(part);
            }
        }

        return parsed;
    }

    private static string? ReadOptionalHeader(IHeaderDictionary headers, string headerName)
    {
        if (!headers.TryGetValue(headerName, out StringValues values))
        {
            return null;
        }

        for (int i = 0; i < values.Count; i++)
        {
            string? value = values[i];
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private static void TryStampVersionHeaders(
        HttpResponse response,
        ServerOptions serverOptions,
        IConfigVersionService configVersion,
        bool tolerateDbFailure,
        bool hideConfigVersion)
    {
        response.Headers[Pencil2HttpHeaders.AppMinVersion] = serverOptions.MinClientVersion;
        if (hideConfigVersion)
        {
            return;
        }

        try
        {
            response.Headers[Pencil2HttpHeaders.ConfigVersion] =
                configVersion.CurrentVersion.ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception) when (tolerateDbFailure)
        {
            // Keep liveness/exempt probes independent of database availability or unprovisioned schema.
        }
    }

    private static async Task WriteErrorAsync(
        HttpContext context,
        int statusCode,
        string code,
        string message)
    {
        context.Response.StatusCode = statusCode;
        ApiErrorResponse error = new(code, message, TraceId: context.TraceIdentifier);
        await context.Response
            .WriteAsJsonAsync(error, cancellationToken: context.RequestAborted)
            .ConfigureAwait(false);
    }
}
