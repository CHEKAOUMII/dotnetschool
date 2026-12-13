using System.Net;
using System.Net.Http;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Shell;
using Xunit;

namespace Pencil2.App.Tests.Shell;

public sealed class PilotConnectionMonitorTests
{
    [Theory]
    [InlineData(HttpStatusCode.OK, "{\"status\":\"ok\"}", true)]
    [InlineData(HttpStatusCode.OK, "{\"status\":\"unavailable\"}", false)]
    [InlineData(HttpStatusCode.OK, "<html>Proxy page</html>", false)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "{\"status\":\"ok\"}", false)]
    [InlineData(HttpStatusCode.Redirect, "{\"status\":\"ok\"}", false)]
    public async Task OnlyReadyResponseReportsConnected(HttpStatusCode status, string body, bool connected)
    {
        using CancellationTokenSource lifetime = new();
        var statuses = new List<PilotConnectionStatus>();
        using HttpClient client = NewClient((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(new Uri("https://school.example/readyz"), request.RequestUri);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.Null(request.Content);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        });

        await PilotConnectionMonitor.RunAsync(client, new FakeTimeProvider(), state =>
        {
            statuses.Add(state);
            lifetime.Cancel();
        }, lifetime.Token);

        Assert.Equal([connected ? PilotConnectionStatus.Connected : PilotConnectionStatus.Unavailable], statuses);
    }

    [Fact]
    public async Task TransportFailureRecoversOnTheNextScheduledProbe()
    {
        using CancellationTokenSource lifetime = new();
        FakeTimeProvider clock = new();
        int calls = 0;
        using HttpClient client = NewClient((_, _) => ++calls == 1
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException())
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"status\":\"ok\"}"),
            }));
        var statuses = new List<PilotConnectionStatus>();

        Task monitor = PilotConnectionMonitor.RunAsync(client, clock, state =>
        {
            statuses.Add(state);
            if (state == PilotConnectionStatus.Connected)
            {
                lifetime.Cancel();
            }
        }, lifetime.Token);

        Assert.Equal([PilotConnectionStatus.Unavailable], statuses);
        clock.Advance(PilotConnectionMonitor.ProbeInterval - TimeSpan.FromSeconds(1));
        Assert.Equal(1, calls);
        clock.Advance(TimeSpan.FromSeconds(1));
        await monitor.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([PilotConnectionStatus.Unavailable, PilotConnectionStatus.Connected], statuses);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingProbeIsCanceledByTimeoutOrShellClosure(bool closeShell)
    {
        using CancellationTokenSource lifetime = new();
        FakeTimeProvider clock = new();
        CancellationToken requestToken = default;
        using HttpClient client = NewClient(async (_, token) =>
        {
            requestToken = token;
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("Expected the probe to be canceled.");
        });
        var statuses = new List<PilotConnectionStatus>();
        Task monitor = PilotConnectionMonitor.RunAsync(client, clock, state =>
        {
            statuses.Add(state);
            lifetime.Cancel();
        }, lifetime.Token);

        Assert.Empty(statuses);
        Assert.False(requestToken.IsCancellationRequested);
        if (closeShell)
        {
            lifetime.Cancel();
        }
        else
        {
            clock.Advance(PilotConnectionMonitor.ProbeTimeout);
        }

        await monitor.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(requestToken.IsCancellationRequested);
        Assert.Equal(closeShell ? [] : [PilotConnectionStatus.Unavailable], statuses);
    }

    private static HttpClient NewClient(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new TestHandler(send)) { BaseAddress = new Uri("https://school.example/") };

    private sealed class TestHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
