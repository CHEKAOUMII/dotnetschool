using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Pencil2.Contracts;

namespace Pencil2.App.Shell;

internal enum PilotConnectionStatus
{
    Checking,
    Connected,
    Unavailable,
}

internal static class PilotConnectionMonitor
{
    internal static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan ProbeInterval = TimeSpan.FromMinutes(1);

    internal static async Task RunAsync(
        HttpClient client,
        TimeProvider clock,
        Action<PilotConnectionStatus> publish,
        CancellationToken lifetime)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                PilotConnectionStatus status = await CheckAsync(client, clock, lifetime).ConfigureAwait(true);
                lifetime.ThrowIfCancellationRequested();
                publish(status);
                await Task.Delay(ProbeInterval, clock, lifetime).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            // The shell closed while a probe or retry delay was pending.
        }
    }

    private static async Task<PilotConnectionStatus> CheckAsync(
        HttpClient client, TimeProvider clock, CancellationToken lifetime)
    {
        using CancellationTokenSource timeout = new(ProbeTimeout, clock);
        using CancellationTokenSource probe = CancellationTokenSource.CreateLinkedTokenSource(lifetime, timeout.Token);
        using HttpRequestMessage request = new(HttpMethod.Get, "/readyz");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };

        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, probe.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                byte[] payload = await response.Content.ReadAsByteArrayAsync(probe.Token).ConfigureAwait(false);
                var readiness = JsonSerializer.Deserialize<HealthStatusResponse>(payload, JsonSerializerOptions.Web);
                probe.Token.ThrowIfCancellationRequested();
                if (readiness?.Status == "ok")
                {
                    return PilotConnectionStatus.Connected;
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            lifetime.ThrowIfCancellationRequested();
        }

        return PilotConnectionStatus.Unavailable;
    }
}
