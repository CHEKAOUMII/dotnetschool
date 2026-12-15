using Microsoft.AspNetCore.SignalR;

namespace Pencil2.Server.Monitoring;

internal sealed class MonitoringOfficeFilter(MonitoringPerformance performance) : IHubFilter
{
    private static readonly object Counted = new();

    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        await next(context).ConfigureAwait(false);
        if (context.Context.Items.TryAdd(Counted, true))
        {
            performance.OfficeConnected();
        }
    }

    public Task OnDisconnectedAsync(HubLifetimeContext context, Exception? exception,
        Func<HubLifetimeContext, Exception?, Task> next)
    {
        if (context.Context.Items.Remove(Counted))
        {
            performance.OfficeDisconnected();
        }
        return next(context, exception);
    }
}
