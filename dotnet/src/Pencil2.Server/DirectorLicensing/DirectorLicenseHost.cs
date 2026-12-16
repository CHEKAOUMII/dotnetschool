using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Pencil2.Server.Tenancy.Subscriptions;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Explicitly tagged endpoints only. The legacy school pipeline remains the default.</summary>
internal sealed class DirectorLicenseHost
{
    private sealed class ApiMarker;
    private sealed class PlatformAsset;

    private readonly IReadOnlyList<IDirectorModule> _modules;

    private DirectorLicenseHost(IReadOnlyList<IDirectorModule> modules)
    {
        _modules = modules;
    }

    internal static DirectorLicenseHost? Configure(IServiceCollection services, IConfiguration config)
    {
        if (!config.GetValue<bool>("DirectorLicensing:Enabled"))
        {
            return null;
        }

        if (!config.GetValue<bool>("Tenancy:SubscriptionEnforcementEnabled"))
        {
            throw new InvalidOperationException("Director licensing requires subscription enforcement.");
        }

        RegisterConnection("PENCIL2_IDENTITY_CS");
        RegisterConnection("PENCIL2_OWNER_CS");
        RegisterConnection("PENCIL2_ENTITLEMENT_READER_CS");
        RegisterConnection("PENCIL2_REPORTS_CS");
        services.AddSingleton(sp => new DirectorDatabase(
            sp.GetRequiredKeyedService<NpgsqlDataSource>("PENCIL2_IDENTITY_CS"),
            sp.GetRequiredKeyedService<NpgsqlDataSource>("PENCIL2_OWNER_CS"),
            sp.GetRequiredKeyedService<NpgsqlDataSource>("PENCIL2_ENTITLEMENT_READER_CS"),
            sp.GetRequiredKeyedService<NpgsqlDataSource>("PENCIL2_REPORTS_CS")));
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<DirectorTrialSessions>();
        services.AddSingleton<ITrialDatasetLocationResolver, DirectorTrialDatasetResolver>();

        DirectorDeliveryRegistration.Register(services, config);
        IDirectorModule[] modules =
        [
            new DirectorIdentityModule(), new OwnerAuthDirectorModule(),
            new SchoolRequestModule(), new DirectorProvisioningModule(),
            new DirectorEntitlementModule(), new SubscriptionRequestsModule(),
            new SchoolSessionsModule(), new TrialAllocationModule(), new TrialMergeModule(),
            new DirectorTransferModule(), new DirectorArchivesModule(), new DirectorMergeApprovalModule(),
            new BeneficiariesDirectorModule(), new DirectorNotificationsModule(),
        ];
        foreach (var module in modules)
        {
            module.Register(services, config);
        }

        if (!services.Any(s => s.ServiceType == typeof(IDirectorSessions)) ||
            !services.Any(s => s.ServiceType == typeof(IOwnerSessions)))
        {
            throw new InvalidOperationException("Director and owner authentication must both be configured.");
        }

        return new DirectorLicenseHost(modules);

        void RegisterConnection(string setting)
        {
            string? value = config[setting];
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidOperationException($"Missing required database setting {setting}.");
            }

            services.AddKeyedSingleton<NpgsqlDataSource>(setting, (_, _) => NpgsqlDataSource.Create(value));
        }
    }

    internal static bool IsDirectorApi(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<ApiMarker>() is not null &&
        (context.Request.Path.StartsWithSegments("/api/v1/director") ||
            context.Request.Path.Equals("/api/v1/capabilities", StringComparison.OrdinalIgnoreCase));

    internal static bool IsPlatformAsset(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<PlatformAsset>() is not null;

    internal void Map(WebApplication app)
    {
        var api = app.MapGroup(string.Empty)
            .WithMetadata(new ApiMarker())
            .AddEndpointFilter(AuthorizeAsync);
        bool trialSchoolSessions = app.Configuration.GetValue<bool>("DirectorLicensing:TrialSchoolSessionsEnabled");
        api.MapGet("/api/v1/capabilities", () => Results.Ok(new { directorLicensing = true, trialSchoolSessions }));
        foreach (var module in _modules)
        {
            module.Map(api);
        }

        var resources = typeof(DirectorLicenseHost).Assembly;
        foreach (string resource in resources.GetManifestResourceNames())
        {
            const string prefix = "Pencil2.Server.DirectorLicensing.Web.";
            if (!resource.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            string name = resource[prefix.Length..];
            string? mime = Path.GetExtension(name) switch
            {
                ".css" => "text/css",
                ".js" => "text/javascript",
                ".html" => "text/html",
                _ => null
            };
            if (mime is null)
            {
                continue;
            }

            IResult Respond(HttpContext http)
            {
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers.XContentTypeOptions = "nosniff";
                http.Response.Headers.ContentSecurityPolicy =
                    "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; object-src 'none'; form-action 'self'";
                return Results.Stream(resources.GetManifestResourceStream(resource)!, mime + "; charset=utf-8");
            }

            app.MapGet("/platform/" + name, Respond).WithMetadata(new PlatformAsset());
            if (name == "index.html")
            {
                foreach (string path in new[] { "/platform", "/platform/subscription-requests", "/platform/school-requests",
                             "/platform/transfers", "/platform/trial-reviews", "/platform/merge-approvals" })
                {
                    app.MapGet(path, Respond).WithMetadata(new PlatformAsset());
                }
            }
            else if (name == "beneficiaries.html")
            {
                app.MapGet("/platform/beneficiaries", Respond).WithMetadata(new PlatformAsset());
            }
        }
    }

    private static async ValueTask<object?> AuthorizeAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var http = invocation.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        string? route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText?.TrimEnd('/');
        if (route == "/api/v1/capabilities" || (HttpMethods.IsPost(http.Request.Method) && route is
            "/api/v1/director/accounts" or "/api/v1/director/login" or "/api/v1/director/verify" or
            "/api/v1/director/recovery/start" or "/api/v1/director/recovery/complete" or
            "/api/v1/director/recovery/manual" or "/api/v1/platform/owner/login" or
            "/api/v1/platform/owner/recovery/start" or "/api/v1/platform/owner/recovery/complete"))
        {
            return await next(invocation).ConfigureAwait(false);
        }

        Guid? actor;
        if (http.Request.Path.StartsWithSegments("/api/v1/director"))
        {
            var sessions = http.RequestServices.GetRequiredService<IDirectorSessions>();
            actor = await sessions.AuthenticateAsync(http, http.RequestAborted).ConfigureAwait(false);
        }
        else if (http.Request.Path.StartsWithSegments("/api/v1/platform"))
        {
            if (http.Request.Headers.ContainsKey(PlatformPanelOptions.SessionHeaderName))
            {
                actor = ResolveSummaryReader(http, route);
            }
            else
            {
                var sessions = http.RequestServices.GetRequiredService<IOwnerSessions>();
                actor = await sessions.AuthenticateAsync(http, http.RequestAborted).ConfigureAwait(false);
            }
        }
        else
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (!actor.HasValue || actor == Guid.Empty)
        {
            return Results.Unauthorized();
        }

        http.Items[typeof(DirectorActor)] = actor.Value;
        if (route is "/api/v1/director/trial-workspaces/{id:guid}/open" or "/api/v1/director/assignments/{id:guid}/trial"
            && !http.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("DirectorLicensing:TrialSchoolSessionsEnabled"))
        {
            return DirectorTrialSessions.Unavailable();
        }

        return await next(invocation).ConfigureAwait(false);
    }

    // This credential is meaningful only on the aggregate endpoint. A mixed
    // owner/operator request must never fall through to a more privileged path.
    internal static Guid? ResolveSummaryReader(HttpContext http, string? route)
    {
        if (!HttpMethods.IsGet(http.Request.Method)
            || route != "/api/v1/platform/beneficiaries/summary"
            || http.Request.Cookies.ContainsKey(DirectorActor.OwnerCookie)
            || !http.Request.Headers.TryGetValue(PlatformPanelOptions.SessionHeaderName, out var tokens)
            || tokens.Count != 1)
        {
            return null;
        }

        var mfa = http.RequestServices.GetService<PlatformOperatorMfaService>();
        if (mfa is null || !mfa.TryGetOperatorId(tokens[0], out Guid id) || id == Guid.Empty
            || mfa.IsOperatorFactorRevoked(id))
        {
            return null;
        }

        IConfiguration? configuration = http.RequestServices.GetService<IConfiguration>();
        return configuration?.GetSection("DirectorLicensing:SummaryReaders").GetChildren()
            .Any(entry => Guid.TryParse(entry.Value, out Guid allowed) && allowed == id) == true ? id : null;
    }
}
