using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Profile;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Issuance;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

public sealed class StudentProfileIssuanceTerminalClientTests
{
    private static readonly StudentProfileFullCallScope Scope =
        new("session-token", "collegial", "2025/2026", "0.1.0");

    [Fact]
    public void FullProfileResponseCarriesAuthenticatedPreviewIntoApplicationDto()
    {
        DateTimeOffset expiresAt = new(2099, 1, 1, 0, 0, 0, TimeSpan.Zero);
        StudentProfileDto profile = new(
            Student: null,
            IdentityAvailable: true,
            Averages: null,
            Subjects: [],
            SubjectAverages: new Dictionary<string, double>(),
            GradesAvailable: false,
            RulesAvailable: false,
            Preliminary: false,
            JustifiedHours: 0,
            UnjustifiedHours: 0,
            AbsenceMonths: [],
            AbsencesAvailable: true,
            History: [],
            HistoryAvailable: true);
        StudentProfileFullResponse response = new(
            "collegial",
            "2025/2026",
            "ST_SYNTHETIC",
            profile,
            "preview-token-1",
            expiresAt);

        StudentProfileDto mapped = PilotStudentProfileFullGateway.AttachCalculationPreview(response);

        Assert.Equal("preview-token-1", mapped.CalculationPreview?.Token);
        Assert.Equal(expiresAt, mapped.CalculationPreview?.ExpiresAtUtc);
    }

    [Fact]
    public async Task PrepareIssuanceSendsTheAuthenticatedPreviewEnvelope()
    {
        CalculationIssuanceRecord record = new()
        {
            IssuanceKey = "ISS-PREVIEW-1",
            DocumentSchoolYear = "2025/2026",
            DataSchoolYear = "2025/2026",
            CycleCode = "collegial",
            StudentCode = "ST_SYNTHETIC",
            Status = CalculationIssuanceStatus.Prepared,
        };
        string? requestJson = null;
        using RecordingHandler handler = new(async request =>
        {
            requestJson = await request.Content!.ReadAsStringAsync();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(record, options: JsonOptions),
            };
        });
        using HttpClient http = new(handler) { BaseAddress = new Uri("http://localhost") };
        StudentProfileFullHttpClient client = new(http);

        CalculationIssuanceRecord prepared = await client.PrepareIssuanceAsync(
            new StudentProfilePrepareIssuanceRequest(record, "preview-token-1"),
            Scope,
            "operation-1");

        Assert.Equal(record.IssuanceKey, prepared.IssuanceKey);
        using JsonDocument json = JsonDocument.Parse(Assert.IsType<string>(requestJson));
        JsonElement root = json.RootElement;
        Assert.Equal("preview-token-1", root.GetProperty("previewToken").GetString());
        Assert.Equal(record.IssuanceKey, root.GetProperty("record").GetProperty("issuanceKey").GetString());
    }

    [Fact]
    public async Task EquivalentTerminalResponseReturnsStoredSnapshotOnEachRequest()
    {
        CalculationIssuanceRecord stored = new()
        {
            Id = 42,
            IssuanceKey = "ISS-TERMINAL-42",
            DocumentSchoolYear = "2025/2026",
            DataSchoolYear = "2025/2026",
            CycleCode = "collegial",
            StudentCode = "ST_SYNTHETIC",
            Status = CalculationIssuanceStatus.Submitted,
            Destination = "PrinterA",
            ActorUserId = "7",
            SubmittedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
        };
        int calls = 0;
        using RecordingHandler handler = new(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(stored, options: JsonOptions),
            };
        });
        using HttpClient http = new(handler) { BaseAddress = new Uri("http://localhost") };
        StudentProfileFullHttpClient client = new(http);

        CalculationIssuanceRecord first =
            await client.MarkIssuanceSubmittedAsync(42, "PrinterA", Scope);
        CalculationIssuanceRecord replayed =
            await client.MarkIssuanceSubmittedAsync(42, "PrinterA", Scope);

        Assert.Equal(2, calls);
        Assert.Equal(stored.Id, first.Id);
        Assert.Equal(stored.Status, replayed.Status);
        Assert.Equal(stored.Destination, replayed.Destination);
        Assert.Equal(stored.SubmittedAt, replayed.SubmittedAt);
    }

    [Fact]
    public async Task TerminalConflictIsRecoverableThroughTypedApiFailureAndReadById()
    {
        int terminalCalls = 0;
        int readCalls = 0;
        CalculationIssuanceRecord stored = new()
        {
            Id = 42,
            IssuanceKey = "ISS-TERMINAL-42",
            DocumentSchoolYear = "2025/2026",
            DataSchoolYear = "2025/2026",
            CycleCode = "collegial",
            StudentCode = "ST_SYNTHETIC",
            Status = CalculationIssuanceStatus.Submitted,
            Destination = "PrinterA",
            ActorUserId = "7",
        };
        using RecordingHandler handler = new(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                terminalCalls++;
                return new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = JsonContent.Create(
                        new ApiErrorResponse(
                            "CALCULATION_ISSUANCE_TERMINAL_CONFLICT",
                            "Reload the stored issuance outcome before retrying.",
                            "Conflict"),
                        options: JsonOptions),
                };
            }

            readCalls++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(stored, options: JsonOptions),
            };
        });
        using HttpClient http = new(handler) { BaseAddress = new Uri("http://localhost") };
        StudentProfileFullHttpClient client = new(http);

        Pencil2ApiException conflict = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.MarkIssuanceFailedAsync(42, "Printer offline", Scope));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("CALCULATION_ISSUANCE_TERMINAL_CONFLICT", conflict.ErrorCode);

        CalculationIssuanceRecord recovered = Assert.IsType<CalculationIssuanceRecord>(
            await client.GetIssuanceByIdAsync(42, Scope));
        Assert.Equal(stored.Status, recovered.Status);
        Assert.Equal(stored.Destination, recovered.Destination);
        Assert.Equal(1, terminalCalls);
        Assert.Equal(1, readCalls);
    }

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _respond;

        public RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
            : this(request => Task.FromResult(respond(request)))
        {
        }

        public RecordingHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) =>
            _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            _respond(request);
    }
}
