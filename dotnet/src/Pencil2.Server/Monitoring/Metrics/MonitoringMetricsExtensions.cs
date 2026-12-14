using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pencil2.Server.Monitoring;

public static class MonitoringMetricsExtensions
{
    public static IServiceCollection AddMonitoringMetrics(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<MonitoringMetrics>();
        services.TryAddSingleton<MonitoringDetailsReader>();
        services.TryAddSingleton<QueryInsightsReader>();
        services.TryAddSingleton<LockInsightsReader>();
        services.TryAddSingleton<PlanInsightsReader>();
        services.TryAddSingleton<RequestDbMetrics>();
        services.TryAddSingleton<MonitoringPerformance>();
        services.TryAddSingleton<OfficeMetrics>();
        services.TryAddSingleton<BackgroundJobMetrics>();
        services.TryAddSingleton<MonitoringJobsReader>();
        services.AddMonitoringHistory();
        return services;
    }

    // Register before the exception handler so the callback sees the final response status.
    public static IApplicationBuilder UseMonitoringMetrics(this IApplicationBuilder app)
    {
        MonitoringMetrics metrics = app.ApplicationServices.GetRequiredService<MonitoringMetrics>();
        MonitoringPerformance performance = app.ApplicationServices.GetRequiredService<MonitoringPerformance>();
        var database = app.ApplicationServices.GetRequiredService<RequestDbMetrics>();
        app.Use(database.ObserveAsync);
        return app.Use((context, next) =>
        {
            if (!context.Response.HasStarted)
            {
                context.Response.OnStarting(static state =>
                {
                    var (response, measurements) = ((HttpResponse, MonitoringMetrics))state;
                    if (response.StatusCode is >= 500 and <= 599)
                    {
                        measurements.CountServerError();
                    }

                    return Task.CompletedTask;
                }, (context.Response, metrics));
            }

            return performance.ObserveAsync(context, next);
        });
    }
}
