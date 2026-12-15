using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Server.Monitoring;
using Pencil2.Server.Security;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringOfficeTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task ReportsArePassiveAuthenticatedBoundedAndOnlyExposeAggregates()
    {
        await using var host = fixture.CreateSecondHost();
        using var client = host.CreateClient();
        Guid installation = Guid.NewGuid();
        var report = new OfficeReport(installation, [new(OfficeScreen.Grades, OfficeMetric.SaveConfirmed, 102)]);
        var office = new Pencil2HttpPilotClient(client);
        client.DefaultRequestHeaders.Remove(Pencil2HttpHeaders.AppVersion);
        client.DefaultRequestHeaders.Add(Pencil2HttpHeaders.AppVersion, office.AppVersion);
        using var anonymous = await client.PostAsJsonAsync(OfficeTelemetry.Path, report);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        var login = await office.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword));
        Assert.True(login.OfficeTelemetryEnabled);
        client.DefaultRequestHeaders.Add(Pencil2HttpHeaders.SessionToken, login.SessionToken);
        var sessions = host.Services.GetRequiredService<IOpaqueSessionStore>();
        var before = await sessions.ValidateWithoutTouchAsync(login.SessionToken);
        Assert.NotNull(before);
        var performance = host.Services.GetRequiredService<MonitoringPerformance>();
        long count = performance.Read().RequestCount;
        using var accepted = await client.PostAsJsonAsync(OfficeTelemetry.Path, report);
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        using var repeated = await client.PostAsJsonAsync(OfficeTelemetry.Path, new { installation, samples = Array.Empty<int>() });
        Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        var metrics = host.Services.GetRequiredService<OfficeMetrics>();
        Assert.Null(metrics.ReadQueueCounts());
        var queue = new OfficeReport(installation, []) { ImportQueue = new(Pending: 2, AwaitingReview: 1) };
        for (int i = 0; i < 2; i++)
        {
            using var received = await client.PostAsJsonAsync(OfficeTelemetry.Path, queue);
            Assert.Equal(HttpStatusCode.NoContent, received.StatusCode);
        }
        Assert.Equal(2L, metrics.ReadQueueCounts()?.Pending);
        Assert.Equal(1L, metrics.ReadQueueCounts()?.AwaitingReview);
        foreach (object invalid in new object[]
        {
            new { installation, samples = Array.Empty<int>(), name = "must not be accepted" },
            new { installation, samples = new[] { new { screen = 2, metric = 1 } } },
            new { installation, samples = Array.Empty<int>(), importQueue = new { pending = 1, fileName = "private" } },
            queue with { ImportQueue = new(Failed: -1) },
            queue with { ImportQueue = new(Pending: 51) },
            queue with { ImportQueue = new(Pending: 50, Previewing: 1) },
            new OfficeReport(Guid.Empty, []),
            new OfficeReport(installation, [new(OfficeScreen.Grades, (OfficeMetric)999, 0)]),
            new OfficeReport(installation, [new(OfficeScreen.Grades, OfficeMetric.SaveConfirmed, -1)]),
            new OfficeReport(installation, Enumerable.Repeat(report.Samples[0], OfficeTelemetry.MaxSamples + 1).ToArray())
        })
        {
            using var response = await client.PostAsJsonAsync(OfficeTelemetry.Path, invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using var large = await client.PostAsJsonAsync(OfficeTelemetry.Path, new string('a', 13000));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
        Assert.Equal(count, performance.Read().RequestCount);
        Assert.Equal(before.SlidingExpiresAtUtc, (await sessions.ValidateWithoutTouchAsync(login.SessionToken))?.SlidingExpiresAtUtc);
        Assert.Equal(2L, metrics.ReadQueueCounts()?.Pending);
        using var cleared = await client.PostAsJsonAsync(OfficeTelemetry.Path, queue with { ImportQueue = new(Pending: 0) });
        Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
        Assert.Equal(0L, metrics.ReadQueueCounts()?.Pending);
        Assert.Null(metrics.ReadQueueCounts()?.AwaitingReview);
        using var idle = await client.PostAsJsonAsync(OfficeTelemetry.Path, new OfficeReport(installation, []));
        Assert.Equal(HttpStatusCode.NoContent, idle.StatusCode);
        Assert.Null(metrics.ReadQueueCounts());
        var summary = metrics.Read();
        Assert.Equal(1, summary.ActiveOffices);
        Assert.Equal(1, summary.ActiveSessions);
        Assert.Equal(1, Assert.Single(summary.Screens).Confirmed);
        string json = JsonSerializer.Serialize(summary);
        Assert.DoesNotContain(installation.ToString(), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(before.TokenHash, json, StringComparison.Ordinal);
        Assert.DoesNotContain(login.SessionToken, json, StringComparison.Ordinal);
    }

    [PostgreSql19Fact]
    public async Task OfficeSocketIsCountedOnlyWhileConnectedAndNeverTimedAsHttp()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        await using var host = fixture.CreateSecondHost();
        await using var watch = host.WithWebHostBuilder(builder => builder.UseSetting("OfficeRealtime:Enabled", "true"));
        using var client = watch.CreateClient();
        var office = new Pencil2HttpPilotClient(client);
        await office.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword));
        office.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);
        var performance = watch.Services.GetRequiredService<MonitoringPerformance>();
        var before = performance.Read();
        Assert.Equal(0, before.OfficeConnections);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(watch.Server.BaseAddress, OfficeWatch.HubPath), HttpTransportType.WebSockets, options =>
            {
                options.SkipNegotiation = true;
                options.WebSocketFactory = async (context, ct) =>
                {
                    var socket = watch.Server.CreateWebSocketClient();
                    socket.ConfigureRequest = request =>
                    {
                        request.Headers[Pencil2HttpHeaders.SessionToken] = office.SessionToken!;
                        request.Headers[Pencil2HttpHeaders.AppVersion] = office.AppVersion;
                        request.Headers[Pencil2HttpHeaders.CycleCode] = CycleCodes.Collegial;
                        request.Headers[Pencil2HttpHeaders.SchoolYear] = session.CurrentSchoolYear;
                    };
                    return await socket.ConnectAsync(context.Uri, ct);
                };
            }).Build();
        await connection.StartAsync(timeout.Token);
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
        while (performance.Read().OfficeConnections == 0)
        {
            await poll.WaitForNextTickAsync(timeout.Token);
        }
        Assert.Equal(1, performance.Read().OfficeConnections);
        Assert.Equal(0, performance.Read().InFlight);
        await connection.StopAsync(timeout.Token);
        while (performance.Read().OfficeConnections != 0)
        {
            await poll.WaitForNextTickAsync(timeout.Token);
        }
        Assert.Equal(before.RequestCount, performance.Read().RequestCount);
    }
}
