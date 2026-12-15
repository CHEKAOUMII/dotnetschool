using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Absences;
using Pencil2.App.Absences.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.App.Correspondence;
using Pencil2.App.Correspondence.Views;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Pencil2.UI.Theming;
using Xunit;

namespace Pencil2.App.Tests.Correspondence;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class CorrespondenceReadSliceAppTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(HttpStatusCode.Conflict, "Revision conflict")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "API request failed with status 503.")]
    public async Task FailedRequestsPreserveDiagnosticsAndOnlyExposeClientErrorMessages(
        HttpStatusCode status, string expectedMessage)
    {
        using StubHttpMessageHandler handler = new(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent(
                """{"code":"REVISION","message":"Revision conflict","failureKind":"Conflict","traceId":"test-42"}"""),
        });
        using HttpClient http = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        CorrespondenceReadHttpClient client = new(http);
        CorrespondenceCallScope scope = new("session", CycleCodes.Collegial, "2026/2027", "0.2.0");

        var error = await Assert.ThrowsAsync<Pencil2ApiException>(() => client.ListLettersAsync("2026/2027", scope));

        Assert.Equal(status, error.StatusCode);
        Assert.Equal("REVISION", error.ErrorCode);
        Assert.Equal(expectedMessage, error.Message);
        Assert.Equal("Conflict", error.FailureKind);
        Assert.Equal("test-42", error.TraceId);
    }

    [Fact]
    public async Task ProxyErrorsObserveOnlyIncreasingVersionsAndKeepClientStateIndependent()
    {
        using StubHttpMessageHandler handler = new(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.BadGateway)
            {
                Content = new StringContent("<html>unavailable</html>"),
            };
            response.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.ConfigVersion, ["bad", "7", "3", "7", "9"]);
            return response;
        });
        using HttpClient http = new(handler) { BaseAddress = new Uri("https://staging.example.test/") };
        CorrespondenceReadHttpClient client = new(http);
        CorrespondenceReadHttpClient other = new(http);
        CorrespondenceCallScope scope = new("session", CycleCodes.Collegial, "2026/2027", "0.2.0");
        List<long> observed = [];
        client.ConfigVersionChanged += observed.Add;

        var error = await Assert.ThrowsAsync<Pencil2ApiException>(() => client.ListLettersAsync("2026/2027", scope));

        Assert.Equal("HTTP_502", error.ErrorCode);
        Assert.Equal("API request failed with status 502.", error.Message);
        Assert.Equal([7L, 9L], observed);
        Assert.True(client.HasObservedConfigVersion);
        Assert.Equal(9, client.LastObservedConfigVersion);
        Assert.False(other.HasObservedConfigVersion);
        Assert.Equal(0, other.LastObservedConfigVersion);
    }

    [Fact]
    public async Task OptInPilotModeLoadsViaHttpReaderAvoidsLocalDbAndDisablesWritesAndPrintActions()
    {
        StubPilotClient pilotClient = new();
        SessionContext sessionContext = new();
        PilotSessionState pilotState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test/"),
            sessionContext,
            _ => pilotClient);
        await pilotState.LoginAsync(new Uri("https://staging.example.test/"), "principal", "Pass123!");
        pilotClient.SetDestination(CycleCodes.Collegial, "2026/2027");

        List<string> observedHeaders = [];
        using StubHttpMessageHandler httpHandler = new(request =>
        {
            string cycle = request.Headers.TryGetValues(Pencil2HttpHeaders.CycleCode, out IEnumerable<string>? c)
                ? string.Join(",", c)
                : "";
            string year = request.Headers.TryGetValues(Pencil2HttpHeaders.SchoolYear, out IEnumerable<string>? y)
                ? string.Join(",", y)
                : "";
            observedHeaders.Add($"{request.Method} {request.RequestUri!.AbsolutePath}{request.RequestUri.Query} cycle={cycle} year={year}");

            CorrespondenceListResponse payload = new(
                CycleCodes.Collegial,
                "2026/2027",
                [
                    new CorrespondenceLetterSummaryDto(
                        42,
                        "M001",
                        "سلمى العلمي",
                        "1AC-1",
                        AbsenceCorrespondenceTypes.Convocation,
                        new DateOnly(2026, 12, 5),
                        8,
                        false),
                ]);

            HttpResponseMessage resp = new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json"),
            };
            resp.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.ConfigVersion, "19");
            return resp;
        });

        using PilotCorrespondenceReader reader = new(
            pilotState,
            baseUri => new HttpClient(httpHandler) { BaseAddress = baseUri });

        ThrowingCorrespondenceRepository throwingLocalRepo = new();
        CorrespondenceService localService = new(
            throwingLocalRepo,
            new ThrowingStudentResolver(),
            new StubUnitOfWork(),
            new StubActorProvider(CycleCodes.Collegial));
        AbsenceService throwingAbsences = new(
            new ThrowingAbsenceRepository(),
            new ThrowingStudentResolver(),
            new StubUnitOfWork(),
            new StubActorProvider(CycleCodes.Collegial));

        using CorrespondenceViewModel vm = new(
            localService,
            new RecordingErrorSink(),
            schoolYears: new StubYearProvider("2026/2027"),
            absences: throwingAbsences,
            students: new ThrowingStudentRepository(),
            documents: new StubAbsenceDocumentOutput(),
            cycles: new StubCycleProvider(CycleCodes.Collegial),
            cycleCode: CycleCodes.Collegial,
            clock: new FakeTimeProvider(FixedNow),
            writeGuard: null,
            pilotSession: pilotState,
            pilotReader: reader);

        Assert.True(vm.IsPilotMode);
        Assert.False(vm.IsReadOnly);
        Assert.True(vm.IsHistoryExpanded);
        Assert.True(vm.SaveCommand.CanExecute(new CorrespondenceLetter()));
        Assert.True(vm.MarkPrintedCommand.CanExecute(42L));
        Assert.False(vm.PreviewCommand.CanExecute(null));
        Assert.False(vm.PrintCommand.CanExecute(null));

        await vm.ActivateAsync();

        Assert.Equal("2026/2027", vm.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, vm.Cycle);
        Assert.Equal(19, pilotState.LastConfigVersion);
        string expected = Assert.Single(observedHeaders);
        Assert.StartsWith("GET /api/v1/correspondence/letters?", expected, StringComparison.Ordinal);
        Assert.Contains("schoolYear=2026%2F2027", expected, StringComparison.Ordinal);
        Assert.Contains($"cycle={CycleCodes.Collegial} year=2026/2027", expected, StringComparison.Ordinal);
        Assert.Equal(0, throwingLocalRepo.CallCount);

        CorrespondenceLetterDto letter = Assert.Single(vm.Letters);
        Assert.Equal(42, letter.Id);
        Assert.Equal("M001", letter.StudentCode);
        Assert.Equal("سلمى العلمي", letter.FullName);
        Assert.Equal("1AC-1", letter.Section);
        Assert.Equal(AbsenceCorrespondenceTypes.Convocation, letter.LetterType);
        Assert.Equal(8, letter.TotalHours);
        Assert.False(letter.Printed);
        Assert.Empty(vm.Candidates);

        // Writes are enabled in server mode and delegate to HTTP without touching local SQLite.
        Assert.True(vm.SaveCommand.CanExecute(new CorrespondenceLetter()));
        Assert.True(vm.MarkPrintedCommand.CanExecute(42L));
        Assert.False(vm.PreviewCommand.CanExecute(null));
        Assert.False(vm.PrintCommand.CanExecute(null));
        Assert.Equal(0, throwingLocalRepo.CallCount);
    }

    [Fact]
    public async Task PilotReaderNotifiesSessionExpiredOnUnauthorizedAndClearsLetters()
    {
        StubPilotClient pilotClient = new();
        SessionContext sessionContext = new();
        PilotSessionState pilotState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test/"),
            sessionContext,
            _ => pilotClient);
        await pilotState.LoginAsync(new Uri("https://staging.example.test/"), "principal", "Pass123!");
        pilotClient.SetDestination(CycleCodes.Collegial, "2026/2027");

        bool sessionExpired = false;
        pilotState.SessionExpired += () => sessionExpired = true;

        using StubHttpMessageHandler handler = new(_ =>
        {
            ApiErrorResponse err = new("UNAUTHENTICATED", "Token expired.", "Authentication", "trace-1");
            return new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(JsonSerializer.Serialize(err, JsonOptions), Encoding.UTF8, "application/json"),
            };
        });

        using PilotCorrespondenceReader reader = new(
            pilotState,
            baseUri => new HttpClient(handler) { BaseAddress = baseUri });

        using CorrespondenceViewModel vm = new(
            null!,
            new RecordingErrorSink(),
            schoolYears: new StubYearProvider("2026/2027"),
            cycles: new StubCycleProvider(CycleCodes.Collegial),
            cycleCode: CycleCodes.Collegial,
            clock: new FakeTimeProvider(FixedNow),
            pilotSession: pilotState,
            pilotReader: reader);

        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(() => vm.ActivateAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, ex.StatusCode);
        Assert.True(sessionExpired);
        Assert.False(pilotState.IsAuthenticated);
        Assert.Empty(vm.Letters);
    }

    [Fact]
    public async Task LocalModeRemainsIntactWhenPilotSessionIsDisabled()
    {
        SessionContext sessionContext = new();
        PilotSessionState disabledPilot = new(
            new ServerPilotOptions(Enabled: false),
            sessionContext);

        FakeLocalCorrespondenceRepo repo = new();
        repo.Rows.Add(new CorrespondenceLetterDto(
            7, 1, "M99", "تلميذ محلي", "1AC-1", "convocation",
            new DateOnly(2026, 11, 20), 5, "2026/2027", CycleCodes.Collegial, false));

        CorrespondenceService service = new(
            repo,
            new ThrowingStudentResolver(),
            new StubUnitOfWork(),
            new StubActorProvider(CycleCodes.Collegial));

        using CorrespondenceViewModel vm = new(
            service,
            new RecordingErrorSink(),
            schoolYears: new StubYearProvider("2026/2027"),
            cycles: new StubCycleProvider(CycleCodes.Collegial),
            cycleCode: CycleCodes.Collegial,
            clock: new FakeTimeProvider(FixedNow),
            pilotSession: disabledPilot);

        Assert.False(vm.IsPilotMode);
        Assert.False(vm.IsReadOnly);
        Assert.False(vm.IsHistoryExpanded);

        await vm.ActivateAsync();

        Assert.Single(vm.Letters);
        Assert.Equal("M99", vm.Letters[0].StudentCode);
        Assert.True(vm.MarkPrintedCommand.CanExecute(7L));
    }

    [Fact]
    public async Task CorrespondenceViewRendersReadOnlyPilotHistoryWithDisabledWriteButtons()
    {
        StubPilotClient pilotClient = new();
        SessionContext sessionContext = new();
        PilotSessionState pilotState = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: "https://staging.example.test/"),
            sessionContext,
            _ => pilotClient);
        await pilotState.LoginAsync(new Uri("https://staging.example.test/"), "principal", "Pass123!");
        pilotClient.SetDestination(CycleCodes.Collegial, "2026/2027");

        CorrespondenceListResponse payload = new(
            CycleCodes.Collegial,
            "2026/2027",
            [
                new CorrespondenceLetterSummaryDto(
                    15,
                    "M101",
                    "آية الإدريسي",
                    "1AC-2",
                    AbsenceCorrespondenceTypes.Reminder,
                    new DateOnly(2026, 12, 4),
                    6,
                    false),
            ]);
        using StubHttpMessageHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8, "application/json"),
        });
        using PilotCorrespondenceReader reader = new(
            pilotState,
            baseUri => new HttpClient(handler) { BaseAddress = baseUri });

        string themePath = Path.Combine(Path.GetTempPath(), $"pencil2-corr-ui-{Guid.NewGuid():N}.json");
        try
        {
            WpfTestApp.Run(() =>
            {
                ThemeManager themes = new(themePath);
                themes.SetTheme(AppTheme.Light);

                using CorrespondenceViewModel vm = new(
                    null!,
                    new RecordingErrorSink(),
                    schoolYears: new StubYearProvider("2026/2027"),
                    cycles: new StubCycleProvider(CycleCodes.Collegial),
                    cycleCode: CycleCodes.Collegial,
                    clock: new FakeTimeProvider(FixedNow),
                    pilotSession: pilotState,
                    pilotReader: reader);

                vm.ActivateAsync().GetAwaiter().GetResult();

                CorrespondenceView view = new() { DataContext = vm };
                Window window = new()
                {
                    Content = view,
                    Width = 1280,
                    Height = 800,
                    ShowInTaskbar = false,
                    Style = (Style)global::System.Windows.Application.Current.FindResource("Ui.Window"),
                };
                try
                {
                    window.Show();
                    window.UpdateLayout();

                    Expander historyExpander = Assert.Single(FindVisualChildren<Expander>(view));
                    Assert.True(historyExpander.IsExpanded);

                    Assert.Contains(FindVisualChildren<TextBlock>(view), tb => tb.Text == "آية الإدريسي");
                    Button markPrintedBtn = Assert.Single(
                        FindVisualChildren<Button>(view),
                        b => b.Content as string == "تعليم كمطبوعة");
                    Assert.True(markPrintedBtn.IsEnabled);

                    Button previewBtn = Assert.Single(
                        FindVisualChildren<Button>(view),
                        b => System.Windows.Automation.AutomationProperties.GetName(b) == "معاينة مراسلات المتغيبين");
                    // Shared header style (Ui.Button.PreviewPdf) supplies the label;
                    // print-plus-record stays the separate primary action below.
                    Assert.Equal("معاينة PDF", previewBtn.Content as string);
                    Assert.False(previewBtn.IsEnabled);

                    Button printBtn = Assert.Single(
                        FindVisualChildren<Button>(view),
                        b => System.Windows.Automation.AutomationProperties.GetName(b) == "طباعة وتسجيل مراسلات المتغيبين");
                    Assert.False(printBtn.IsEnabled);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            if (File.Exists(themePath))
            {
                File.Delete(themePath);
            }
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(Visual root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            if (child is Visual childVisual)
            {
                foreach (T nested in FindVisualChildren<T>(childVisual))
                {
                    yield return nested;
                }
            }
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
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
        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>>([(cycle, cycle, true, string.Empty)]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(cycle);
        public Task SetActiveAsync(string cycleCode, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubActorProvider(string cycleCode) : IActorProvider
    {
        public ActorContext Current { get; } = new(1, cycleCode, new HashSet<string> { Roles.Directeur }, "principal");
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class ThrowingCorrespondenceRepository : ICorrespondenceRepository
    {
        public int CallCount { get; private set; }

        public Task<IReadOnlyList<CorrespondenceLetterDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            CallCount++;
            throw new InvalidOperationException("Local correspondence repository must not be called in Pilot mode.");
        }

        public Task<IReadOnlyList<CorrespondenceLetterDto>> ListByStudentAsync(long studentId, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("Must not be called in Pilot mode.");

        public Task<long> InsertAsync(CorrespondenceLetter letter, CancellationToken ct = default) =>
            throw new InvalidOperationException("Must not be called in Pilot mode.");

        public Task<IReadOnlyList<CorrespondenceRecordYear>> ListRecordYearsByIdsAsync(
            IReadOnlyCollection<long> letterIds, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("Must not be called in Pilot mode.");

        public Task MarkPrintedAsync(
            long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("Must not be called in Pilot mode.");
    }

    private sealed class FakeLocalCorrespondenceRepo : ICorrespondenceRepository
    {
        public List<CorrespondenceLetterDto> Rows { get; } = [];

        public Task<IReadOnlyList<CorrespondenceLetterDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CorrespondenceLetterDto>>(Rows.Where(r => r.SchoolYear == schoolYear && r.CycleCode == cycleCode).ToList());

        public Task<IReadOnlyList<CorrespondenceLetterDto>> ListByStudentAsync(long studentId, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CorrespondenceLetterDto>>([]);

        public Task<long> InsertAsync(CorrespondenceLetter letter, CancellationToken ct = default) => Task.FromResult(1L);

        public Task<IReadOnlyList<CorrespondenceRecordYear>> ListRecordYearsByIdsAsync(
            IReadOnlyCollection<long> letterIds, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CorrespondenceRecordYear>>(
                Rows.Where(row => letterIds.Contains(row.Id) && row.CycleCode == cycleCode)
                    .Select(row => new CorrespondenceRecordYear(row.Id, row.SchoolYear))
                    .ToList());

        public Task MarkPrintedAsync(
            long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class ThrowingAbsenceRepository : IAbsenceRepository
    {
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("Local absence repository must not be called in Pilot mode.");

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<AbsenceAnalyticsDto> GetAnalyticsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(string schoolYear, string cycleCode, string? section, DateOnly? targetDate, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<ClassSessionStatus>> GetSessionStatusesAsync(string schoolYear, string cycleCode, string section, DateOnly sessionDate, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<int> SaveDailyAbsencesAsync(string schoolYear, string cycleCode, string section, DateOnly absenceDate, IReadOnlyList<AbsenceDay> dayRows, IReadOnlyList<string> deleteStudentCodes, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task SaveSessionStatusesAsync(string schoolYear, string cycleCode, string section, DateOnly sessionDate, IReadOnlyList<ClassSessionStatus> statuses, CancellationToken ct = default) => throw new InvalidOperationException();
    }

    private sealed class ThrowingStudentResolver : IAbsenceStudentResolver
    {
        public Task<AbsenceStudentOwner?> ResolveAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException();
        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(IReadOnlyList<(string StudentCode, string SchoolYear)> keys, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException();
        public Task<AbsenceStudentOwner?> FindByIdAsync(long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException();
    }

    private sealed class ThrowingStudentRepository : IStudentRepository
    {
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("Local student repository must not be called in Pilot mode.");

        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new InvalidOperationException();
    }

    private sealed class StubAbsenceDocumentOutput : IAbsenceDocumentOutput
    {
        public Task<PreviewAdmission> PreviewWeeklyAsync(WeeklyAbsenceSheetData sheet, CancellationToken ct = default) =>
            Task.FromResult(PreviewAdmission.Accepted);
        public Task<PreviewAdmission> PreviewWeeklyBatchAsync(IReadOnlyList<WeeklyAbsenceSheetData> sheets, CancellationToken ct = default) =>
            Task.FromResult(PreviewAdmission.Accepted);
        public Task<bool> PrintWeeklyAsync(WeeklyAbsenceSheetData sheet, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> PrintWeeklyBatchAsync(IReadOnlyList<WeeklyAbsenceSheetData> sheets, CancellationToken ct = default) =>
            Task.FromResult(false);
        public Task<PreviewAdmission> PreviewCorrespondenceAsync(AbsenceCorrespondenceDocumentData batch, CancellationToken ct = default) =>
            Task.FromResult(PreviewAdmission.Accepted);
        public Task<bool> PrintCorrespondenceAsync(AbsenceCorrespondenceDocumentData batch, CancellationToken ct = default) => Task.FromResult(false);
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
                new SessionInfoDto(
                    1,
                    request.UserName,
                    $"{request.UserName}@school.ma",
                    Roles.Directeur,
                    false,
                    [CycleCodes.Collegial, CycleCodes.Qualifiant],
                    "2026/2027",
                    1)));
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
}
