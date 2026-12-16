using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Pencil2.Application.Absences;
using Pencil2.Application.Grades;
using Pencil2.Application.Staff;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;

namespace Pencil2.Contracts.Client;

/// <summary>Default <see cref="IPencil2PilotClient"/> backed by <see cref="HttpClient"/>.</summary>
public sealed class Pencil2HttpPilotClient : IPencil2PilotClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly Lock _scopeSync = new();
    private string? _activeCycleCode;
    private string? _selectedSchoolYear;
    private string? _schoolCode;
    private string? _officeBinding;
    private readonly ConfigVersionTracker _configVersions = new();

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

    /// <summary>
    /// Normalized tenant login code sent as <c>X-School-Code</c> on every request.
    /// Null in preserved single-school mode (header omitted).
    /// </summary>
    public string? SchoolCode
    {
        get { lock (_scopeSync) { return _schoolCode; } }
        set { lock (_scopeSync) { _schoolCode = value; } }
    }

    /// <summary>
    /// Bound workstation credential sent as <c>X-Office-Binding</c> on every request.
    /// Null when unbound or in single-school mode.
    /// </summary>
    public string? OfficeBinding
    {
        get { lock (_scopeSync) { return _officeBinding; } }
        set { lock (_scopeSync) { _officeBinding = value; } }
    }

    public void SetDestination(string? cycleCode, string? schoolYear)
    {
        lock (_scopeSync)
        {
            _activeCycleCode = cycleCode;
            _selectedSchoolYear = schoolYear;
        }
    }

    public static string CurrentAppVersion { get; } = typeof(Pencil2HttpPilotClient).Assembly.GetName().Version?.ToString(3) ?? "0.2.0";

    public string AppVersion { get; set; } = CurrentAppVersion;

    public long LastObservedConfigVersion => _configVersions.LastObservedConfigVersion;

    public event Action<long>? ConfigVersionChanged;

    public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) =>
        SendGetAsync<HealthStatusResponse>("/healthz", ct);

    public async Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        LoginResponse response = await RequestLoginAsync(request, ct).ConfigureAwait(false);
        SessionToken = response.SessionToken;
        return response;
    }

    public Task<LoginResponse> RequestLoginAsync(LoginRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendWithBodyAsync<LoginRequest, LoginResponse>(
            HttpMethod.Post,
            "/api/v1/auth/login",
            request,
            operationId: null,
            ct);
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        string? token = SessionToken;
        using HttpRequestMessage request = CreateRequest(HttpMethod.Post, "/api/v1/auth/logout", operationId: null);
        await SendWithoutBodyAsync(request, ct).ConfigureAwait(false);
        if (SessionToken == token)
        {
            SessionToken = null;
        }
    }

    public Task RevokeSessionAsync(string token, CancellationToken ct = default) =>
        RevokeSessionAsync(token, SchoolCode, OfficeBinding, ct);

    public Task RevokeSessionAsync(string token, string? schoolCode, CancellationToken ct) =>
        RevokeSessionAsync(token, schoolCode, OfficeBinding, ct);

    public async Task RevokeSessionAsync(string token, string? schoolCode, string? officeBinding, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("api/v1/auth/logout", UriKind.Relative));
        AttachOptionalHeader(request, Pencil2HttpHeaders.SessionToken, token);
        AttachOptionalHeader(request, Pencil2HttpHeaders.SchoolCode, schoolCode);
        AttachOptionalHeader(request, Pencil2HttpHeaders.OfficeBinding, officeBinding);
        AttachOptionalHeader(request, Pencil2HttpHeaders.AppVersion, AppVersion);
        await SendWithoutBodyAsync(request, ct).ConfigureAwait(false);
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

    public Task<DraftAccessResponse> GetDraftAccessAsync(DraftAccessRequest request, CancellationToken ct = default) =>
        SendWithBodyAsync<DraftAccessRequest, DraftAccessResponse>(
            HttpMethod.Post, "/api/v1/drafts/access", request, operationId: null, ct);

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
            request.SessionStatusChanges is null
                ? "/api/v1/absences/daily-save"
                : "/api/v1/absences/daily-save-checked",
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

    public Task<UserAdminDto?> GetUserByIdAsync(long userId, CancellationToken ct = default) =>
        SendGetOptionalAsync<UserAdminDto>(
            $"/api/v1/admin/users/{userId.ToString(CultureInfo.InvariantCulture)}", ct);

    public Task<UserAccountHistoryPage> GetUserHistoryAsync(
        long userId, int page = 1, int pageSize = UserAdminService.DefaultHistoryPageSize, CancellationToken ct = default) =>
        SendGetAsync<UserAccountHistoryPage>(
            $"/api/v1/admin/users/{userId.ToString(CultureInfo.InvariantCulture)}/history"
                + $"?page={page.ToString(CultureInfo.InvariantCulture)}"
                + $"&pageSize={pageSize.ToString(CultureInfo.InvariantCulture)}", ct);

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

    public Task<AgeRiskCohortSnapshot> GetAgeRiskCohortAsync(string schoolYear, CancellationToken ct = default) =>
        SendGetAsync<AgeRiskCohortSnapshot>(
            $"/api/v1/roster/students/age-risk?schoolYear={Uri.EscapeDataString(schoolYear)}", ct);

    public Task<RosterArchivePage> ListArchivedStudentsAsync(
        string schoolYear, RosterListScope scope, CancellationToken ct = default) =>
        SendGetAsync<RosterArchivePage>(
            $"/api/v1/roster/archive/students?schoolYear={Uri.EscapeDataString(schoolYear)}&scope={Uri.EscapeDataString(scope.ToString())}", ct);

    public Task<RosterArchivePage> ListArchivedTeachersAsync(
        string schoolYear, RosterListScope scope, CancellationToken ct = default) =>
        SendGetAsync<RosterArchivePage>(
            $"/api/v1/roster/archive/teachers?schoolYear={Uri.EscapeDataString(schoolYear)}&scope={Uri.EscapeDataString(scope.ToString())}", ct);

    public async Task<RosterArchiveCandidate?> FindArchivedStudentByCodeAsync(
        string code, string schoolYear, CancellationToken ct = default)
    {
        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Get,
            $"/api/v1/roster/archive/students/by-code?schoolYear={Uri.EscapeDataString(schoolYear)}&code={Uri.EscapeDataString(code)}",
            operationId: null);
        ConfigVersionRequestIdentity identity = ConfigVersionTracker.CaptureRequestIdentity(request);
        _configVersions.RegisterRequest(identity);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        ObserveConfigVersion(response, identity);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        return await response.Content.ReadFromJsonAsync<RosterArchiveCandidate>(JsonOptions, ct).ConfigureAwait(false);
    }

    public Task<RosterArchiveResult> ArchiveStudentAsync(
        RosterArchiveRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<RosterArchiveRequest, RosterArchiveResult>(
            HttpMethod.Post, "/api/v1/roster/archive/students", request, operationId, ct);

    public Task<RosterArchiveResult> ArchiveTeacherAsync(
        RosterArchiveRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<RosterArchiveRequest, RosterArchiveResult>(
            HttpMethod.Post, "/api/v1/roster/archive/teachers", request, operationId, ct);

    public Task<AnnualAbsenceMutationResponse> SaveAnnualAbsenceAsync(
        Absence row, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<Absence, AnnualAbsenceMutationResponse>(
            HttpMethod.Post, "/api/v1/absences/students/save", row, operationId, ct);

    public async Task<AnnualAbsenceMutationResponse> DeleteAnnualAbsenceAsync(
        long id, string schoolYear, string operationId, CancellationToken ct = default)
    {
        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Delete,
            $"/api/v1/absences/students/{id.ToString(CultureInfo.InvariantCulture)}?schoolYear={Uri.EscapeDataString(schoolYear)}",
            operationId);
        return await SendCoreAsync<AnnualAbsenceMutationResponse>(request, ct).ConfigureAwait(false);
    }

    public Task<AnnualAbsenceMutationResponse> DeleteAnnualAbsencesByYearAsync(
        string schoolYear, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<AnnualAbsenceDeleteYearRequest, AnnualAbsenceMutationResponse>(
            HttpMethod.Post, "/api/v1/absences/students/delete-year", new AnnualAbsenceDeleteYearRequest(schoolYear), operationId, ct);

    public Task<AdminCreateUserResponse> CreateUserAsync(
        CreateUserRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<CreateUserRequest, AdminCreateUserResponse>(
            HttpMethod.Post, "/api/v1/admin/users", request, operationId, ct);

    public Task<UserAdminDto> UpdateUserProfileAsync(
        long userId, UpdateUserProfileRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<UpdateUserProfileRequest, UserAdminDto>(
            HttpMethod.Put, $"/api/v1/admin/users/{userId.ToString(CultureInfo.InvariantCulture)}/profile",
            request, operationId, ct);

    public Task<UserAdminDto> SetUserRoleAsync(
        long userId, ChangeUserRoleRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<ChangeUserRoleRequest, UserAdminDto>(
            HttpMethod.Put, $"/api/v1/admin/users/{userId.ToString(CultureInfo.InvariantCulture)}/role",
            request, operationId, ct);

    public Task<UserAdminDto> SetUserDisabledAsync(
        long userId, SetUserDisabledRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<SetUserDisabledRequest, UserAdminDto>(
            HttpMethod.Put, $"/api/v1/admin/users/{userId.ToString(CultureInfo.InvariantCulture)}/disabled",
            request, operationId, ct);

    public Task<PasswordResetResult> ResetUserPasswordAsync(
        long userId, ResetUserPasswordRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<ResetUserPasswordRequest, PasswordResetResult>(
            HttpMethod.Post, $"/api/v1/admin/users/{userId.ToString(CultureInfo.InvariantCulture)}/reset-password",
            request, operationId, ct);

    public async Task<RevokeUserSessionsResponse> RevokeUserSessionsAsync(
        long userId, string operationId, CancellationToken ct = default)
    {
        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Post,
            $"/api/v1/admin/users/{userId.ToString(CultureInfo.InvariantCulture)}/revoke-sessions",
            operationId);
        return await SendCoreAsync<RevokeUserSessionsResponse>(request, ct).ConfigureAwait(false);
    }

    public Task<OfficeBindingDirectoryResponse> GetOfficeBindingsAsync(CancellationToken ct = default) =>
        SendGetAsync<OfficeBindingDirectoryResponse>("/api/v1/admin/office-bindings", ct, includeDestination: false);

    public Task<SuspendedOfficesResponse> GetSuspendedOfficesAsync(CancellationToken ct = default) =>
        SendGetAsync<SuspendedOfficesResponse>("/api/v1/admin/offices/suspended", ct, includeDestination: false);

    public Task<CreateOfficeEnrollmentResponse> ReapproveOfficeAsync(Guid bindingId, CancellationToken ct = default) =>
        SendWithBodyAsync<ReapproveOfficeRequest, CreateOfficeEnrollmentResponse>(HttpMethod.Post,
            $"/api/v1/admin/offices/{bindingId:D}/reapprove", new ReapproveOfficeRequest(), operationId: null, ct);

    public Task<CreateOfficeEnrollmentResponse> CreateOfficeEnrollmentAsync(
        CreateOfficeEnrollmentRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendWithBodyAsync<CreateOfficeEnrollmentRequest, CreateOfficeEnrollmentResponse>(
            HttpMethod.Post, "/api/v1/admin/office-bindings/enrollments", request, operationId: null, ct);
    }

    public async Task<RevokeOfficeBindingResponse> RevokeOfficeBindingAsync(
        Guid bindingId, string operationId, CancellationToken ct = default)
    {
        if (bindingId == Guid.Empty)
        {
            throw new ArgumentException("Binding id must not be empty.", nameof(bindingId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Post,
            $"/api/v1/admin/office-bindings/{bindingId:D}/revoke",
            operationId);
        return await SendCoreAsync<RevokeOfficeBindingResponse>(request, ct).ConfigureAwait(false);
    }

    public Task<SettingKeyValueDto> GetSettingValueAsync(string key, CancellationToken ct = default) =>
        SendGetAsync<SettingKeyValueDto>($"/api/v1/settings/kv/{Uri.EscapeDataString(key)}", ct, includeDestination: false);

    public Task<SettingKeyValueDto> SetSettingValueAsync(
        string key, string value, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<SettingKeyValueUpdateRequest, SettingKeyValueDto>(
            HttpMethod.Put, $"/api/v1/settings/kv/{Uri.EscapeDataString(key)}",
            new SettingKeyValueUpdateRequest(value), operationId, ct);

    public Task<RuleEditResult> UpsertCoefficientRuleAsync(
        UpsertCoefficientRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<UpsertCoefficientRequest, RuleEditResult>(
            HttpMethod.Post, "/api/v1/settings/stage-rules/coefficients/upsert", request, operationId, ct);

    public Task<RuleEditResult> UpsertExamCountRuleAsync(
        UpsertExamCountRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<UpsertExamCountRequest, RuleEditResult>(
            HttpMethod.Post, "/api/v1/settings/stage-rules/exam-counts/upsert", request, operationId, ct);

    public Task<RuleEditResult> UpsertWeightRuleAsync(
        UpsertWeightRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<UpsertWeightRequest, RuleEditResult>(
            HttpMethod.Post, "/api/v1/settings/stage-rules/weights/upsert", request, operationId, ct);

    public Task<RuleEditResult> ResetCoefficientRuleAsync(
        ResetCoefficientRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<ResetCoefficientRequest, RuleEditResult>(
            HttpMethod.Post, "/api/v1/settings/stage-rules/coefficients/reset", request, operationId, ct);

    public Task<RuleEditResult> ResetExamCountRuleAsync(
        ResetExamCountRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<ResetExamCountRequest, RuleEditResult>(
            HttpMethod.Post, "/api/v1/settings/stage-rules/exam-counts/reset", request, operationId, ct);

    public Task<RuleEditResult> ResetWeightRuleAsync(
        ResetWeightRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<ResetWeightRequest, RuleEditResult>(
            HttpMethod.Post, "/api/v1/settings/stage-rules/weights/reset", request, operationId, ct);

    public Task<RuleEditResult> UpdateLabelRuleAsync(
        UpdateLabelRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<UpdateLabelRequest, RuleEditResult>(
            HttpMethod.Post, "/api/v1/settings/stage-rules/labels/update", request, operationId, ct);

    public Task<RuleEditResult> ResetLabelRuleAsync(
        ResetLabelRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<ResetLabelRequest, RuleEditResult>(
            HttpMethod.Post, "/api/v1/settings/stage-rules/labels/reset", request, operationId, ct);

    public Task<StaffAttendancePage> QueryStaffAttendanceAsync(StaffAttendanceEntryFilter filter, CancellationToken ct = default) =>
        SendWithBodyAsync<StaffAttendanceEntryFilter, StaffAttendancePage>(
            HttpMethod.Post, "/api/v1/staff/attendance/query", filter, operationId: null, ct);

    public Task<StaffAttendanceMonthStats> GetStaffAttendanceStatsAsync(CancellationToken ct = default) =>
        SendGetAsync<StaffAttendanceMonthStats>("/api/v1/staff/attendance/stats", ct);

    public Task<IReadOnlyList<StaffTeacherOption>> GetStaffAttendanceTeacherOptionsAsync(string? subject, CancellationToken ct = default)
    {
        string path = string.IsNullOrWhiteSpace(subject)
            ? "/api/v1/staff/attendance/teacher-options"
            : $"/api/v1/staff/attendance/teacher-options?subject={Uri.EscapeDataString(subject.Trim())}";
        return SendGetAsync<IReadOnlyList<StaffTeacherOption>>(path, ct);
    }

    public Task<IReadOnlyList<string>> GetStaffAttendanceSubjectOptionsAsync(CancellationToken ct = default) =>
        SendGetAsync<IReadOnlyList<string>>("/api/v1/staff/attendance/subject-options", ct);

    public Task<bool> GetStaffAttendanceHasTimetableAsync(CancellationToken ct = default) =>
        SendGetAsync<bool>("/api/v1/staff/attendance/has-timetable", ct);

    public Task<IReadOnlyList<string>> GetStaffAttendanceAffectedSectionsAsync(
        StaffAttendanceScheduleQueryRequest request, CancellationToken ct = default) =>
        SendWithBodyAsync<StaffAttendanceScheduleQueryRequest, IReadOnlyList<string>>(
            HttpMethod.Post, "/api/v1/staff/attendance/affected-sections", request, operationId: null, ct);

    public Task<IReadOnlyList<string>> GetStaffAttendanceScheduleAsync(
        StaffAttendanceScheduleQueryRequest request, CancellationToken ct = default) =>
        SendWithBodyAsync<StaffAttendanceScheduleQueryRequest, IReadOnlyList<string>>(
            HttpMethod.Post, "/api/v1/staff/attendance/schedule", request, operationId: null, ct);

    public Task<IReadOnlyList<DateOnly>> GetStaffAttendanceSchedulableDatesAsync(
        StaffAttendanceRangeQueryRequest request, CancellationToken ct = default) =>
        SendWithBodyAsync<StaffAttendanceRangeQueryRequest, IReadOnlyList<DateOnly>>(
            HttpMethod.Post, "/api/v1/staff/attendance/schedulable-dates", request, operationId: null, ct);

    public Task<StaffAbsenceImpact> PreviewStaffAbsenceImpactAsync(
        StaffAttendanceRangeQueryRequest request, CancellationToken ct = default) =>
        SendWithBodyAsync<StaffAttendanceRangeQueryRequest, StaffAbsenceImpact>(
            HttpMethod.Post, "/api/v1/staff/attendance/impact", request, operationId: null, ct);

    public Task<StaffAttendanceSaveOutcome> SaveStaffAttendanceAsync(
        StaffAttendanceSaveRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<StaffAttendanceSaveRequest, StaffAttendanceSaveOutcome>(
            HttpMethod.Post, "/api/v1/staff/attendance/save", request, operationId, ct);

    public Task<bool> UpdateStaffAttendanceAsync(
        StaffAttendanceSaveRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<StaffAttendanceSaveRequest, bool>(
            HttpMethod.Put, "/api/v1/staff/attendance/update", request, operationId, ct);

    public async Task<bool> DeleteStaffAttendanceAsync(int id, string operationId, CancellationToken ct = default)
    {
        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Delete,
            $"/api/v1/staff/attendance/{id.ToString(CultureInfo.InvariantCulture)}",
            operationId);
        return await SendCoreAsync<bool>(request, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<Teacher>> ListTeachersRawAsync(string schoolYear, CancellationToken ct = default) =>
        SendGetAsync<IReadOnlyList<Teacher>>(
            $"/api/v1/teachers/manage/list?schoolYear={Uri.EscapeDataString(schoolYear)}", ct);

    public Task<IReadOnlyList<Teacher>> ListActiveTeachersForCycleAsync(string schoolYear, CancellationToken ct = default) =>
        SendGetAsync<IReadOnlyList<Teacher>>(
            $"/api/v1/teachers/manage/list-cycle?schoolYear={Uri.EscapeDataString(schoolYear)}", ct);

    public Task<Teacher?> FindTeacherByIdAsync(int id, CancellationToken ct = default) =>
        SendGetOptionalAsync<Teacher>($"/api/v1/teachers/manage/{id.ToString(CultureInfo.InvariantCulture)}", ct);

    public Task<TeacherAddResponse> AddTeacherAsync(Teacher teacher, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<Teacher, TeacherAddResponse>(
            HttpMethod.Post, "/api/v1/teachers/manage/add", teacher, operationId, ct);

    public Task<bool> UpdateTeacherAsync(TeacherUpdateRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<TeacherUpdateRequest, bool>(
            HttpMethod.Put, "/api/v1/teachers/manage/update", request, operationId, ct);

    public async Task<bool> SoftDeleteTeacherAsync(int id, string operationId, CancellationToken ct = default)
    {
        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Delete,
            $"/api/v1/teachers/manage/{id.ToString(CultureInfo.InvariantCulture)}",
            operationId);
        return await SendCoreAsync<bool>(request, ct).ConfigureAwait(false);
    }

    public Task<TeacherDeleteYearResponse> SoftDeleteTeachersByYearAsync(
        string schoolYear, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<TeacherDeleteYearRequest, TeacherDeleteYearResponse>(
            HttpMethod.Post, "/api/v1/teachers/manage/delete-year", new TeacherDeleteYearRequest(schoolYear), operationId, ct);

    public Task<IReadOnlyList<TeacherRosterSection>> ListTeacherRosterSectionsAsync(string schoolYear, CancellationToken ct = default) =>
        SendGetAsync<IReadOnlyList<TeacherRosterSection>>(
            $"/api/v1/teachers/manage/roster-sections?schoolYear={Uri.EscapeDataString(schoolYear)}", ct);

    public Task<TeacherProfileDetailsSnapshot?> GetTeacherProfileDetailsAsync(
        int teacherId, string schoolYear, CancellationToken ct = default) =>
        SendGetOptionalAsync<TeacherProfileDetailsSnapshot>(
            $"/api/v1/teachers/manage/profile/{teacherId.ToString(CultureInfo.InvariantCulture)}?schoolYear={Uri.EscapeDataString(schoolYear)}", ct);

    public Task<TeacherProfileDetailsSnapshot> SaveTeacherProfileDetailsAsync(
        TeacherProfileSaveRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<TeacherProfileSaveRequest, TeacherProfileDetailsSnapshot>(
            HttpMethod.Put, "/api/v1/teachers/manage/profile", request, operationId, ct);

    public Task<IReadOnlyList<TeacherCycleAffiliation>> ListTeacherAffiliationsAsync(
        int teacherId, string schoolYear, CancellationToken ct = default) =>
        SendGetAsync<IReadOnlyList<TeacherCycleAffiliation>>(
            $"/api/v1/teachers/manage/affiliations/{teacherId.ToString(CultureInfo.InvariantCulture)}?schoolYear={Uri.EscapeDataString(schoolYear)}", ct);

    public Task<TeacherCycleAffiliation?> FindTeacherAffiliationAsync(
        int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
        SendGetOptionalAsync<TeacherCycleAffiliation>(
            $"/api/v1/teachers/manage/affiliations/find?teacherId={teacherId.ToString(CultureInfo.InvariantCulture)}&schoolYear={Uri.EscapeDataString(schoolYear)}&cycleCode={Uri.EscapeDataString(cycleCode)}", ct);

    public Task<AffiliationCycleStatusResponse> GetAffiliationCycleStatusAsync(string cycleCode, CancellationToken ct = default) =>
        SendGetAsync<AffiliationCycleStatusResponse>(
            $"/api/v1/teachers/manage/affiliations/cycle-status?cycleCode={Uri.EscapeDataString(cycleCode)}", ct, includeDestination: false);

    public Task<bool> UpsertTeacherAffiliationAsync(
        TeacherCycleAffiliation affiliation, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<TeacherCycleAffiliation, bool>(
            HttpMethod.Post, "/api/v1/teachers/manage/affiliations/upsert", affiliation, operationId, ct);

    public async Task<bool> DeleteManualTeacherAffiliationAsync(
        int teacherId, string schoolYear, string cycleCode, string operationId, CancellationToken ct = default)
    {
        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Delete,
            $"/api/v1/teachers/manage/affiliations?teacherId={teacherId.ToString(CultureInfo.InvariantCulture)}&schoolYear={Uri.EscapeDataString(schoolYear)}&cycleCode={Uri.EscapeDataString(cycleCode)}",
            operationId);
        return await SendCoreAsync<bool>(request, ct).ConfigureAwait(false);
    }

    public Task<bool> AuditTeacherAffiliationAsync(AffiliationAuditRequest request, CancellationToken ct = default) =>
        SendWithBodyAsync<AffiliationAuditRequest, bool>(
            HttpMethod.Post, "/api/v1/teachers/manage/affiliations/audit", request, operationId: null, ct);

    public Task<IReadOnlyList<AssignmentReviewRow>> ListTeacherAssignmentsAsync(
        int teacherId, string schoolYear, CancellationToken ct = default) =>
        SendGetAsync<IReadOnlyList<AssignmentReviewRow>>(
            $"/api/v1/teachers/manage/assignments/teacher/{teacherId.ToString(CultureInfo.InvariantCulture)}?schoolYear={Uri.EscapeDataString(schoolYear)}", ct);

    public Task<IReadOnlyList<AssignmentReviewRow>> ListAssignmentReviewQueueAsync(string schoolYear, CancellationToken ct = default) =>
        SendGetAsync<IReadOnlyList<AssignmentReviewRow>>(
            $"/api/v1/teachers/manage/assignments/queue?schoolYear={Uri.EscapeDataString(schoolYear)}", ct);

    public Task<AssignmentReviewRow?> FindAssignmentReviewAsync(int id, CancellationToken ct = default) =>
        SendGetOptionalAsync<AssignmentReviewRow>(
            $"/api/v1/teachers/manage/assignments/{id.ToString(CultureInfo.InvariantCulture)}", ct);

    public Task<bool> UpdateAssignmentDecisionAsync(
        AssignmentUpdateDecisionRequest request, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<AssignmentUpdateDecisionRequest, bool>(
            HttpMethod.Put, "/api/v1/teachers/manage/assignments/decision", request, operationId, ct);

    public Task<AssignmentAddSuggestionsResponse> AddAssignmentSuggestionsAsync(
        IReadOnlyList<TeacherTeachingAssignment> suggestions, string operationId, CancellationToken ct = default) =>
        SendWithBodyAsync<IReadOnlyList<TeacherTeachingAssignment>, AssignmentAddSuggestionsResponse>(
            HttpMethod.Post, "/api/v1/teachers/manage/assignments/suggestions", suggestions, operationId, ct);

    private async Task<TResponse?> SendGetOptionalAsync<TResponse>(string relativePath, CancellationToken ct)
        where TResponse : class
    {
        using HttpRequestMessage request = CreateRequest(HttpMethod.Get, relativePath, operationId: null);
        ConfigVersionRequestIdentity identity = ConfigVersionTracker.CaptureRequestIdentity(request);
        _configVersions.RegisterRequest(identity);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        ObserveConfigVersion(response, identity);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        return await response.Content.ReadFromJsonAsync<TResponse>(JsonOptions, ct).ConfigureAwait(false);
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

    private async Task SendWithoutBodyAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ConfigVersionRequestIdentity identity = ConfigVersionTracker.CaptureRequestIdentity(request);
        _configVersions.RegisterRequest(identity);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        ObserveConfigVersion(response, identity);

        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }
    }

    private async Task<TResponse> SendCoreAsync<TResponse>(HttpRequestMessage request, CancellationToken ct)
    {
        ConfigVersionRequestIdentity identity = ConfigVersionTracker.CaptureRequestIdentity(request);
        _configVersions.RegisterRequest(identity);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        ObserveConfigVersion(response, identity);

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
        AttachOptionalHeader(request, Pencil2HttpHeaders.SchoolCode, SchoolCode);
        AttachOptionalHeader(request, Pencil2HttpHeaders.OfficeBinding, OfficeBinding);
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

    private void ObserveConfigVersion(HttpResponseMessage response, ConfigVersionRequestIdentity identity) =>
        _configVersions.Observe(response, identity, version => ConfigVersionChanged?.Invoke(version));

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
                        apiError.TraceId,
                        passwordChangeReference: apiError.PasswordChangeReference);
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
