using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class MonitoringAuthSchoolIsolationTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    [Fact]
    public async Task ValidDirecteurSessionCannotOpenMonitoringEndpoints()
    {
        await using WebApplicationFactory<Program> configured = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddInMemoryCollection(MonitoringAuthTests.CreateSettings())));
        using HttpClient client = configured.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        Pencil2HttpPilotClient schoolClient = new(client);
        LoginResponse login = await schoolClient.LoginAsync(new LoginRequest(
            Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        Assert.Equal("directeur", (await schoolClient.GetMeAsync()).Role);

        client.DefaultRequestHeaders.Add(Pencil2HttpHeaders.SessionToken, login.SessionToken);
        client.DefaultRequestHeaders.Add("Cookie", $"__Host-Pencil2-Monitor={login.SessionToken}");
        foreach (string path in new[] { "/", "/dashboard.js", "/snapshot", "/export" })
        {
            using HttpResponseMessage response = await client.GetAsync(new Uri($"/monitor{path}", UriKind.Relative));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }
    }
}
