using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pencil2.Server.Monitoring;

public static class MonitoringAuthExtensions
{
    private const string CookieName = "__Host-Pencil2-Monitor";

    public static IServiceCollection AddMonitoringAuth(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<MonitoringAuthState>();
        return services;
    }

    public static RouteGroupBuilder MapMonitoringAuth(this WebApplication app)
    {
        var routes = app.MapGroup("/monitor");
        routes.MapPost("/login", Login).WithMetadata(new RequestSizeLimitAttribute(4096));
        routes.MapPost("/logout", Logout);

        return app.MapGroup("/monitor").AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var auth = http.RequestServices.GetRequiredService<MonitoringAuthState>();
            if (!http.Request.IsHttps || !auth.IsAuthorized(http.Request.Cookies[CookieName]))
            {
                // Only a human opening the dashboard itself is sent to the login
                // page. Data requests (snapshot, history, assets, ...) keep the
                // plain 401 so fetch-based callers never follow a redirect.
                if (http.Request.IsHttps && IsDashboardNavigation(http.Request))
                {
                    return Results.Redirect("/monitor/login");
                }

                return Results.Unauthorized();
            }

            return await next(context);
        });
    }

    private static bool IsDashboardNavigation(HttpRequest request)
    {
        if (!HttpMethods.IsGet(request.Method))
        {
            return false;
        }

        string? path = request.Path.Value;
        if (!string.Equals(path, "/monitor", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(path, "/monitor/", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string fetchMode = request.Headers["Sec-Fetch-Mode"].ToString();
        if (fetchMode.Length != 0 && !string.Equals(fetchMode, "navigate", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string fetchDest = request.Headers["Sec-Fetch-Dest"].ToString();
        if (string.Equals(fetchDest, "document", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (string? accept in request.Headers.Accept)
        {
            if (accept?.Contains("text/html", StringComparison.OrdinalIgnoreCase) == true)
            {
                return true;
            }
        }

        return false;
    }

    private static IResult Login(HttpContext http, MonitoringAuthState auth, LoginRequest request)
    {
        if (!IsSameOriginHttps(http.Request))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var result = auth.Login(request.Username, request.Password, request.Code);
        if (result.RetryAfterSeconds is int seconds)
        {
            http.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        }

        if (result.Token is null)
        {
            return Results.Unauthorized();
        }

        var options = CreateCookieOptions();
        options.MaxAge = MonitoringAuthState.SessionLifetime;
        http.Response.Cookies.Append(CookieName, result.Token, options);
        return Results.NoContent();
    }

    private static IResult Logout(HttpContext http, MonitoringAuthState auth)
    {
        if (!IsSameOriginHttps(http.Request))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        auth.Revoke(http.Request.Cookies[CookieName]);
        http.Response.Cookies.Delete(CookieName, CreateCookieOptions());
        return Results.NoContent();
    }

    private static bool IsSameOriginHttps(HttpRequest request)
    {
        if (!request.IsHttps)
        {
            return false;
        }

        var fetchSite = request.Headers["Sec-Fetch-Site"];
        if (fetchSite.Count != 0 && fetchSite != "same-origin" && fetchSite != "none")
        {
            return false;
        }

        var origin = request.Headers.Origin;
        return origin.Count == 0 ||
            (origin.Count == 1 && string.Equals(origin[0], $"https://{request.Host.ToUriComponent()}",
                StringComparison.OrdinalIgnoreCase));
    }

    private static CookieOptions CreateCookieOptions() => new()
    {
        Path = "/",
        Secure = true,
        HttpOnly = true,
        SameSite = SameSiteMode.Strict
    };

    private sealed record LoginRequest(string? Username, string? Password, string? Code);
}
