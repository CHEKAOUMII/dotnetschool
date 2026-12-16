using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Routing;
using Pencil2.Server.Tenancy.Subscriptions;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// The destination proven for the current request by tenant routing: the tenant
/// identity, its normalized login code and the live registry access generation.
/// Carried in <see cref="HttpContext.Items"/> for the remainder of the request only.
/// </summary>
internal sealed record TenantRequestBinding(Guid TenantId, string LoginCode, long AccessGeneration, string? TenantKind);

internal static class TenantRequestBindingExtensions
{
    internal const string ItemKey = "Pencil2.TenantBinding";

    internal static TenantRequestBinding? GetTenantBinding(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items.TryGetValue(ItemKey, out object? value)
            ? value as TenantRequestBinding
            : null;
    }

    internal static void SetTenantBinding(this HttpContext context, TenantRequestBinding binding)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(binding);
        context.Items[ItemKey] = binding;
    }
}

/// <summary>
/// Batch-05 multi-school authentication composition. <see cref="AddTenantAuthentication"/>
/// registers the stateless authentication services (none of them holds school state);
/// <see cref="UseTenantAuthentication"/> installs, in order, the source guard
/// (forwarded headers + rate limiter through <see cref="AuthEndpointProtection"/>), the
/// client-version guard, school-code routing through <see cref="TenantOperations"/> and
/// finally <see cref="ServerContextMiddleware"/>, then maps the auth routes.
///
/// Host contract (the composition root owns these calls):
/// call <c>AuthEndpointProtection.Add(builder)</c> before <c>Build()</c> so the
/// credential rate-limit policy and forwarded-headers options exist, register tenant
/// persistence with <c>AddTenantHosting(registryConnection, credentials)</c>, then
/// <c>AddTenantAuthentication()</c>; after <c>Build()</c> call
/// <c>UseTenantAuthentication()</c> exactly once — do not also call
/// <c>AuthEndpointProtection.Use</c> or <c>MapAuthEndpoints</c>. Platform routes
/// (<c>/healthz</c>, <c>/readyz</c>, <c>/monitor</c>) bypass tenancy entirely.
/// </summary>
internal static class TenantAuthentication
{
    private const string InvalidCredentialsMessage = "اسم المستخدم أو كلمة المرور غير صحيحة";

    // Same dummy PBKDF2 hash LoginService verifies for unknown accounts, so an unknown
    // school code costs the same hashing work as a wrong password (T02 timing parity).
    private const string DummyPasswordHash =
        "pbkdf2$600000$000102030405060708090a0b0c0d0e0f$" +
        "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f";

    internal static IServiceCollection AddTenantAuthentication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Per-request/accessor singletons carry no school state: the request context
        // itself is AsyncLocal-scoped by ServerContextMiddleware.
        // Effective tenant minimum (review #5): a post-configure raises the
        // configured ServerOptions.MinClientVersion to at least the
        // multi-school floor, after every Configure/bind registration in any
        // host, so a higher operator-configured minimum is honoured and a
        // lower one can never undercut the floor. Registering the old
        // unconditional Configure here overwrote a higher configured value.
        services.AddTransient<IPostConfigureOptions<ServerOptions>, TenantMinimumClientVersionPostConfigure>();
        // Read-only calendar settlement (review #9): the tenant calendar asks
        // this optional policy before persisting an expired-reopen settlement
        // discovered while refreshing. Absent gate = today's behaviour.
        services.TryAddSingleton<ITenantCalendarSettlementPolicy>(sp =>
            new SubscriptionCalendarSettlementPolicy(sp.GetService<SubscriptionWriteGate>()));
        services.TryAddSingleton<TenantLoginLimits>();
        services.TryAddSingleton<ServerRequestContextAccessor>();
        services.TryAddSingleton<ServerActorProvider>();
        services.TryAddSingleton<IActorProvider>(sp => sp.GetRequiredService<ServerActorProvider>());
        services.TryAddSingleton<ICorrectionSession>(sp => sp.GetRequiredService<ServerActorProvider>());

