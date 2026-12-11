using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Pencil2.App.Common.Session;
using Pencil2.App.Grades;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Grades;

public sealed class GradeSheetOverviewViewModelTests
{
    [Fact]
    public async Task ActivationShowsRecordedScopeAndKeepsWritesResultsAndIssuanceDisabled()
    {
        var context = new SessionContext();
        context.SignIn(new SessionUser(1, "admin", null, "admin"));
        using var session = new AppSession(context, _ => Task.FromResult<IReadOnlyList<string>>([]));
        await session.InitializeAfterLoginAsync();
        await session.SetActiveSchoolYearAsync("2026/2027");

        var sheet = new GradesSheetOverviewResponse(
            CycleCodes.Collegial,
            "2026/2027",
            "1AC-1",
            1,
            [
                new GradeSheetRowDto(11, "STU-1AC-001", "تلميذ إعدادي أول", "الرياضيات", "c1", 16.5, false, false),
            ],
            TotalStudents: 2,
            RecordedMarksCount: 1);
        var client = new FakeGradeSheetOverviewClient
        {
            Scope = new GradeSheetOverviewScopeResponse(
                CycleCodes.Collegial,
                "2026/2027",
                [new GradeSheetSectionOptionDto("1AC-1", "1AC-1", 2)],
                [new GradeSheetSubjectOptionDto("MATH", "الرياضيات", 1)],
                [new GradeSheetSemesterOptionDto(1, "الدورة الأولى", 1)],
                sheet),
            Sheet = sheet,
        };

        using var vm = new GradeSheetOverviewViewModel(client, new RecordingErrorSink(), session, session);
        await vm.ActivateAsync();

        Assert.Equal("2026/2027", vm.SchoolYear);
        Assert.Equal("سنة البيانات 2026/2027", vm.SchoolYearLabel);
        Assert.Equal(CycleCodes.Collegial, vm.CycleCode);
        Assert.Equal("الثانوي الإعدادي", vm.CycleLabel);
        Assert.Equal("1AC-1", vm.SelectedSection);
        Assert.Equal("1", vm.SelectedSemester);
        Assert.Equal(GradeSheetOverviewViewModel.AllSubjectsValue, vm.SelectedSubject);
        Assert.Equal(["1AC-1"], vm.SectionOptions.Select(option => option.Value).ToArray());
        Assert.DoesNotContain(vm.SectionOptions, option => option.Value == "2BAC-1");
        Assert.Equal(["*", "MATH"], vm.SubjectOptions.Select(option => option.Value).ToArray());
        Assert.Equal("الدورة الأولى", Assert.Single(vm.SemesterOptions).LabelAr);
        Assert.Equal(0, client.OverviewCalls);
        GradeSheetOverviewRow row = Assert.Single(vm.OverviewRows);
        Assert.Equal("STU-1AC-001", row.StudentCode);
        Assert.Equal("تلميذ إعدادي أول", row.StudentName);
        Assert.Equal("الرياضيات", row.SubjectName);
        Assert.Equal("c1", row.AssessmentKey);
        Assert.Equal(16.5, row.Score);
        Assert.Equal("16.5", row.ScoreText);
        Assert.Equal(2, vm.TotalStudents);
        Assert.Equal(1, vm.RecordedMarksCount);
        Assert.True(vm.HasLoadedCurrentScope);
        Assert.True(vm.IsReadOnly);
        Assert.False(vm.SupportsWrites);
        Assert.False(vm.SupportsResults);
        Assert.False(vm.SupportsIssuance);
        Assert.False(vm.CanSave);
        Assert.False(vm.CanIssueResults);
        Assert.False(vm.CanOpenResults);
        Assert.False(vm.SaveCommand.CanExecute(null));
        Assert.False(vm.IssueResultsCommand.CanExecute(null));
        Assert.False(vm.OpenResultsCommand.CanExecute(null));

        vm.SelectedSubject = "MATH";
        await vm.LoadAsync();

        Assert.Equal(1, client.OverviewCalls);
        Assert.Equal("2026/2027", client.LastYear);
        Assert.Equal("1AC-1", client.LastSection);
        Assert.Equal(1, client.LastSemester);
        Assert.Equal("MATH", client.LastSubject);
        Assert.False(vm.CanSave);
    }

