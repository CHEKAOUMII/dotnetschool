using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pencil2.Server.Monitoring;

public static class MonitoringHistoryExtensions
{
    /// <summary>
    /// Registers the history reader singleton and the background sampler.
    /// Registration alone changes nothing at runtime: sampling and reads stay
    /// inactive until <c>Monitoring:HistoryEnabled</c> is true and
    /// <c>Monitoring:HistoryConnectionString</c> points at the dedicated store.
    /// </summary>
    public static IServiceCollection AddMonitoringHistory(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<MonitoringHistoryOptions>(sp =>
            MonitoringHistoryOptions.FromConfiguration(sp.GetRequiredService<IConfiguration>()));
        services.TryAddSingleton<IMonitoringHistoryStore>(sp =>
            new PostgreSqlMonitoringHistoryStore(sp.GetRequiredService<MonitoringHistoryOptions>().ConnectionString));
        services.TryAddSingleton<MonitoringHistoryReader>();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IHostedService, MonitoringHistoryWorker>());
        return services;
    }
}
