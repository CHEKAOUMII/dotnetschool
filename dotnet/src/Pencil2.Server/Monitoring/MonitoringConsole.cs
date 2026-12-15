using System.Text.Json;
using Microsoft.Extensions.Options;
using Pencil2.Server.Security;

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
                    + "connect-src 'self'; font-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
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
        app.MapGet("/monitor/regular.ttf", () => Asset("regular.ttf", "font/ttf"));
        app.MapGet("/monitor/semibold.ttf", () => Asset("semibold.ttf", "font/ttf"));
        app.MapGet("/monitor/OFL.txt", () => Asset("OFL.txt", "text/plain"));

        RouteGroupBuilder console = app.MapMonitoringAuth();
        console.MapGet("/", () => Asset("dashboard.html", "text/html"));
        console.MapGet("/dashboard.js", () => Asset("dashboard.js", "text/javascript"));
        console.MapGet("/pulse-shell.css", () => Asset("pulse-shell.css", "text/css"));
        console.MapGet("/pulse-resources.css", () => Asset("pulse-resources.css", "text/css"));
        console.MapGet("/pulse-activity.css", () => Asset("pulse-activity.css", "text/css"));
        console.MapGet("/pulse-recovery.css", () => Asset("pulse-recovery.css", "text/css"));
        console.MapGet("/pulse-history.css", () => Asset("pulse-history.css", "text/css"));
        console.MapGet("/pulse-resources.js", () => Asset("pulse-resources.js", "text/javascript"));
        console.MapGet("/pulse-activity.js", () => Asset("pulse-activity.js", "text/javascript"));
        console.MapGet("/pulse-recovery.js", () => Asset("pulse-recovery.js", "text/javascript"));
        console.MapGet("/pulse-history.js", () => Asset("pulse-history.js", "text/javascript"));
        console.MapGet("/snapshot", async (MonitoringMetrics metrics, CancellationToken ct) =>
            Results.Json(await metrics.ReadAsync(ct).ConfigureAwait(false), JsonSerializerOptions.Web));
        console.MapGet("/details", async (MonitoringDetailsReader details, CancellationToken ct) =>
            Results.Json(await details.ReadAsync(ct).ConfigureAwait(false), JsonSerializerOptions.Web));
        console.MapGet("/insights", async (QueryInsightsReader queryReader, LockInsightsReader lockReader,
            PlanInsightsReader planReader, RequestDbMetrics metrics, CancellationToken ct) =>
        {
            var query = queryReader.ReadAsync(ct);
            var activity = lockReader.ReadAsync(ct);
            var plans = planReader.ReadAsync(ct);
            await Task.WhenAll(query, activity, plans).ConfigureAwait(false);
            var usage = await query.ConfigureAwait(false);
            var waits = await activity.ConfigureAwait(false);
            return Results.Json(new
            {
                usage.Queries, usage.Tables, waits.Locks, waits.Transactions,
                Apm = metrics.Read(), Plans = await plans.ConfigureAwait(false)
            }, JsonSerializerOptions.Web);
        });
        console.MapGet("/performance", (MonitoringPerformance performance) =>
            Results.Json(performance.Read(), JsonSerializerOptions.Web));
        console.MapGet("/offices", (OfficeMetrics offices) =>
            Results.Json(offices.Read(), JsonSerializerOptions.Web));
        console.MapGet("/jobs", (MonitoringJobsReader jobs) =>
            Results.Json(jobs.Read(), JsonSerializerOptions.Web));
        console.MapGet("/recovery", async (IConfiguration config, TimeProvider clock, CancellationToken ct) =>
        {
            MonitoringRecoverySummary summary = await MonitoringRecoveryReader.ReadAsync(
                config, clock.GetUtcNow(), ct).ConfigureAwait(false);
            return Results.Json(summary, JsonSerializerOptions.Web);
        });
        console.MapGet("/releases", async (MonitoringMetrics metrics, IOptions<ServerOptions> serverOptions,
            IConfiguration config, TimeProvider clock, CancellationToken ct) =>
        {
            MonitoringReleasesSummary summary = await MonitoringReleasesReader.ReadAsync(
                config["Monitoring:EvidenceDirectory"], serverOptions.Value.MinClientVersion,
                metrics.StartedAtUtc, clock.GetUtcNow(), ct).ConfigureAwait(false);
            return Results.Json(summary, JsonSerializerOptions.Web);
        });
        console.MapGet("/incidents", async (IConfiguration config, TimeProvider clock, CancellationToken ct) =>
        {
            var summary = await IncidentSummaryReader.ReadAsync(
                config["Monitoring:EvidenceDirectory"], clock.GetUtcNow(), ct).ConfigureAwait(false);
            return summary is null ? Results.Content("null", "application/json") :
                Results.Json(summary, JsonSerializerOptions.Web);
        });
        console.MapGet("/history", async (MonitoringHistoryReader history, MonitoringHistoryOptions options,
            int? minutes, CancellationToken ct) =>
        {
            if (minutes is < 1 or > 43_200)
            {
                return Results.BadRequest();
            }

            MonitoringHistoryReadResult result = await history.ReadAsync(minutes ?? 60, ct).ConfigureAwait(false);
            return Results.Json(new
            {
                result.History.Points,
                result.History.Events,
                result.State,
                result.ErrorType,
                sampleIntervalSeconds = options.SampleInterval.TotalSeconds,
                options.MaxPoints
            }, JsonSerializerOptions.Web);
        });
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
        return stream is null ? Results.NotFound() : Results.Stream(stream,
            contentType.StartsWith("text/", StringComparison.Ordinal) ? contentType + "; charset=utf-8" : contentType);
    }
}