        // Wave-9: the subscription write-policy middleware installed by
        // UseTenantAuthentication must always be constructible. Default is
        // disabled (pass-through); a host that binds
        // Tenancy:SubscriptionEnforcementEnabled via AddSubscriptionWritePolicy
        // registers its own options afterwards and that registration wins.
        services.TryAddSingleton(_ => new SubscriptionWritePolicyOptions(enabled: false));

        services.TryAddSingleton<IPasswordHasher, PasswordHasher>();
        services.TryAddTransient<EfUserCredentialStore>();
        services.TryAddTransient<IUserCredentialStore>(sp => sp.GetRequiredService<EfUserCredentialStore>());
        services.TryAddTransient<IUserAdminStore, EfUserAdminStore>();
        services.TryAddTransient<UserAdminService>();
        services.TryAddTransient<IUserAdminOperations>(sp => sp.GetRequiredService<UserAdminService>());
        services.TryAddTransient<IAuditReader, AuditReader>();
        services.TryAddTransient<IUserAccountHistoryReader, EfUserAccountHistoryReader>();
        services.AddOfficeBindingServices();
        return services;
    }

    internal static WebApplication UseTenantAuthentication(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Source guard first: trusted-proxy forwarding + per-address rate limiting run
        // before any registry or school connection is considered.
        AuthEndpointProtection.Use(app);

        string tenantMinimumText = app.Services.GetRequiredService<IOptions<ServerOptions>>().Value.MinClientVersion;
        Version tenantMinimum = Version.Parse(tenantMinimumText);

        app.Use(async (context, next) =>
        {
            if (IsBypassedPath(context.Request.Path) ||
                DirectorLicensing.DirectorLicenseHost.IsPlatformAsset(context))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            // Advertise the enforced minimum on every remaining response,
            // including 426 refusals and the pre-session invitation routes.
            context.Response.Headers[Pencil2HttpHeaders.AppMinVersion] = tenantMinimumText;

            // Version guard (D04): missing, invalid or below-minimum clients are
            // rejected with update instructions before registry/school data is
            // read — this covers the credential routes ServerContextMiddleware
            // exempts (T20) and, since review #5, the invitation/first-setup
            // routes that bypass tenant routing (they still resolve a tenant
            // and write, so the client floor applies before any of that).
            if (!TryValidateTenantVersion(context.Request.Headers, tenantMinimum, out string versionCode, out string versionMessage))
            {
                await WriteErrorAsync(context, StatusCodes.Status426UpgradeRequired, versionCode, versionMessage, "ClientVersion")
                    .ConfigureAwait(false);
                return;
            }

            if (IsInvitationPath(context.Request.Path) ||
                DirectorLicensing.DirectorLicenseHost.IsDirectorApi(context))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            // Exactly one normalizable school code before any routing connection (T01).
            if (!TryReadSchoolCode(context.Request.Headers, out string normalized, out string schoolCode, out string schoolMessage))
            {
                await WriteErrorAsync(context, StatusCodes.Status400BadRequest, schoolCode, schoolMessage, "Validation")
                    .ConfigureAwait(false);
                return;
            }

            OfficeBindingHeaderParseResult bindingHeader = OfficeBindingRequestGuard.ParseHeader(context.Request.Headers);
            if (!bindingHeader.IsValid)
            {
                await WriteErrorAsync(context, StatusCodes.Status400BadRequest, bindingHeader.ErrorCode, bindingHeader.ErrorMessage, "Validation")
                    .ConfigureAwait(false);
                return;
            }

            TenantOperations operations = context.RequestServices.GetRequiredService<TenantOperations>();
            TenantOperationScope scope = context.RequestServices.GetRequiredService<TenantOperationScope>();

            if (await OfficeBindingRequestGuard.HandlePreSessionEnrollmentAsync(
                    context, next, normalized, operations, scope, PadCredentialTiming, WriteErrorAsync)
                    .ConfigureAwait(false))
            {
                return;
            }

            bool isCredentialPath = IsCredentialPath(context.Request.Path);
            bool isCurrentBindingPath = OfficeBindingRequestGuard.IsCurrentPath(context.Request.Path);

            if (isCredentialPath)
            {
                if (!bindingHeader.HasToken && OfficeBindingRequestGuard.IsBindingRequired(context))
                {
                    await WriteErrorAsync(
                        context,
                        StatusCodes.Status401Unauthorized,
                        OfficeBindingErrorCodes.OfficeBindingRequired,
                        OfficeBindingRequestGuard.RequiredBindingMessage,
                        "Authentication").ConfigureAwait(false);
                    return;
                }

                // Equal hashing work alone leaves the cost of opening a fresh verified
                // school source visible. Delay only credential refusals, after the
                // transaction has completed and before any headers leave the host.
                OfficeBindingRequestGuard.AttachUniformTimingFloorOn401(context);
            }
            else if (isCurrentBindingPath)
            {
                if (!bindingHeader.HasToken)
                {
                    await WriteErrorAsync(
                        context,
                        StatusCodes.Status401Unauthorized,
                        OfficeBindingErrorCodes.OfficeBindingRequired,
                        OfficeBindingRequestGuard.RequiredBindingMessage,
                        "Authentication").ConfigureAwait(false);
                    return;
                }
            }
            else
            {
                var tokens = context.Request.Headers[Pencil2HttpHeaders.SessionToken];
                if (tokens.Count != 1 || tokens[0] is not { Length: 43 } token
                    || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
                {
                    await WriteErrorAsync(context, 401, "UNAUTHENTICATED", "Invalid session.", "Authentication");
                    return;
                }
            }
            // An office stream owns a fresh operation per tick, outside the socket lifetime.
            if (context.Request.Path.StartsWithSegments(OfficeWatch.HubPath))
            {
                await next(context);
                return;
            }
            async Task<bool> RunInScope(CancellationToken ct)
            {
                TenantDestination destination = scope.RequireCurrent();
                context.SetTenantBinding(new TenantRequestBinding(destination.TenantId, normalized,
                    destination.AccessGeneration, destination.TenantKind));
                if (!await OfficeBindingRequestGuard.TryAuthorizeInTenantScopeAsync(
                        context, destination, bindingHeader, isCredentialPath, PadCredentialTiming, WriteErrorAsync)
                        .ConfigureAwait(false))
                {
                    return false;
                }

                OfficeBindingValidationResult? bindingValidation = context.GetOfficeBindingResult();
                using IDisposable? bindingScope = bindingValidation is { Status: OfficeBindingValidationStatus.Active }
                    ? OfficeBindingRequestContext.Enter(new OfficeBindingRequestContext(
                        bindingValidation.BindingId, destination.TenantId, bindingValidation.OfficeLabel))
                    : null;
                using IDisposable trialAdmissionScope = DirectorLicensing.TrialTenantAdmissionScope.EnterTenantKind(
                    destination.TenantId, destination.TenantKind);
                await next(context).ConfigureAwait(false);
                return true;
            }

            try
            {
                // Wave-8: credential attempts resolve through the fresh-source
                // credential path (login work holds its connection across
                // PBKDF2 verification; shared-pool bursts starve and time out).
                // All other paths use the shared cached destination.
                await (isCredentialPath
                    ? operations.RunForCredentialAsync(normalized, RunInScope, context.RequestAborted)
                    : operations.RunAsync(normalized, RunInScope, context.RequestAborted)).ConfigureAwait(false);
            }
            catch (TenantNotFoundException)
            {
                if (isCredentialPath)
                {
                    // Unknown school must be indistinguishable from an unknown account
                    // or a wrong password, including hashing time (T02). When an office
                    // binding header was sent, match the invalid-binding response too.
                    PadCredentialTiming(context);
                    if (bindingHeader.HasToken)
                    {
                        await WriteErrorAsync(
                            context,
                            StatusCodes.Status401Unauthorized,
                            OfficeBindingErrorCodes.OfficeBindingInvalid,
                            OfficeBindingRequestGuard.InvalidBindingMessage,
                            "Authentication").ConfigureAwait(false);
                    }
                    else
                    {
                        await WriteInvalidCredentialsAsync(context).ConfigureAwait(false);
                    }
                }
                else if (isCurrentBindingPath)
                {
                    await WriteErrorAsync(
                        context,
                        StatusCodes.Status401Unauthorized,
                        OfficeBindingErrorCodes.OfficeBindingInvalid,
                        OfficeBindingRequestGuard.InvalidBindingMessage,
                        "Authentication").ConfigureAwait(false);
                }
                else
                {
                    await WriteErrorAsync(context, StatusCodes.Status404NotFound, TenantNotFoundException.DefaultErrorCode, "Tenant was not found.", "Routing")
                        .ConfigureAwait(false);
                }
            }
            catch (TenantNotActiveException ex)
            {
                if (isCredentialPath)
                {
                    PadCredentialTiming(context);
                    if (bindingHeader.HasToken)
                    {
                        await WriteErrorAsync(
                            context,
                            StatusCodes.Status401Unauthorized,
                            OfficeBindingErrorCodes.OfficeBindingInvalid,
                            OfficeBindingRequestGuard.InvalidBindingMessage,
                            "Authentication").ConfigureAwait(false);
                    }
                    else
                    {
                        await WriteInvalidCredentialsAsync(context).ConfigureAwait(false);
                    }
                }
                else if (isCurrentBindingPath)
                {
                    await WriteErrorAsync(
                        context,
                        StatusCodes.Status401Unauthorized,
                        OfficeBindingErrorCodes.OfficeBindingInvalid,
                        OfficeBindingRequestGuard.InvalidBindingMessage,
                        "Authentication").ConfigureAwait(false);
                }
                else if (ex.Status is DirectorLicensing.DirectorEntitlementReasonCodes.AssignmentEnded
                    or DirectorLicensing.DirectorEntitlementReasonCodes.AssignmentMissing
                    or DirectorLicensing.DirectorEntitlementReasonCodes.AssignmentNotActive
                    or DirectorLicensing.DirectorEntitlementReasonCodes.AssignmentNotYetActive
                    or DirectorLicensing.DirectorEntitlementReasonCodes.AssignmentEndingWithoutCutoff
                    or DirectorLicensing.DirectorEntitlementReasonCodes.Frozen)
                {
                    await WriteErrorAsync(context, StatusCodes.Status403Forbidden, "ASSIGNMENT_ACCESS_DENIED",
                        "School access is no longer authorized.", "Authorization").ConfigureAwait(false);
                }
                else if (ex.Status is DirectorLicensing.DirectorEntitlementReasonCodes.TrialExpiredCode
                    or DirectorLicensing.DirectorEntitlementReasonCodes.TrialNotActive
                    or DirectorLicensing.DirectorEntitlementReasonCodes.TrialNotStarted
                    or DirectorLicensing.DirectorEntitlementReasonCodes.TrialMissing
                    or DirectorLicensing.DirectorEntitlementReasonCodes.TrialDirectorMismatch
                    or DirectorLicensing.DirectorEntitlementReasonCodes.TrialWorkspaceMismatch
                    or DirectorLicensing.DirectorEntitlementReasonCodes.TrialContractInvalid
                    or DirectorLicensing.DirectorEntitlementReasonCodes.TrialStatusUnknown
                    or DirectorLicensing.DirectorEntitlementReasonCodes.TrialDoesNotOpenSchool)
                {
                    await WriteErrorAsync(context, StatusCodes.Status403Forbidden, "TRIAL_ACCESS_ENDED",
                        "Trial access is no longer authorized.", "Authorization").ConfigureAwait(false);
                }
                else
                {
                    await WriteErrorAsync(context, StatusCodes.Status503ServiceUnavailable, TenantNotActiveException.DefaultErrorCode, "Tenant is not active.", "Routing")
                        .ConfigureAwait(false);
                }
            }
            catch (TenantRegistryUnavailableException)
            {
                await WriteErrorAsync(context, TenantRegistryUnavailableException.HttpStatusCode, TenantRegistryUnavailableException.DefaultErrorCode, "Tenant registry is unavailable.", "Routing")
                    .ConfigureAwait(false);
            }
            catch (TenantCredentialResolutionException)
            {
                await WriteErrorAsync(context, TenantCredentialResolutionException.HttpStatusCode, TenantCredentialResolutionException.DefaultErrorCode, "Tenant credentials are unavailable.", "Routing")
                    .ConfigureAwait(false);
            }
            catch (TenantDestinationVerificationException)
            {
                await WriteErrorAsync(context, TenantDestinationVerificationException.HttpStatusCode, TenantDestinationVerificationException.DefaultErrorCode, "Tenant destination could not be verified.", "Routing")
                    .ConfigureAwait(false);
            }
        });

        app.UseWhen(ctx => ctx.GetTenantBinding() is not null
                && !OfficeBindingRequestGuard.IsPreSessionOfficeBindingPath(ctx.Request.Path),
            branch => branch.UseMiddleware<ServerContextMiddleware>());
        // Wave-9 subscription write policy (coordinator): central gate over
        // every school write verb, bound to the same
        // Tenancy:SubscriptionEnforcementEnabled key as the router gate.
        // Disabled by default = pure pass-through, zero store queries.
        // Runs only where a tenant binding was proven above.
        app.UseWhen(ctx => ctx.GetTenantBinding() is not null,
            branch => branch.UseMiddleware<SubscriptionWritePolicyMiddleware>());
        app.MapAuthEndpoints();
        app.MapOfficeBindingEndpoints();
        return app;
    }

    private static bool IsBypassedPath(PathString path) =>
        IsHealthRoute(path)
        || path.StartsWithSegments("/monitor")
        // Wave-8: the platform panel (operator MFA session, mapped default-off)
        // must not be rejected by tenant routing; it carries its own
        // auth/limiting and is not a desktop-client surface, so the desktop
        // client-version floor deliberately does not apply to it.
        || path.StartsWithSegments("/api/v1/platform");

    /// <summary>
    /// Invitation activation and first-setup progress routes. They bypass
    /// tenant routing (no school session exists yet) but not the client
    /// version guard above: they resolve a tenant in the registry and, for
    /// first-setup progress, persist school state.
    /// </summary>
    internal static bool IsInvitationPath(PathString path) =>
        path.StartsWithSegments("/api/v1/auth/invitations");

    private static bool IsHealthRoute(PathString path) =>
        path.Equals("/healthz", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/readyz", StringComparison.OrdinalIgnoreCase);

    private static bool IsCredentialPath(PathString path) =>
        path.Equals("/api/v1/auth/login", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/v1/auth/change-password", StringComparison.OrdinalIgnoreCase);

    internal static bool TryValidateTenantVersion(
        IHeaderDictionary headers, Version minimum, out string code, out string message)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(minimum);
        string minimumText = ServerOptions.FormatMinimumClientVersion(minimum);

        List<string> versions = ReadHeaderValues(headers, Pencil2HttpHeaders.AppVersion);
        if (versions.Count != 1 || headers[Pencil2HttpHeaders.AppVersion].Count != 1
            || headers[Pencil2HttpHeaders.AppVersion].ToString().Contains(','))
        {
            code = "APP_VERSION_REQUIRED";
            message = $"Header '{Pencil2HttpHeaders.AppVersion}' is required. Update the application to version {minimumText} or newer and sign in again.";
            return false;
        }

        foreach (string raw in versions)
        {
            if (!Version.TryParse(raw, out Version? clientVersion) || clientVersion is null)
            {
                code = "APP_VERSION_INVALID";
                message = $"Header '{Pencil2HttpHeaders.AppVersion}' value '{raw}' is not a valid version. Update the application to version {minimumText} or newer and sign in again.";
                return false;
            }

            if (clientVersion < minimum)
            {
                code = "APP_VERSION_OUTDATED";
                message = $"Client version '{clientVersion}' is below the minimum supported version '{minimumText}'. Update the application and sign in again.";
                return false;
            }
        }

        code = string.Empty;
        message = string.Empty;
        return true;
    }

    private static bool TryReadSchoolCode(IHeaderDictionary headers, out string normalized, out string code, out string message)
    {
        List<string> segments = ReadHeaderValues(headers, Pencil2HttpHeaders.SchoolCode);
        normalized = string.Empty;
        if (segments.Count == 0)
        {
            code = "SCHOOL_CODE_REQUIRED";
            message = $"Header '{Pencil2HttpHeaders.SchoolCode}' is required.";
            return false;
        }

        if (segments.Count > 1 || headers[Pencil2HttpHeaders.SchoolCode].Count != 1
            || headers[Pencil2HttpHeaders.SchoolCode].ToString().Contains(','))
        {
            code = "SCHOOL_CODE_CONFLICT";
            message = $"Header '{Pencil2HttpHeaders.SchoolCode}' must be supplied exactly once.";
            return false;
        }

        try
        {
            normalized = LoginCode.Normalize(segments[0]);
        }
        catch (ArgumentException)
        {
            code = "SCHOOL_CODE_INVALID";
            message = $"Header '{Pencil2HttpHeaders.SchoolCode}' value is not a valid school code.";
            return false;
        }

        code = string.Empty;
        message = string.Empty;
        return true;
    }

    private static void PadCredentialTiming(HttpContext context)
    {
        context.RequestServices.GetService<IPasswordHasher>()
            ?.Verify("tenant-timing-pad", DummyPasswordHash);
    }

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

    private static Task WriteInvalidCredentialsAsync(HttpContext context) =>
        WriteErrorAsync(context, StatusCodes.Status401Unauthorized, "INVALID_CREDENTIALS", InvalidCredentialsMessage, "Authentication");

    private static async Task WriteErrorAsync(HttpContext context, int statusCode, string code, string message, string failureKind)
    {
        context.Response.StatusCode = statusCode;
        ApiErrorResponse error = new(code, message, failureKind, context.TraceIdentifier);
        await context.Response
            .WriteAsJsonAsync(error, cancellationToken: context.RequestAborted)
            .ConfigureAwait(false);
    }
}

/// <summary>
/// Raises the bound <see cref="ServerOptions.MinClientVersion"/> to the
/// effective tenant minimum after all configure/bind actions, whatever order
/// a host registered them in. A post-configure runs after every
/// <see cref="IConfigureOptions{T}"/> for the options type, so binding the
/// <c>Server</c> section afterwards cannot undo the floor or a higher
/// configured minimum.
/// </summary>
internal sealed class TenantMinimumClientVersionPostConfigure(IConfiguration? configuration = null)
    : IPostConfigureOptions<ServerOptions>
{
    public void PostConfigure(string? name, ServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string? compositionMinimum = null;
        if (configuration is not null)
        {
            if (ProductionMultiSchoolComposition.IsEnabled(configuration))
            {
                compositionMinimum = configuration[ProductionMultiSchoolOptions.SectionName + ":MinClientVersion"];
            }
            else if (CandidateMultiSchoolComposition.IsEnabled(configuration))
            {
                compositionMinimum = configuration[CandidateMultiSchoolOptions.SectionName + ":MinClientVersion"];
            }
        }
        options.MinClientVersion = ServerOptions.FormatMinimumClientVersion(
            ServerOptions.ResolveTenantMinimumClientVersion(
                configuration?[ServerOptions.SectionName + ":MinClientVersion"], options.MinClientVersion, compositionMinimum));
    }
}

/// <summary>
/// Server-side adapter for the Infrastructure calendar seam (review #9):
/// persisting an expired-reopen settlement is a school-database write, so it
/// is allowed exactly when the subscription write gate would allow this
/// tenant a write. Gate off (or no gate registered) allows, preserving
/// today's settlement; a denied gate (read-only/expired/unknown contract)
/// returns false and the calendar computes the settled snapshot in memory
/// instead of writing. The tenant binding already proved the tenant
/// operationally Active for this request, so Active is passed here.
/// </summary>
internal sealed class SubscriptionCalendarSettlementPolicy(SubscriptionWriteGate? gate) : ITenantCalendarSettlementPolicy
{
    public async Task<bool> MayPersistExpiredYearSettlementAsync(Guid tenantId, CancellationToken ct)
    {
        if (gate is null)
        {
            return true;
        }

        try
        {
            await gate.RequireAllowedAsync(tenantId, TenantOperationalState.Active, isWrite: true, ct)
                .ConfigureAwait(false);
            return true;
        }
        catch (SubscriptionWriteDeniedException)
        {
            return false;
        }
    }
}