    [Fact]
    public async Task MultipleSectionsWaitForARealFilterBeforeReadingTheSheet()
    {
        var client = new FakeGradeSheetOverviewClient
        {
            Scope = new GradeSheetOverviewScopeResponse(
                CycleCodes.Collegial,
                "2026/2027",
                [
                    new GradeSheetSectionOptionDto("1AC-1", "1AC-1", 2),
                    new GradeSheetSectionOptionDto("1AC-2", "1AC-2", 1),
                ],
                [new GradeSheetSubjectOptionDto("MATH", "الرياضيات", 1)],
                [new GradeSheetSemesterOptionDto(1, "الدورة الأولى", 1)],
                DefaultSheet: null),
            Sheet = new GradesSheetOverviewResponse(
                CycleCodes.Collegial,
                "2026/2027",
                "1AC-2",
                1,
                [new GradeSheetRowDto(4, "STU-1AC-002", "تلميذ إعدادي ثان", "الرياضيات", "c1", 12, false, false)],
                1,
                1),
        };
        var context = new SessionContext();
        context.SignIn(new SessionUser(1, "admin", null, "admin"));
        using var session = new AppSession(context, _ => Task.FromResult<IReadOnlyList<string>>([]));
        await session.InitializeAfterLoginAsync();
        await session.SetActiveSchoolYearAsync("2026/2027");
        using var vm = new GradeSheetOverviewViewModel(client, new RecordingErrorSink(), session, session);

        await vm.ActivateAsync();

        Assert.Null(vm.SelectedSection);
        Assert.Equal("1", vm.SelectedSemester);
        Assert.Equal(0, client.OverviewCalls);
        Assert.Empty(vm.OverviewRows);
        Assert.False(vm.CanLoad);

        vm.SelectedSection = "1AC-2";
        await vm.LoadAsync();

        Assert.Equal(1, client.OverviewCalls);
        Assert.Null(client.LastSubject);
        Assert.Equal("1AC-2", client.LastSection);
        Assert.Equal("12", Assert.Single(vm.OverviewRows).ScoreText);
        Assert.False(vm.SaveCommand.CanExecute(null));
    }

    [Fact]
    public void ScoreTextUsesJustifiedAbsenceAndAbsenceMarkers()
    {
        GradeSheetOverviewRow justified = GradeSheetOverviewRow.FromDto(
            new GradeSheetRowDto(1, "S1", "اسم", "الرياضيات", " ", null, true, true));
        GradeSheetOverviewRow absent = GradeSheetOverviewRow.FromDto(
            new GradeSheetRowDto(2, "S2", "اسم", "الرياضيات", "", null, true, false));

        Assert.Equal(GradeValues.AveragePlaceholder, justified.AssessmentKey);
        Assert.Equal("غياب مبرر", justified.ScoreText);
        Assert.Equal("غائب", absent.ScoreText);
    }

    [Fact]
    public void PilotPageHookKeepsResultsAndIssuanceOffTheOverviewPage()
    {
        Assert.Equal("grades-sheets", PilotGradeSheetCapabilities.OverviewPageId);
        Assert.False(PilotGradeSheetCapabilities.WritesSupported);
        Assert.False(PilotGradeSheetCapabilities.ResultsSupported);
        Assert.False(PilotGradeSheetCapabilities.IssuanceSupported);

        var navigation = new RecordingNavigation();
        var vm = new GradeSheetOverviewViewModel(new FakeGradeSheetOverviewClient(), new RecordingErrorSink());
        GradeSheetOverviewPage.RegisterNavigation(navigation, () => vm);

        Assert.Equal(PilotGradeSheetCapabilities.OverviewPageId, navigation.PageId);
        Assert.Same(vm, navigation.Factory!.Invoke());
    }

    private sealed class FakeGradeSheetOverviewClient : IGradeSheetOverviewClient
    {
        public GradeSheetOverviewScopeResponse Scope { get; set; } = new(
            CycleCodes.Collegial,
            "2026/2027",
            [],
            [],
            [],
            null);

        public GradesSheetOverviewResponse Sheet { get; set; } = new(
            CycleCodes.Collegial,
            "2026/2027",
            "1AC-1",
            1,
            [],
            0,
            0);

        public int OverviewCalls { get; private set; }

        public string? LastYear { get; private set; }

        public string? LastSection { get; private set; }

        public int LastSemester { get; private set; }

        public string? LastSubject { get; private set; }

        public Task<GradeSheetOverviewScopeResponse> GetScopeAsync(string schoolYear, CancellationToken ct = default)
        {
            LastYear = schoolYear;
            return Task.FromResult(Scope);
        }

        public Task<GradesSheetOverviewResponse> GetOverviewAsync(
            string schoolYear,
            string section,
            int semester,
            string? subject,
            CancellationToken ct = default)
        {
            OverviewCalls++;
            LastYear = schoolYear;
            LastSection = section;
            LastSemester = semester;
            LastSubject = subject;
            return Task.FromResult(Sheet);
        }
    }

    private sealed class RecordingNavigation : INavigationService
    {
        public string? PageId { get; private set; }

        public Func<object>? Factory { get; private set; }

        public string? CurrentPageId => null;

        public object? CurrentViewModel => null;

        public IReadOnlyCollection<string> RegisteredPageIds => [];

        public event EventHandler<string>? Navigated
        {
            add { }
            remove { }
        }

        public void RegisterFactory(string pageId, Func<object> viewModelFactory)
        {
            PageId = pageId;
            Factory = viewModelFactory;
        }

