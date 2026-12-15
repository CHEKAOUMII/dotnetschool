using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Absences;
using Pencil2.App.Absences.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.App.Correspondence;
using Pencil2.App.Common.Session;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Correspondence;

public sealed class CorrespondenceIdempotencyTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task RetrySendsTheOriginalBodyEvenWhenTheFormChangesDuringTransport()
    {
        var handler = new ScriptedHandler();
        var letter = Letter(8);
        List<string> bodies = [];
        handler.ResponderAsync = async (request, ct) =>
        {
            bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            if (bodies.Count == 1)
            {
                letter.TotalHours = 9;
                throw new HttpRequestException("Synthetic response loss");
            }

            return Json(new SaveCorrespondenceLetterResponse(12));
        };
        var (reader, _, _) = await CreateReaderWithClientAsync(handler, retries: 1);
        using (reader)
        {
            Assert.Equal(12, await reader.SaveLetterAsync(letter));
            Assert.Equal(9, letter.TotalHours);
            Assert.Equal(2, bodies.Count);
            Assert.Equal(bodies[0], bodies[1]);
            Assert.Equal(handler.OperationIds[0], handler.OperationIds[1]);
        }
    }

    [Fact]
    public async Task MissingOrIncompleteIdentifiersAndFalsePrintAcknowledgementStayUnconfirmed()
    {
        var handler = new ScriptedHandler { Responder = _ => Json(new { }) };
        var (reader, runner) = await CreateReaderAsync(handler);
        using (reader)
        {
            await Assert.ThrowsAsync<JsonException>(() => reader.SaveLetterAsync(Letter(8)));
            Assert.NotNull(runner.PeekPendingOperationId("correspondence.save"));
            handler.Responder = _ => Json(new SaveCorrespondenceBatchResponse([11]));
            await Assert.ThrowsAsync<JsonException>(() => reader.SaveBatchAsync([Letter(8), Letter(9)]));
            Assert.NotNull(runner.PeekPendingOperationId("correspondence.save-batch"));
            handler.Responder = _ => Json(false);
            await Assert.ThrowsAsync<JsonException>(() => reader.MarkPrintedAsync(11, "2026/2027"));
            Assert.NotNull(runner.PeekPendingOperationId("correspondence.mark-printed"));
        }
    }

    [Fact]
    public async Task SessionSwitchDuringRetryStopsTheOldWrite()
    {
        var handler = new ScriptedHandler();
        var (reader, client, _) = await CreateReaderWithClientAsync(handler, retries: 1);
        using (reader)
        {
            handler.Responder = _ =>
            {
                client.SessionToken = "another-session";
                throw new HttpRequestException("Synthetic disconnect");
            };
            await Assert.ThrowsAsync<BusinessRuleException>(() => reader.SaveLetterAsync(Letter(8)));
            Assert.Single(handler.Calls);
        }
    }

    [Fact]
    public async Task NullJsonAndCorruptBodyKeepOperationIdAndBlockALaterEdit()
    {
        ScriptedHandler handler = new();
        int saves = 0;
        handler.Responder = request =>
        {
            saves++;
            string body = saves == 1 ? "null" : "{";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        };

        (PilotCorrespondenceReader reader, PilotIdempotentOperationRunner runner) =
            await CreateReaderAsync(handler);
        using (reader)
        {
            CorrespondenceLetter letter = Letter(hours: 8);

            await Assert.ThrowsAsync<Pencil2ApiException>(() => reader.SaveLetterAsync(letter));
            await Assert.ThrowsAsync<JsonException>(() => reader.SaveLetterAsync(letter));
            BusinessRuleException blocked = await Assert.ThrowsAsync<BusinessRuleException>(
                () => reader.SaveLetterAsync(Letter(hours: 9)));

            Assert.Equal("OPERATION_UNCONFIRMED", blocked.Code);
            Assert.Equal(2, handler.OperationIds.Count);
            Assert.Equal(handler.OperationIds[0], handler.OperationIds[1]);
            Assert.Equal(handler.OperationIds[0], runner.PeekPendingOperationId("correspondence.save"));
            Assert.Equal(2, saves);
        }
    }

    [Fact]
    public async Task PermanentRejectionAllowsACorrectedLetterWithANewOperationId()
    {
        ScriptedHandler handler = new();
        handler.Responder = _ => Error(HttpStatusCode.UnprocessableEntity, "VALIDATION_FAILED", "النوع غير مقبول");
        (PilotCorrespondenceReader reader, _) = await CreateReaderAsync(handler);
        using (reader)
        {
            await Assert.ThrowsAsync<Pencil2ApiException>(() => reader.SaveLetterAsync(Letter(hours: 8)));
            handler.Responder = _ => Json(new SaveCorrespondenceLetterResponse(11));
            long id = await reader.SaveLetterAsync(Letter(hours: 3));

            Assert.Equal(11, id);
            Assert.Equal(2, handler.OperationIds.Count);
            Assert.NotEqual(handler.OperationIds[0], handler.OperationIds[1]);
        }
    }

    [Fact]
    public async Task AccountSwitchDropsTheUnresolvedOperationId()
    {
        ScriptedHandler handler = new();
        handler.Responder = _ => Error(HttpStatusCode.ServiceUnavailable, "HTTP_503", "unavailable");
        (PilotCorrespondenceReader reader, StubPilotClient client, PilotIdempotentOperationRunner runner) =
            await CreateReaderWithClientAsync(handler);
        using (reader)
        {
            await Assert.ThrowsAsync<Pencil2ApiException>(() => reader.SaveLetterAsync(Letter(hours: 8)));
            Assert.Single(handler.OperationIds);
            string abandoned = handler.OperationIds[0]!;
            Assert.Equal(abandoned, runner.PeekPendingOperationId("correspondence.save"));

            client.SessionToken = "tok-other-account";
            handler.Responder = _ => Json(new SaveCorrespondenceLetterResponse(21));
            long id = await reader.SaveLetterAsync(Letter(hours: 8));

            Assert.Equal(21, id);
            Assert.Equal(2, handler.OperationIds.Count);
            Assert.NotEqual(abandoned, handler.OperationIds[1]);
            Assert.DoesNotContain(abandoned, handler.OperationIds.Skip(1));
        }
    }

    [Fact]
    public async Task SaveCommandIgnoresAnOverlappingClick()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ScriptedHandler handler = new();
        handler.ResponderAsync = async (request, _) =>
        {
            if (request.Method == HttpMethod.Post)
            {
                entered.TrySetResult();
                await release.Task.ConfigureAwait(false);
                return Json(new SaveCorrespondenceLetterResponse(4));
            }

            return Json(EmptyList());
        };

        using CorrespondenceViewModel vm = await CreateViewModelAsync(handler, new ScriptedDocuments());
        CorrespondenceLetter letter = Letter(hours: 8);
        Task first = vm.SaveCommand.ExecuteAsync(letter);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(vm.SaveCommand.CanExecute(letter));
        long ignored = await vm.SaveAsync(letter);
        Assert.Equal(0, ignored);
        Assert.Single(handler.Posts("POST", "/api/v1/correspondence/letters"));

        release.TrySetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(handler.Posts("POST", "/api/v1/correspondence/letters"));
        Assert.Equal("تم حفظ المراسلة", vm.StatusMessage);
    }

    [Fact]
    public async Task UnconfirmedBatchSaveDoesNotOpenThePrintDialog()
    {
        ScriptedHandler handler = new();
        handler.Responder = request => request.Method == HttpMethod.Get
            ? Json(ListWithCandidate())
            : Error(HttpStatusCode.GatewayTimeout, "HTTP_504", "timeout");
        ScriptedDocuments documents = new();
        using CorrespondenceViewModel vm = await CreateViewModelAsync(handler, documents);
        await vm.ActivateAsync();
        vm.AllCandidatesSelected = true;

        await vm.PrintCommand.ExecuteAsync(null);
        await vm.PrintCommand.ExecuteAsync(null);

        Assert.Equal(0, documents.PrintCalls);
        List<string?> saves = handler.Posts("POST", "/api/v1/correspondence/letters/batch");
        Assert.Equal(2, saves.Count);
        Assert.Equal(saves[0], saves[1]);
        Assert.Contains("لم يتأكد حفظ المراسلات", vm.StatusMessage);
        Assert.Empty(handler.Posts("POST", "/api/v1/correspondence/letters/mark-printed-batch"));
    }

    [Fact]
    public async Task ASessionChangeInsidePrintDialogCannotRegisterPrintingForAnotherAccount()
    {
        ScriptedHandler handler = new();
        handler.Responder = request => request.Method == HttpMethod.Get
            ? Json(ListWithCandidate())
            : request.RequestUri!.AbsolutePath.EndsWith("/batch", StringComparison.Ordinal)
                ? Json(new SaveCorrespondenceBatchResponse([9]))
                : Json(true);
        ScriptedDocuments documents = new();
        using var vm = await CreateViewModelAsync(handler, documents,
            onPrint: client => client.SessionToken = "replacement-session");
        await vm.ActivateAsync();
        vm.AllCandidatesSelected = true;
        await vm.PrintCommand.ExecuteAsync(null);
        Assert.Equal(1, documents.PrintCalls);
        Assert.Empty(handler.Posts("POST", "/api/v1/correspondence/letters/mark-printed-batch"));
    }

    [Fact]
    public async Task CancelledPrintDoesNotMarkAndALaterPrintDoesNotSaveAgain()
    {
        ScriptedHandler handler = new();
        handler.Responder = request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get)
            {
                return Json(ListWithCandidate());
            }

            if (path.EndsWith("/batch", StringComparison.Ordinal))
            {
                return Json(new SaveCorrespondenceBatchResponse([9]));
            }

            return Json(true);
        };
        ScriptedDocuments documents = new();
        documents.Results.Enqueue(false);
        documents.Results.Enqueue(true);
        using CorrespondenceViewModel vm = await CreateViewModelAsync(handler, documents);
        await vm.ActivateAsync();
        vm.AllCandidatesSelected = true;

        await vm.PrintCommand.ExecuteAsync(null);
        Assert.Equal(1, documents.PrintCalls);
        Assert.Empty(handler.Posts("POST", "/api/v1/correspondence/letters/mark-printed-batch"));
        Assert.Contains("لم يُسجَّل خروج ورق", vm.StatusMessage);

        await vm.PrintCommand.ExecuteAsync(null);

        Assert.Equal(2, documents.PrintCalls);
        Assert.Single(handler.Posts("POST", "/api/v1/correspondence/letters/batch"));
        Assert.Single(handler.Posts("POST", "/api/v1/correspondence/letters/mark-printed-batch"));
        Assert.Contains("خروج الورق من الطابعة غير مؤكد", vm.StatusMessage);
    }

    [Fact]
    public async Task UncertainPrintDialogIsNotSentAgain()
    {
        ScriptedHandler handler = new();
        handler.Responder = request => request.Method == HttpMethod.Get
            ? Json(ListWithCandidate())
            : Json(new SaveCorrespondenceBatchResponse([9]));
        ScriptedDocuments documents = new() { Fault = new InvalidOperationException("dialog failed") };
        RecordingErrorSink errors = new();
        using CorrespondenceViewModel vm = await CreateViewModelAsync(handler, documents, errors);
        await vm.ActivateAsync();
        vm.AllCandidatesSelected = true;

        await vm.PrintCommand.ExecuteAsync(null);
        await vm.PrintCommand.ExecuteAsync(null);

        Assert.Equal(1, documents.PrintCalls);
        Assert.Single(handler.Posts("POST", "/api/v1/correspondence/letters/batch"));
        Assert.Empty(handler.Posts("POST", "/api/v1/correspondence/letters/mark-printed-batch"));
        Assert.Contains("لن يُعاد إرسال أمرها تلقائيًا", vm.StatusMessage);
        Assert.Contains(errors.Reported, ex => ex is BusinessRuleException { Code: "PRINT_UNCONFIRMED" });
    }

    [Fact]
    public async Task UnconfirmedPrintRegistrationRetriesTheMarkWithoutAnotherPrintOrSave()
    {
        ScriptedHandler handler = new();
        int marks = 0;
        handler.Responder = request =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get)
            {
                return Json(ListWithCandidate());
            }

            if (path.EndsWith("/letters/batch", StringComparison.Ordinal))
            {
                return Json(new SaveCorrespondenceBatchResponse([9]));
            }

            marks++;
            return marks == 1
                ? Error(HttpStatusCode.ServiceUnavailable, "HTTP_503", "unavailable")
                : Json(true);
        };
        ScriptedDocuments documents = new();
        using CorrespondenceViewModel vm = await CreateViewModelAsync(handler, documents);
        await vm.ActivateAsync();
        vm.AllCandidatesSelected = true;

        await vm.PrintCommand.ExecuteAsync(null);
        Assert.Equal(1, documents.PrintCalls);
        Assert.Contains("لم يتأكد تسجيلها", vm.StatusMessage);

        await vm.PrintCommand.ExecuteAsync(null);

        Assert.Equal(1, documents.PrintCalls);
        Assert.Single(handler.Posts("POST", "/api/v1/correspondence/letters/batch"));
        List<string?> markIds = handler.Posts("POST", "/api/v1/correspondence/letters/mark-printed-batch");
        Assert.Equal(2, markIds.Count);
        Assert.Equal(markIds[0], markIds[1]);
        Assert.Contains("خروج الورق من الطابعة غير مؤكد", vm.StatusMessage);
    }

    private static CorrespondenceLetter Letter(double hours) => new()
    {
        StudentCode = "M001",
        LetterType = AbsenceCorrespondenceTypes.Convocation,
        LetterDate = new DateOnly(2026, 12, 8),
        TotalHours = hours,
        SchoolYear = "2026/2027",
    };

    private static CorrespondenceListResponse EmptyList() =>
        new(CycleCodes.Collegial, "2026/2027", []);

    private static CorrespondenceListResponse ListWithCandidate() =>
        new(
            CycleCodes.Collegial,
            "2026/2027",
            [],
            [
                new StudentAbsenceSummaryDto(1, "M001", "سلمى العلمي", "العلمي", "1AC-1", 8, 0, 8),
            ]);

    private static HttpResponseMessage Json<T>(T value) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value, JsonOptions), Encoding.UTF8, "application/json"),
        };

    private static HttpResponseMessage Error(HttpStatusCode status, string code, string message) =>
        new(status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new ApiErrorResponse(code, message, "Test", "trace"), JsonOptions),
                Encoding.UTF8,
                "application/json"),
        };

    private static async Task<(PilotCorrespondenceReader reader, PilotIdempotentOperationRunner runner)> CreateReaderAsync(
        ScriptedHandler handler)
    {
        (PilotCorrespondenceReader reader, _, PilotIdempotentOperationRunner runner) =
            await CreateReaderWithClientAsync(handler);
        return (reader, runner);
    }

    private static async Task<(PilotCorrespondenceReader reader, StubPilotClient client, PilotIdempotentOperationRunner runner)>
        CreateReaderWithClientAsync(ScriptedHandler handler, int retries = 0)
    {
        StubPilotClient client = new();
        PilotSessionState pilotState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test/"),
            new SessionContext(),
            _ => client);
        await pilotState.LoginAsync(new Uri("https://staging.example.test/"), "principal", "Pass123!");
        client.SetDestination(CycleCodes.Collegial, "2026/2027");
        PilotIdempotentOperationRunner runner = new(maxTransientRetries: retries, retryDelay: TimeSpan.Zero);
        PilotCorrespondenceReader reader = new(
            pilotState,
            _ => new HttpClient(handler) { BaseAddress = new Uri("https://staging.example.test/") },
            runner);
        return (reader, client, runner);
    }

    private static async Task<CorrespondenceViewModel> CreateViewModelAsync(
        ScriptedHandler handler,
        ScriptedDocuments documents,
        RecordingErrorSink? errors = null,
        Action<StubPilotClient>? onPrint = null)
    {
        (PilotCorrespondenceReader reader, StubPilotClient client, _) = await CreateReaderWithClientAsync(handler);
        StubPilotClient clientRef = client;
        documents.OnPrint = () => onPrint?.Invoke(clientRef);
        PilotSessionState pilotState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test/"),
            new SessionContext(),
            _ => clientRef);
        await pilotState.LoginAsync(new Uri("https://staging.example.test/"), "principal", "Pass123!");
        clientRef.SetDestination(CycleCodes.Collegial, "2026/2027");
        return new CorrespondenceViewModel(
            null!,
            errors ?? new RecordingErrorSink(),
            schoolYears: new StubYearProvider("2026/2027"),
            documents: documents,
            cycles: new StubCycleProvider(CycleCodes.Collegial),
            cycleCode: CycleCodes.Collegial,
            clock: new FakeTimeProvider(FixedNow),
            pilotSession: pilotState,
            pilotReader: reader);
    }

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        public List<(string Method, string Path, string? OperationId)> Calls { get; } = [];

        public Func<HttpRequestMessage, HttpResponseMessage>? Responder { get; set; }

        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? ResponderAsync { get; set; }

        public List<string?> OperationIds => Calls.Select(call => call.OperationId).ToList();

        public List<string?> Posts(string method, string path) =>
            Calls
                .Where(call => call.Method == method && call.Path == path)
                .Select(call => call.OperationId)
                .ToList();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string? operationId = request.Headers.TryGetValues(Pencil2HttpHeaders.OperationId, out IEnumerable<string>? values)
                ? values.Single()
                : null;
            Calls.Add((request.Method.Method, request.RequestUri!.AbsolutePath, operationId));
            if (ResponderAsync is not null)
            {
                return await ResponderAsync(request, cancellationToken).ConfigureAwait(false);
            }

            return Responder!(request);
        }
    }

    private sealed class ScriptedDocuments : IAbsenceDocumentOutput
    {
        public int PrintCalls { get; private set; }
        public Action? OnPrint { get; set; }

        public Queue<bool> Results { get; } = new();

        public Exception? Fault { get; set; }

        public Task<PreviewAdmission> PreviewWeeklyAsync(WeeklyAbsenceSheetData sheet, CancellationToken ct = default) =>
            Task.FromResult(PreviewAdmission.Accepted);

        public Task<PreviewAdmission> PreviewWeeklyBatchAsync(
            IReadOnlyList<WeeklyAbsenceSheetData> sheets, CancellationToken ct = default) =>
            Task.FromResult(PreviewAdmission.Accepted);

        public Task<bool> PrintWeeklyAsync(WeeklyAbsenceSheetData sheet, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<bool> PrintWeeklyBatchAsync(
            IReadOnlyList<WeeklyAbsenceSheetData> sheets, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<PreviewAdmission> PreviewCorrespondenceAsync(
            AbsenceCorrespondenceDocumentData batch, CancellationToken ct = default) =>
            Task.FromResult(PreviewAdmission.Accepted);

        public Task<bool> PrintCorrespondenceAsync(
            AbsenceCorrespondenceDocumentData batch, CancellationToken ct = default)
        {
            PrintCalls++;
            OnPrint?.Invoke();
            if (Fault is not null)
            {
                throw Fault;
            }

            return Task.FromResult(Results.Count > 0 ? Results.Dequeue() : true);
        }
    }

    private sealed class StubPilotClient : IPencil2PilotClient
    {
        public string? SessionToken { get; set; }
        public string? ActiveCycleCode { get; set; }
        public string? SelectedSchoolYear { get; set; }
        public string AppVersion { get; set; } = "0.1.0";
        public long LastObservedConfigVersion => 1;
#pragma warning disable CS0067
        public event Action<long>? ConfigVersionChanged;
#pragma warning restore CS0067

        public void SetDestination(string? cycleCode, string? schoolYear)
        {
            ActiveCycleCode = cycleCode;
            SelectedSchoolYear = schoolYear;
        }

        public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) =>
            Task.FromResult(new HealthStatusResponse("Healthy", "Sqlite", FixedNow, 1));

        public Task<LoginResponse> LoginAsync(Contracts.LoginRequest request, CancellationToken ct = default)
        {
            SessionToken = "tok-corr-123";
            return Task.FromResult(new LoginResponse(
                SessionToken,
                DateTimeOffset.UtcNow.AddHours(8),
                new SessionInfoDto(1, request.UserName, $"{request.UserName}@school.ma", Roles.Directeur, false,
                    [CycleCodes.Collegial], "2026/2027", 1)));
        }

        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<SessionInfoDto> GetMeAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StudentListResponse> ListStudentsAsync(StudentListRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<StudentSearchResponse> SearchStudentsAsync(StudentSearchRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<DailyAbsencesScreenResponse> GetDailyAbsencesScreenAsync(string schoolYear, string section, DateOnly absenceDate, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(SaveDailyAbsencesRequest request, string? operationId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<HistoricalAbsenceSnapshotDto> GetHistoricalAbsenceSnapshotAsync(long studentId, string schoolYear, DateOnly absenceDate, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<HistoricalAbsenceCorrectResponse> CorrectHistoricalAbsenceAsync(HistoricalAbsenceCorrectRequest request, string? operationId = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AbsenceAnalyticsResponse> GetAbsenceAnalyticsAsync(string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(CorrectionPrepareRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CalendarYearsOverviewResponse> GetCalendarYearsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class StubYearProvider(string year) : ISchoolYearProvider
    {
#pragma warning disable CS0067
        public event Action<string>? ActiveYearChanged;
#pragma warning restore CS0067
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([year]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(year);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubCycleProvider(string cycle) : ICycleProvider
    {
        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>>(
                [(cycle, cycle, true, string.Empty)]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(cycle);
        public Task SetActiveAsync(string cycleCode, CancellationToken ct = default) => Task.CompletedTask;
    }
}
