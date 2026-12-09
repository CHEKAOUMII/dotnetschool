using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Pilot;

public sealed class GradeSheetOverviewGatewayTests
{
    [Fact]
    public async Task GatewayReadsThePilotSessionAndPublishesConfigVersion()
    {
        var stub = new StubPilotClient();
        using var session = new PilotSessionState(
            new ServerPilotOptions(Enabled: true, BaseUrl: "http://127.0.0.1:5999/", AllowInsecureLoopbackHttp: true),
            new SessionContext(),
            _ => stub);
        await session.LoginAsync(new Uri("http://127.0.0.1:5999/"), "principal", "secret");
        session.SyncDestination(CycleCodes.Collegial, "2026/2027");
        stub.AppVersion = "9.9.9";

        long? observedVersion = null;
        session.ConfigVersionChanged += version => observedVersion = version;
        var handler = new RecordingHandler();
        using var gateway = new PilotGradeSheetOverviewGateway(session, _ => new HttpClient(handler));

        GradeSheetOverviewScopeResponse scope = await gateway.GetScopeAsync("2026/2027");

        Assert.Equal(CycleCodes.Collegial, scope.CycleCode);
        Assert.Equal("/api/v1/grades/sheet-overview/scope", handler.Path);
        Assert.Contains("schoolYear=2026%2F2027", handler.Query, StringComparison.Ordinal);
        Assert.Equal("token-1", handler.Header(Pencil2HttpHeaders.SessionToken));
        Assert.Equal(CycleCodes.Collegial, handler.Header(Pencil2HttpHeaders.CycleCode));
        Assert.Equal("2026/2027", handler.Header(Pencil2HttpHeaders.SchoolYear));
        Assert.Equal("9.9.9", handler.Header(Pencil2HttpHeaders.AppVersion));
        Assert.Equal(7, session.LastConfigVersion);
        Assert.Equal(7, observedVersion);
    }

    [Fact]
    public async Task UnauthorizedOverviewClearsThePilotSession()
    {
        var stub = new StubPilotClient();
        using var session = new PilotSessionState(
            new ServerPilotOptions(Enabled: true, BaseUrl: "http://127.0.0.1:5999/", AllowInsecureLoopbackHttp: true),
            new SessionContext(),
            _ => stub);
        await session.LoginAsync(new Uri("http://127.0.0.1:5999/"), "principal", "secret");
        session.SyncDestination(CycleCodes.Collegial, "2026/2027");
        int expired = 0;
        session.SessionExpired += () => expired++;
        var handler = new RecordingHandler
        {
            Response = new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(
                    """{"code":"UNAUTHENTICATED","message":"revoked","failureKind":"Authentication"}""",
                    Encoding.UTF8,
                    "application/json"),
            },
        };
        using var gateway = new PilotGradeSheetOverviewGateway(session, _ => new HttpClient(handler));

        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(() => gateway.GetScopeAsync("2026/2027"));

        Assert.Equal("UNAUTHENTICATED", ex.ErrorCode);
        Assert.False(session.IsAuthenticated);
        Assert.Equal(1, expired);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        public HttpResponseMessage? Response { get; set; }

        public string? Path { get; private set; }

        public string Query { get; private set; } = string.Empty;

        public string? Header(string name) =>
            _headers.TryGetValue(name, out string? value) ? value : null;

        private readonly Dictionary<string, string> _headers = new(StringComparer.OrdinalIgnoreCase);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri?.AbsolutePath;
            Query = request.RequestUri?.Query ?? string.Empty;
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
            {
                _headers[header.Key] = header.Value.FirstOrDefault() ?? string.Empty;
            }

            if (Response is not null)
            {
                return Task.FromResult(Response);
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(
                        new GradeSheetOverviewScopeResponse(CycleCodes.Collegial, "2026/2027", [], [], [], null),
                        JsonOptions),
                    Encoding.UTF8,
                    "application/json"),
            };
            response.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.ConfigVersion, "7");
            return Task.FromResult(response);
        }
    }

    private sealed class StubPilotClient : IPencil2PilotClient
    {
        public string? SessionToken { get; set; }

        public string? ActiveCycleCode { get; set; }

        public string? SelectedSchoolYear { get; set; }

        public string AppVersion { get; set; } = "0.1.0";

        public long LastObservedConfigVersion => 3;

        public event Action<long>? ConfigVersionChanged
        {
            add { }
            remove { }
        }

        public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
        {
            SessionToken = "token-1";
            return Task.FromResult(new LoginResponse(
                SessionToken,
                DateTimeOffset.UtcNow.AddHours(1),
                new SessionInfoDto(1, request.UserName, null, "principal", false, [CycleCodes.Collegial], "2026/2027", 3)));
        }

        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SessionInfoDto> GetMeAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<StudentListResponse> ListStudentsAsync(StudentListRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<StudentSearchResponse> SearchStudentsAsync(StudentSearchRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<DailyAbsencesScreenResponse> GetDailyAbsencesScreenAsync(
            string schoolYear, string section, DateOnly absenceDate, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(
            SaveDailyAbsencesRequest request, string? operationId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<HistoricalAbsenceSnapshotDto> GetHistoricalAbsenceSnapshotAsync(
            long studentId, string schoolYear, DateOnly absenceDate, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<HistoricalAbsenceCorrectResponse> CorrectHistoricalAbsenceAsync(
            HistoricalAbsenceCorrectRequest request, string? operationId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AbsenceAnalyticsResponse> GetAbsenceAnalyticsAsync(string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(
            CorrectionPrepareRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CalendarYearsOverviewResponse> GetCalendarYearsAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
