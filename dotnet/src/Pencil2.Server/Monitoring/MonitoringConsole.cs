using System.Text.Json;

namespace Pencil2.Server.Monitoring;

internal static class MonitoringConsole
{
    public static void MapMonitoringConsole(this WebApplication app)
    {
        app.UseWhen(context => context.Request.Path.StartsWithSegments("/monitor"), branch =>
            branch.Use(async (context, next) =>
            {
                IHeaderDictionary headers = context.Response.Headers;
                headers.CacheControl = "no-store";
                headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; "
                    + "connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";
                if (!context.Request.IsHttps)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    if (HttpMethods.IsGet(context.Request.Method)
                        && context.Request.Path.Equals("/monitor/login", StringComparison.OrdinalIgnoreCase))
                    {
                        context.Response.ContentType = "text/plain; charset=utf-8";
                        await context.Response.WriteAsync(
                            "تعذّر التحقق من أمان الاتصال. افتح الصفحة عبر HTTPS. إذا استمر الخطأ، راجع إعدادات الاتصال الآمن على الخادم.",
                            context.RequestAborted).ConfigureAwait(false);
                    }

                    return;
                }

                await next(context).ConfigureAwait(false);
            }));

        // Explicit allowlist. No static-file middleware or public copy of the dashboard.
        app.MapGet("/monitor/login", () => Asset("login.html", "text/html"));
        app.MapGet("/monitor/login.js", () => Asset("login.js", "text/javascript"));
        app.MapGet("/monitor/styles.css", () => Asset("styles.css", "text/css"));

        RouteGroupBuilder console = app.MapMonitoringAuth();
        console.MapGet("/", () => Asset("dashboard.html", "text/html"));
        console.MapGet("/dashboard.js", () => Asset("dashboard.js", "text/javascript"));
        console.MapGet("/snapshot", async (MonitoringMetrics metrics, CancellationToken ct) =>
            Results.Json(await metrics.ReadAsync(ct).ConfigureAwait(false), JsonSerializerOptions.Web));
        console.MapGet("/export", async (MonitoringMetrics metrics, CancellationToken ct) =>
        {
            MonitoringSnapshot snapshot = await metrics.ReadAsync(ct).ConfigureAwait(false);
            return Results.File(JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonSerializerOptions.Web),
                "application/json", "nibras-monitor.json");
        });
    }

    private static IResult Asset(string name, string contentType)
    {
        Stream? stream = typeof(MonitoringConsole).Assembly.GetManifestResourceStream(
            $"Pencil2.Server.Monitoring.Web.{name}");
        return stream is null ? Results.NotFound() : Results.Stream(stream, contentType + "; charset=utf-8");
    }
}
