using Microsoft.Extensions.DependencyInjection.Extensions;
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
        services.Configure<ServerOptions>(options => options.MinClientVersion = Pencil2HttpHeaders.SyntheticTenantVersion);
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
        return services;
    }

    internal static WebApplication UseTenantAuthentication(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // Source guard first: trusted-proxy forwarding + per-address rate limiting run
        // before any registry or school connection is considered.
        AuthEndpointProtection.Use(app);

        app.Use(async (context, next) =>
        {
            if (IsBypassedPath(context.Request.Path))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            // Version guard (D04): missing, invalid or pre-0.3.0 clients are rejected
            // with update instructions before registry/school data is read — this
            // covers the credential routes ServerContextMiddleware exempts (T20).
            if (!TryValidateTenantVersion(context.Request.Headers, out string versionCode, out string versionMessage))
            {
                await WriteErrorAsync(context, StatusCodes.Status426UpgradeRequired, versionCode, versionMessage, "ClientVersion")
                    .ConfigureAwait(false);
                return;
            }

            // Exactly one normalizable school code before any routing connection (T01).
            if (!TryReadSchoolCode(context.Request.Headers, out string normalized, out string schoolCode, out string schoolMessage))
            {
                await WriteErrorAsync(context, StatusCodes.Status400BadRequest, schoolCode, schoolMessage, "Validation")
                    .ConfigureAwait(false);
                return;
            }

            if (IsCredentialPath(context.Request.Path))
            {
                // Equal hashing work alone leaves the cost of opening a fresh verified
                // school source visible. Delay only credential refusals, after the
                // transaction has completed and before any headers leave the host.
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                context.Response.OnStarting(() =>
                {
                    if (context.Response.StatusCode != StatusCodes.Status401Unauthorized)
                    {
                        return Task.CompletedTask;
                    }
                    var remaining = TimeSpan.FromMilliseconds(400)
                        - System.Diagnostics.Stopwatch.GetElapsedTime(started);
                    return remaining > TimeSpan.Zero
                        ? Task.Delay(remaining, context.RequestAborted)
                        : Task.CompletedTask;
                });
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
            TenantOperations operations = context.RequestServices.GetRequiredService<TenantOperations>();
            TenantOperationScope scope = context.RequestServices.GetRequiredService<TenantOperationScope>();
            async Task<bool> RunInScope(CancellationToken ct)
            {
                TenantDestination destination = scope.RequireCurrent();
                context.SetTenantBinding(new TenantRequestBinding(destination.TenantId, normalized,
                    destination.AccessGeneration, destination.TenantKind));
                await next(context).ConfigureAwait(false);
                return true;
            }

            try
            {
                // Wave-8: credential attempts resolve through the fresh-source
                // credential path (login work holds its connection across
                // PBKDF2 verification; shared-pool bursts starve and time out).
                // All other paths use the shared cached destination.
                await (IsCredentialPath(context.Request.Path)
                    ? operations.RunForCredentialAsync(normalized, RunInScope, context.RequestAborted)
                    : operations.RunAsync(normalized, RunInScope, context.RequestAborted)).ConfigureAwait(false);
            }
            catch (TenantNotFoundException)
            {
                if (IsCredentialPath(context.Request.Path))
                {
                    // Unknown school must be indistinguishable from an unknown account
                    // or a wrong password, including hashing time (T02).
                    PadCredentialTiming(context);
                    await WriteInvalidCredentialsAsync(context).ConfigureAwait(false);
                }
                else
                {
                    await WriteErrorAsync(context, StatusCodes.Status404NotFound, TenantNotFoundException.DefaultErrorCode, "Tenant was not found.", "Routing")
                        .ConfigureAwait(false);
                }
            }
            catch (TenantNotActiveException)
            {
                if (IsCredentialPath(context.Request.Path))
                {
                    PadCredentialTiming(context);
                    await WriteInvalidCredentialsAsync(context).ConfigureAwait(false);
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

        app.UseWhen(ctx => ctx.GetTenantBinding() is not null,
            branch => branch.UseMiddleware<ServerContextMiddleware>());
        // Wave-9 subscription write policy (coordinator): central gate over
        // every school write verb, bound to the same
        // Tenancy:SubscriptionEnforcementEnabled key as the router gate.
        // Disabled by default = pure pass-through, zero store queries.
        // Runs only where a tenant binding was proven above.
        app.UseWhen(ctx => ctx.GetTenantBinding() is not null,
            branch => branch.UseMiddleware<SubscriptionWritePolicyMiddleware>());
        app.MapAuthEndpoints();
        return app;
    }

    private static bool IsBypassedPath(PathString path) =>
        IsHealthRoute(path)
        || path.StartsWithSegments("/monitor")
        // Wave-8: the platform panel (operator MFA session, mapped default-off)
        // and invitation activation (no school session by design) must not be
        // rejected by tenant routing; each carries its own auth/limiting.
        || path.StartsWithSegments("/api/v1/platform")
        || path.StartsWithSegments("/api/v1/auth/invitations");

    private static bool IsHealthRoute(PathString path) =>
        path.Equals("/healthz", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/readyz", StringComparison.OrdinalIgnoreCase);

    private static bool IsCredentialPath(PathString path) =>
        path.Equals("/api/v1/auth/login", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/v1/auth/change-password", StringComparison.OrdinalIgnoreCase);

    private static bool TryValidateTenantVersion(IHeaderDictionary headers, out string code, out string message)
    {
        List<string> versions = ReadHeaderValues(headers, Pencil2HttpHeaders.AppVersion);
        if (versions.Count != 1 || headers[Pencil2HttpHeaders.AppVersion].Count != 1
            || headers[Pencil2HttpHeaders.AppVersion].ToString().Contains(','))
        {
            code = "APP_VERSION_REQUIRED";
            message = $"Header '{Pencil2HttpHeaders.AppVersion}' is required. Update the application to version {Pencil2HttpHeaders.SyntheticTenantVersion} or newer and sign in again.";
            return false;
        }

        Version minimum = Version.Parse(Pencil2HttpHeaders.SyntheticTenantVersion);
        foreach (string raw in versions)
        {
            if (!Version.TryParse(raw, out Version? clientVersion))
            {
                code = "APP_VERSION_INVALID";
                message = $"Header '{Pencil2HttpHeaders.AppVersion}' value '{raw}' is not a valid version. Update the application to version {Pencil2HttpHeaders.SyntheticTenantVersion} or newer and sign in again.";
                return false;
            }

            if (clientVersion < minimum)
            {
                code = "APP_VERSION_OUTDATED";
                message = $"Client version '{clientVersion}' is below the minimum supported version '{Pencil2HttpHeaders.SyntheticTenantVersion}'. Update the application and sign in again.";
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
