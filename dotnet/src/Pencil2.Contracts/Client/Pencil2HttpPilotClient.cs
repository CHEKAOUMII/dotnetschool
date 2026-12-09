using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Pencil2.Application.Absences;
using Pencil2.Application.Grades;
using Pencil2.Application.Staff;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;

namespace Pencil2.Contracts.Client;

/// <summary>Default <see cref="IPencil2PilotClient"/> backed by <see cref="HttpClient"/>.</summary>
public sealed class Pencil2HttpPilotClient : IPencil2PilotClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly object _scopeSync = new();
    private string? _activeCycleCode;
    private string? _selectedSchoolYear;
    private long _lastObservedConfigVersion;

    public Pencil2HttpPilotClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public string? SessionToken { get; set; }

    public string? ActiveCycleCode
    {
        get { lock (_scopeSync) { return _activeCycleCode; } }
        set { lock (_scopeSync) { _activeCycleCode = value; } }
    }

    public string? SelectedSchoolYear
    {
        get { lock (_scopeSync) { return _selectedSchoolYear; } }
        set { lock (_scopeSync) { _selectedSchoolYear = value; } }
    }

    public void SetDestination(string? cycleCode, string? schoolYear)
    {
        lock (_scopeSync)
        {
            _activeCycleCode = cycleCode;
            _selectedSchoolYear = schoolYear;
        }
    }

    public string AppVersion { get; set; } = "0.1.0";

    public long LastObservedConfigVersion => Volatile.Read(ref _lastObservedConfigVersion);

    public event Action<long>? ConfigVersionChanged;

    public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) =>
        SendGetAsync<HealthStatusResponse>("/healthz", ct);

    public async Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        LoginResponse response = await SendWithBodyAsync<LoginRequest, LoginResponse>(
            HttpMethod.Post,
            "/api/v1/auth/login",
            request,
            operationId: null,
            ct).ConfigureAwait(false);
        SessionToken = response.SessionToken;
        return response;
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        await SendWithoutBodyAsync(HttpMethod.Post, "/api/v1/auth/logout", ct).ConfigureAwait(false);
        SessionToken = null;
    }

    public Task<SessionInfoDto> GetMeAsync(CancellationToken ct = default) =>
        SendGetAsync<SessionInfoDto>("/api/v1/auth/me", ct, includeDestination: false);

    public Task<StudentListResponse> ListStudentsAsync(StudentListRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SchoolYear);
        return SendWithBodyAsync<StudentListRequest, StudentListResponse>(
            HttpMethod.Post,
            "/api/v1/roster/students/list",
            request,
            operationId: null,
            ct);
    }

    public Task<StudentSearchResponse> SearchStudentsAsync(StudentSearchRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SchoolYear);
        return SendWithBodyAsync<StudentSearchRequest, StudentSearchResponse>(
            HttpMethod.Post,
            "/api/v1/roster/students/search",
            request,
            operationId: null,
            ct);
    }

    public Task<DailyAbsencesScreenResponse> GetDailyAbsencesScreenAsync(
        string schoolYear,
        string section,
        DateOnly absenceDate,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(section);

        string dateText = absenceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string path =
            $"/api/v1/absences/daily-screen?schoolYear={Uri.EscapeDataString(schoolYear)}&section={Uri.EscapeDataString(section)}&date={Uri.EscapeDataString(dateText)}";
        return SendGetAsync<DailyAbsencesScreenResponse>(path, ct);
    }

    public Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(
        SaveDailyAbsencesRequest request,
        string? operationId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string resolvedOperationId = string.IsNullOrWhiteSpace(operationId)
            ? Guid.NewGuid().ToString("N")
            : operationId.Trim();

        return SendWithBodyAsync<SaveDailyAbsencesRequest, SaveDailyAbsencesResponse>(
            HttpMethod.Post,
            "/api/v1/absences/daily-save",
            request,
            resolvedOperationId,
            ct);
    }

    public Task<HistoricalAbsenceSnapshotDto> GetHistoricalAbsenceSnapshotAsync(
        long studentId, string schoolYear, DateOnly absenceDate, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(studentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        string id = studentId.ToString(CultureInfo.InvariantCulture);
        string date = absenceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string path = $"/api/v1/absences/historical-snapshot?studentId={id}&schoolYear={Uri.EscapeDataString(schoolYear)}&date={date}";
        return SendGetAsync<HistoricalAbsenceSnapshotDto>(path, ct);
    }

    public Task<HistoricalAbsenceCorrectResponse> CorrectHistoricalAbsenceAsync(
        HistoricalAbsenceCorrectRequest request,
        string? operationId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string resolvedOperationId = string.IsNullOrWhiteSpace(operationId)
            ? Guid.NewGuid().ToString("N")
            : operationId.Trim();

        return SendWithBodyAsync<HistoricalAbsenceCorrectRequest, HistoricalAbsenceCorrectResponse>(
            HttpMethod.Post,
            "/api/v1/absences/historical-correct",
            request,
            resolvedOperationId,
            ct);
    }

    public Task<AbsenceAnalyticsResponse> GetAbsenceAnalyticsAsync(
        string schoolYear,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        string path = $"/api/v1/absences/analytics?schoolYear={Uri.EscapeDataString(schoolYear)}";
        return SendGetAsync<AbsenceAnalyticsResponse>(path, ct);
    }

    public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(
        CorrectionPrepareRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendWithBodyAsync<CorrectionPrepareRequest, CorrectionPrepareResponse>(
            HttpMethod.Post,
            "/api/v1/corrections/prepare",
            request,
            operationId: null,
            ct);
    }

    public Task<CalendarYearsOverviewResponse> GetCalendarYearsAsync(CancellationToken ct = default) =>
        SendGetAsync<CalendarYearsOverviewResponse>("/api/v1/calendar/years", ct);

    public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default) =>
        SendGetAsync<SettingsBootstrapResponse>("/api/v1/settings/bootstrap", ct);

    public Task<SchoolIdentityResponse> GetSchoolIdentityAsync(CancellationToken ct = default) =>
        SendGetAsync<SchoolIdentityResponse>("/api/v1/settings/school-identity", ct);

    public Task<SchoolIdentityResponse> SaveSchoolIdentityAsync(
        SchoolIdentityUpdateRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<SchoolIdentityUpdateRequest, SchoolIdentityResponse>(
            HttpMethod.Put, "/api/v1/settings/school-identity", request, operationId, ct);

    public Task<ContinuousAssessmentMarksCatalog> GetContinuousAssessmentCatalogAsync(
        string schoolYear, string? section, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        string path = "/api/v1/grades/marks/catalog?schoolYear=" + Uri.EscapeDataString(schoolYear);
        if (!string.IsNullOrWhiteSpace(section))
        {
            path += "&section=" + Uri.EscapeDataString(section);
        }

        return SendGetAsync<ContinuousAssessmentMarksCatalog>(path, ct);
    }

    public Task<WeeklyAbsenceCatalogResponse> GetWeeklyAbsenceCatalogAsync(string schoolYear, CancellationToken ct = default) =>
        SendGetAsync<WeeklyAbsenceCatalogResponse>(
            "/api/v1/absences/weekly/catalog?schoolYear=" + Uri.EscapeDataString(schoolYear), ct);

    public Task<IReadOnlyList<AbsenceDto>> GetAnnualAbsenceRegisterAsync(string schoolYear, CancellationToken ct = default) =>
        SendGetAsync<IReadOnlyList<AbsenceDto>>(
            "/api/v1/absences/students/register?schoolYear=" + Uri.EscapeDataString(schoolYear), ct);

    public Task<WeeklyAbsenceSectionResponse> GetWeeklyAbsenceSectionAsync(
        string schoolYear, string section, DateOnly weekStart, CancellationToken ct = default) =>
        SendGetAsync<WeeklyAbsenceSectionResponse>(
            FormattableString.Invariant($"/api/v1/absences/weekly/section?schoolYear={Uri.EscapeDataString(schoolYear)}&section={Uri.EscapeDataString(section)}&weekStart={weekStart:yyyy-MM-dd}"), ct);

    public Task<ContinuousAssessmentMarksSheet> GetContinuousAssessmentSheetAsync(
        ContinuousAssessmentMarksRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string path = $"/api/v1/grades/marks/screen?schoolYear={Uri.EscapeDataString(request.SchoolYear)}"
            + $"&section={Uri.EscapeDataString(request.SectionKey)}&semester={Uri.EscapeDataString(request.Semester)}"
            + $"&subject={Uri.EscapeDataString(request.SubjectKey)}";
        return SendGetAsync<ContinuousAssessmentMarksSheet>(path, ct);
    }

    public Task<PeriodicGradeSheetOptions> GetPeriodicGradeSheetOptionsAsync(
        string schoolYear, CancellationToken ct = default) =>
        SendGetAsync<PeriodicGradeSheetOptions>(
            "/api/v1/grades/periodic-sheets/scope?schoolYear=" + Uri.EscapeDataString(schoolYear), ct);

    public Task<IReadOnlyList<StudentTransferRow>> GetStudentTransfersAsync(
        string year, MovementType direction, CancellationToken ct = default) =>
        SendGetAsync<IReadOnlyList<StudentTransferRow>>(
            $"/api/v1/students/transfers/register?schoolYear={Uri.EscapeDataString(year)}&direction={direction}", ct);

    public Task<int> LinkStudentTransfersAsync(StudentTransferLinkRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<StudentTransferLinkRequest, int>(HttpMethod.Post, "/api/v1/students/transfers/link", request, operationId, ct);

    public Task<bool> SaveStudentTransferDocumentsAsync(StudentTransferDocumentsRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<StudentTransferDocumentsRequest, bool>(HttpMethod.Put, "/api/v1/students/transfers/documents", request, operationId, ct);

    public Task<SchoolFileCorrespondenceRegister> GetSchoolFileRegisterAsync(
        string year, MovementType direction, CancellationToken ct = default) =>
        SendGetAsync<SchoolFileCorrespondenceRegister>(
            $"/api/v1/correspondence/school-files/register?schoolYear={Uri.EscapeDataString(year)}&direction={direction}", ct);

    public Task<Guid> PrepareSchoolFileAsync(SchoolFileLetterRequest request,
        string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<SchoolFileLetterRequest, Guid>(
            HttpMethod.Post, "/api/v1/correspondence/school-files/prepare", request, operationId, ct);

    public Task<bool> AdoptSchoolFileAsync(SchoolFileAdoptionRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<SchoolFileAdoptionRequest, bool>(HttpMethod.Post, "/api/v1/correspondence/school-files/adopt", request, operationId, ct);

    public Task<SchoolFileCorrectionResult> CorrectSchoolFileAsync(
        SchoolFileCorrectionRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<SchoolFileCorrectionRequest, SchoolFileCorrectionResult>(
            HttpMethod.Post, "/api/v1/correspondence/school-files/correct", request, operationId, ct);

    public Task<bool> DispatchSchoolFileAsync(SchoolFileDispatchRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<SchoolFileDispatchRequest, bool>(HttpMethod.Post, "/api/v1/correspondence/school-files/dispatch", request, operationId, ct);

    public Task<bool> ReceiveSchoolFileAsync(SchoolFileReceiptRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<SchoolFileReceiptRequest, bool>(HttpMethod.Post, "/api/v1/correspondence/school-files/receive", request, operationId, ct);

    public Task<InspectorPage> QueryInspectorsAsync(InspectorFilter filter, CancellationToken ct = default) =>
        SendWithBodyAsync<InspectorFilter, InspectorPage>(HttpMethod.Post, "/api/v1/staff/inspectors/query", filter, operationId: null, ct);

    public Task<IReadOnlyList<UserAdminDto>> GetUserDirectoryAsync(CancellationToken ct = default) =>
        SendGetAsync<IReadOnlyList<UserAdminDto>>("/api/v1/admin/users", ct);

    public Task<bool> RecordStudentAccessOutputAsync(StudentAccessOutputNotice[] notices, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<StudentAccessOutputNotice[], bool>(HttpMethod.Post, "/api/v1/students/access-codes/output-audit", notices, operationId, ct);

    public Task<InspectorStats> GetInspectorStatsAsync(string year, CancellationToken ct = default) =>
        SendGetAsync<InspectorStats>("/api/v1/staff/inspectors/stats?schoolYear=" + Uri.EscapeDataString(year), ct);

    public Task<IReadOnlyList<string>> GetInspectorSpecialtiesAsync(string year, CancellationToken ct = default) =>
        SendGetAsync<IReadOnlyList<string>>("/api/v1/staff/inspectors/specialties?schoolYear=" + Uri.EscapeDataString(year), ct);

    public Task<InspectorSaveResult> SaveInspectorAsync(Inspector inspector, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<Inspector, InspectorSaveResult>(HttpMethod.Post, "/api/v1/staff/inspectors/save", inspector, operationId, ct);

    public Task<bool> RemoveInspectorAsync(InspectorRemoveRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<InspectorRemoveRequest, bool>(HttpMethod.Post, "/api/v1/staff/inspectors/remove", request, operationId, ct);

    public Task<PeriodicExamCountSuggestion> GetPeriodicExamCountSuggestionAsync(
        string schoolYear, string section, string? subject, CancellationToken ct = default)
    {
        string path = $"/api/v1/grades/periodic-sheets/exam-count?schoolYear={Uri.EscapeDataString(schoolYear)}"
            + $"&section={Uri.EscapeDataString(section)}&subject={Uri.EscapeDataString(subject ?? string.Empty)}";
        return SendGetAsync<PeriodicExamCountSuggestion>(path, ct);
    }

    public Task<PeriodicGradeSheetDocumentData> BuildPeriodicGradeSheetAsync(
        PeriodicGradeSheetRequest request, CancellationToken ct = default) =>
        SendWithBodyAsync<PeriodicGradeSheetRequest, PeriodicGradeSheetDocumentData>(
            HttpMethod.Post, "/api/v1/grades/periodic-sheets/screen", request, operationId: null, ct);

    public Task<ClassResultsScreenResponse> GetClassResultsAsync(
        ClassResultsQuery query, CancellationToken ct = default) =>
        SendWithBodyAsync<ClassResultsQuery, ClassResultsScreenResponse>(
            HttpMethod.Post, "/api/v1/grades/results/screen", query, operationId: null, ct);

    public Task<ExamPaperTrackingViewResult> GetExamPaperTrackingAsync(
        ExamPaperTrackingFilter filter, CancellationToken ct = default) =>
        SendWithBodyAsync<ExamPaperTrackingFilter, ExamPaperTrackingViewResult>(
            HttpMethod.Post, "/api/v1/grades/exam-paper-tracking/screen", filter, operationId: null, ct);

    public Task<ExamPaperReceiptMutationResult> RecordExamPaperReceiptAsync(
        RecordExamPaperReceiptRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<RecordExamPaperReceiptRequest, ExamPaperReceiptMutationResult>(
            HttpMethod.Post, "/api/v1/grades/exam-paper-tracking/record", request, operationId, ct);

    public Task<ExamPaperReceiptMutationResult> CorrectExamPaperReceiptAsync(
        CorrectExamPaperReceiptRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<CorrectExamPaperReceiptRequest, ExamPaperReceiptMutationResult>(
            HttpMethod.Post, "/api/v1/grades/exam-paper-tracking/correct", request, operationId, ct);

    public Task<T> GetStageRulesSectionAsync<T>(string section, string schoolYear, string? level = null,
        string? stream = null, int? limit = null, CancellationToken ct = default)
    {
        string path = $"/api/v1/settings/stage-rules/{Uri.EscapeDataString(section)}?schoolYear={Uri.EscapeDataString(schoolYear)}";
        if (level is not null)
        {
            path += "&level=" + Uri.EscapeDataString(level);
        }

        if (stream is not null)
        {
            path += "&stream=" + Uri.EscapeDataString(stream);
        }

        if (limit.HasValue)
        {
            path += "&limit=" + limit.Value.ToString(CultureInfo.InvariantCulture);
        }

        return SendGetAsync<T>(path, ct);
    }

    private async Task<TResponse> SendGetAsync<TResponse>(string relativePath, CancellationToken ct,
        bool includeDestination = true)
    {
        using HttpRequestMessage request = CreateRequest(HttpMethod.Get, relativePath, operationId: null, includeDestination);
        return await SendCoreAsync<TResponse>(request, ct).ConfigureAwait(false);
    }

    private async Task<TResponse> SendWithBodyAsync<TRequest, TResponse>(
        HttpMethod method,
        string relativePath,
        TRequest payload,
        string? operationId,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(method, relativePath, operationId);
        request.Content = JsonContent.Create(payload, options: JsonOptions);
        return await SendCoreAsync<TResponse>(request, ct).ConfigureAwait(false);
    }

    private async Task SendWithoutBodyAsync(HttpMethod method, string relativePath, CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(method, relativePath, operationId: null);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        ObserveConfigVersion(response);

        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }
    }

    private async Task<TResponse> SendCoreAsync<TResponse>(HttpRequestMessage request, CancellationToken ct)
    {
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        ObserveConfigVersion(response);

        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        TResponse? result = await response.Content.ReadFromJsonAsync<TResponse>(JsonOptions, ct).ConfigureAwait(false);
        return result ?? throw new Pencil2ApiException(
            response.StatusCode,
            "EMPTY_RESPONSE",
            "Server returned an empty JSON response.");
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath, string? operationId,
        bool includeDestination = true)
    {
        HttpRequestMessage request = new(method, new Uri(relativePath.TrimStart('/'), UriKind.Relative));
        AttachOptionalHeader(request, Pencil2HttpHeaders.SessionToken, SessionToken);
        if (includeDestination)
        {
            lock (_scopeSync)
            {
                AttachOptionalHeader(request, Pencil2HttpHeaders.CycleCode, _activeCycleCode);
                AttachOptionalHeader(request, Pencil2HttpHeaders.SchoolYear, _selectedSchoolYear);
            }
        }
        AttachOptionalHeader(request, Pencil2HttpHeaders.AppVersion, AppVersion);
        AttachOptionalHeader(request, Pencil2HttpHeaders.OperationId, operationId);
        return request;
    }

    private static void AttachOptionalHeader(HttpRequestMessage request, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            request.Headers.TryAddWithoutValidation(name, value.Trim());
        }
    }

    private void ObserveConfigVersion(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues(Pencil2HttpHeaders.ConfigVersion, out IEnumerable<string>? values))
        {
            return;
        }

        foreach (string rawValue in values)
        {
            if (!long.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long version))
            {
                continue;
            }

            while (true)
            {
                long observed = Volatile.Read(ref _lastObservedConfigVersion);
                if (version == observed)
                {
                    break;
                }

                if (Interlocked.CompareExchange(ref _lastObservedConfigVersion, version, observed) == observed)
                {
                    ConfigVersionChanged?.Invoke(version);
                    break;
                }
            }
        }
    }

    private static async Task<Pencil2ApiException> CreateApiExceptionAsync(
        HttpResponseMessage response,
        CancellationToken ct)
    {
        string rawBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        string fallbackCode = "HTTP_" + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        string fallbackMessage = $"API request failed with status {(int)response.StatusCode}.";

        if (!string.IsNullOrWhiteSpace(rawBody))
        {
            try
            {
                ApiErrorResponse? apiError = JsonSerializer.Deserialize<ApiErrorResponse>(rawBody, JsonOptions);
                if (apiError is not null
                    && (!string.IsNullOrWhiteSpace(apiError.Code) || !string.IsNullOrWhiteSpace(apiError.Message)))
                {
                    string code = string.IsNullOrWhiteSpace(apiError.Code) ? fallbackCode : apiError.Code;
                    string message = (int)response.StatusCode >= 500 || string.IsNullOrWhiteSpace(apiError.Message)
                        ? fallbackMessage
                        : apiError.Message;
                    return new Pencil2ApiException(
                        response.StatusCode,
                        code,
                        message,
                        apiError.FailureKind,
                        apiError.TraceId);
                }
            }
            catch (JsonException)
            {
                // Reverse proxies can return arbitrary content instead of a structured API error.
            }
        }

        return new Pencil2ApiException(response.StatusCode, fallbackCode, fallbackMessage);
    }
}