        public Task<bool> CanLeaveAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> NavigateAsync(string pageId, CancellationToken ct = default) => Task.FromResult(false);
    }
}

public sealed class GradeSheetOverviewHttpClientTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task GetOverviewSendsScopeHeadersAndOmitsAnEmptySubject()
    {
        var handler = new RecordingHandler(_ => JsonResponse(SampleSheet()));
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") };
        var client = new GradeSheetOverviewHttpClient(http);
        var scope = new GradeSheetOverviewCallScope("tok-1", CycleCodes.Collegial, "2026/2027", "1.2.3");

        GradesSheetOverviewResponse sheet = await client.GetOverviewAsync("2026/2027", "1AC-1", 1, null, scope);

        Assert.Equal(16.5, Assert.Single(sheet.Rows).Score);
        Assert.Equal(HttpMethod.Get, handler.Method);
        Assert.Equal("/api/v1/grades/sheet-overview", handler.Path);
        Assert.Contains("schoolYear=2026%2F2027", handler.Query, StringComparison.Ordinal);
        Assert.Contains("section=1AC-1", handler.Query, StringComparison.Ordinal);
        Assert.Contains("semester=1", handler.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("subject=", handler.Query, StringComparison.Ordinal);
        Assert.Equal("tok-1", handler.Header(Pencil2HttpHeaders.SessionToken));
        Assert.Equal(CycleCodes.Collegial, handler.Header(Pencil2HttpHeaders.CycleCode));
        Assert.Equal("2026/2027", handler.Header(Pencil2HttpHeaders.SchoolYear));
        Assert.Equal("1.2.3", handler.Header(Pencil2HttpHeaders.AppVersion));
        Assert.Equal(9, client.LastObservedConfigVersion);
        Assert.True(client.HasObservedConfigVersion);
    }

    [Fact]
    public async Task GetScopeAndSubjectFilterUseTheGradeSheetRoutes()
    {
        var handler = new RecordingHandler(request =>
        {
            if (request.RequestUri?.AbsolutePath.EndsWith("/scope", StringComparison.Ordinal) == true)
            {
                return JsonResponse(new GradeSheetOverviewScopeResponse(
                    CycleCodes.Collegial,
                    "2026/2027",
                    [new GradeSheetSectionOptionDto("1AC-1", "1AC-1", 2)],
                    [],
                    [],
                    null));
            }

            return JsonResponse(SampleSheet());
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") };
        var client = new GradeSheetOverviewHttpClient(http);
        var scope = new GradeSheetOverviewCallScope("tok-1", CycleCodes.Collegial, "2026/2027", "1.2.3");

        GradeSheetOverviewScopeResponse catalog = await client.GetScopeAsync("2026/2027", scope);
        await client.GetOverviewAsync("2026/2027", "1AC-1", 2, "MATH", scope);

        Assert.Equal("1AC-1", Assert.Single(catalog.Sections).Code);
        Assert.Equal("/api/v1/grades/sheet-overview", handler.Path);
        Assert.Contains("semester=2", handler.Query, StringComparison.Ordinal);
        Assert.Contains("subject=MATH", handler.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailedOverviewPreservesTheServerErrorCode()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(
                """{"code":"SECTION_REQUIRED","message":"The section query parameter is required.","failureKind":"Validation"}""",
                Encoding.UTF8,
                "application/json"),
        });
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") };
        var client = new GradeSheetOverviewHttpClient(http);

        Pencil2ApiException ex = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.GetOverviewAsync(
                "2026/2027",
                "1AC-1",
                1,
                null,
                new GradeSheetOverviewCallScope("tok", CycleCodes.Collegial, "2026/2027", "1.2.3")));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("SECTION_REQUIRED", ex.ErrorCode);
    }

    private static GradesSheetOverviewResponse SampleSheet() => new(
        CycleCodes.Collegial,
        "2026/2027",
        "1AC-1",
        1,
        [new GradeSheetRowDto(11, "STU-1AC-001", "تلميذ إعدادي أول", "الرياضيات", "c1", 16.5, false, false)],
        2,
        1);

    private static HttpResponseMessage JsonResponse<T>(T value)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(value, JsonOptions), Encoding.UTF8, "application/json"),
        };
        response.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.ConfigVersion, "9");
        return response;
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }

        public string? Path { get; private set; }

        public string Query { get; private set; } = string.Empty;

        public string? Header(string name) =>
            _headers.TryGetValue(name, out string? value) ? value : null;

        private readonly Dictionary<string, string> _headers = new(StringComparer.OrdinalIgnoreCase);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Path = request.RequestUri?.AbsolutePath;
            Query = request.RequestUri?.Query ?? string.Empty;
            _headers.Clear();
            foreach (KeyValuePair<string, IEnumerable<string>> header in request.Headers)
            {
                _headers[header.Key] = header.Value.FirstOrDefault() ?? string.Empty;
            }

            return Task.FromResult(responder(request));
        }
    }
}
