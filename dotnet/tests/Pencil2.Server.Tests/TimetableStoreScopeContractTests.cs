using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.ImportCenter;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class TimetableStoreScopeContractTests(Pencil2ServerTestFactory factory)
    : IClassFixture<Pencil2ServerTestFactory>
{
    private readonly Pencil2ServerTestFactory _factory = factory;

    [Fact]
    public async Task ListDocumentsReturnsOnlyTheAuthorizedYearAndCycle()
    {
        const string currentCollegialJson = """{"version":4,"owner":"collegial-current"}""";
        const string currentQualifiantJson = """{"version":4,"owner":"qualifiant-current"}""";
        const string historicalCollegialJson = """{"version":4,"owner":"collegial-historical"}""";

        await SeedAsync(_factory.CurrentSchoolYear, CycleCodes.Collegial, currentCollegialJson);
        await SeedAsync(_factory.CurrentSchoolYear, CycleCodes.Qualifiant, currentQualifiantJson);
        await SeedAsync(_factory.HistoricalSchoolYear, CycleCodes.Collegial, historicalCollegialJson);

        using HttpClient http = _factory.CreateClient();
        LoginResponse login = await LoginAsync(http);
        TimetableAndImportExtrasHttpClient client = new(http);

        TimetableDataDocumentDto collegial = Assert.Single(
            await client.ListDocumentsAsync(
                _factory.CurrentSchoolYear,
                Scope(login, CycleCodes.Collegial, _factory.CurrentSchoolYear)));
        Assert.Equal(_factory.CurrentSchoolYear, collegial.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, collegial.CycleCode);
        Assert.Equal(currentCollegialJson, collegial.DataJson);

        TimetableDataDocumentDto qualifiant = Assert.Single(
            await client.ListDocumentsAsync(
                _factory.CurrentSchoolYear,
                Scope(login, CycleCodes.Qualifiant, _factory.CurrentSchoolYear)));
        Assert.Equal(_factory.CurrentSchoolYear, qualifiant.SchoolYear);
        Assert.Equal(CycleCodes.Qualifiant, qualifiant.CycleCode);
        Assert.Equal(currentQualifiantJson, qualifiant.DataJson);

        TimetableDataDocumentDto historical = Assert.Single(
            await client.ListDocumentsAsync(
                _factory.HistoricalSchoolYear,
                Scope(login, CycleCodes.Collegial, _factory.HistoricalSchoolYear)));
        Assert.Equal(_factory.HistoricalSchoolYear, historical.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, historical.CycleCode);
        Assert.Equal(historicalCollegialJson, historical.DataJson);

        LoginResponse supervisor = await LoginAsync(http, Pencil2ServerTestFactory.SupervisorUserName);
        TimetableDataDocumentDto singleCycleDocument = Assert.Single(
            await client.ListDocumentsAsync(
                _factory.CurrentSchoolYear,
                Scope(supervisor, CycleCodes.Collegial, _factory.CurrentSchoolYear)));
        Assert.Equal(currentCollegialJson, singleCycleDocument.DataJson);
    }

    [Fact]
    public async Task ListDocumentsClientCarriesCycleAndYearHeaders()
    {
        RecordingHandler handler = new();
        using HttpClient http = new(handler) { BaseAddress = new Uri("https://server.test/") };
        TimetableAndImportExtrasHttpClient client = new(http);
        TimetableAndImportExtrasCallScope scope = new(
            "session-token",
            CycleCodes.Collegial,
            "2025/2026",
            "0.1.0");

        await client.ListDocumentsAsync("2025/2026", scope);

        Assert.NotNull(handler.Request);
        Assert.Equal(
            "/api/v1/timetable/store/documents?schoolYear=2025%2F2026",
            handler.Request!.RequestUri!.PathAndQuery);
        Assert.Equal(CycleCodes.Collegial, Assert.Single(handler.Request.Headers.GetValues(Pencil2HttpHeaders.CycleCode)));
        Assert.Equal("2025/2026", Assert.Single(handler.Request.Headers.GetValues(Pencil2HttpHeaders.SchoolYear)));
    }

    [Fact]
    public async Task StoreScopedListFiltersBothYearAndCycle()
    {
        await SeedAsync(_factory.CurrentSchoolYear, CycleCodes.Collegial, """{"version":4,"owner":"current-collegial"}""");
        await SeedAsync(_factory.CurrentSchoolYear, CycleCodes.Qualifiant, """{"version":4,"owner":"current-qualifiant"}""");
        await SeedAsync(_factory.HistoricalSchoolYear, CycleCodes.Collegial, """{"version":4,"owner":"historical-collegial"}""");

        ITimetableDataStore store = _factory.Services.GetRequiredService<ITimetableDataStore>();

        Assert.Equal(
            2,
            (await store.ListByYearAsync(_factory.CurrentSchoolYear)).Count);
        TimetableDataRow row = Assert.Single(
            await store.ListByYearAndCycleAsync(
                _factory.CurrentSchoolYear,
                CycleCodes.Collegial));

        Assert.Equal(_factory.CurrentSchoolYear, row.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, row.CycleCode);
    }

    private static TimetableAndImportExtrasCallScope Scope(
        LoginResponse login,
        string cycleCode,
        string schoolYear) =>
        new(login.SessionToken, cycleCode, schoolYear, "0.1.0");

    private async Task SeedAsync(string schoolYear, string cycleCode, string json)
    {
        await using Pencil2DbContext db = _factory.CreateUnguardedDbContext();
        TimetableDataRow row = await db.TimetableData
            .SingleOrDefaultAsync(x => x.SchoolYear == schoolYear && x.CycleCode == cycleCode)
            ?? new TimetableDataRow { SchoolYear = schoolYear, CycleCode = cycleCode };

        row.DataJson = json;
        row.Revision = 1;
        row.GenerationId = Guid.NewGuid().ToString("N");
        row.UpdatedAt = DateTime.UtcNow;
        if (db.Entry(row).State == EntityState.Detached)
        {
            db.TimetableData.Add(row);
        }

        await db.SaveChangesAsync();
    }

    private static async Task<LoginResponse> LoginAsync(
        HttpClient http,
        string userName = Pencil2ServerTestFactory.PrincipalUserName)
    {
        using HttpResponseMessage response = await http.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(
                userName,
                Pencil2ServerTestFactory.TestPassword));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        LoginResponse? payload = await response.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(payload);
        return payload;
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Request = request;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(Array.Empty<TimetableDataDocumentDto>()),
            });
        }
    }
}
