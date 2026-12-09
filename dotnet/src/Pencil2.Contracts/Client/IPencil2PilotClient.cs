using System.Net;
using Pencil2.Application.Absences;
using Pencil2.Application.Grades;
using Pencil2.Application.Staff;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;

namespace Pencil2.Contracts.Client;

/// <summary>Exception thrown when a Pencil2 Server HTTP request returns a non-success response.</summary>
public sealed class Pencil2ApiException : Exception
{
    public Pencil2ApiException()
        : this(HttpStatusCode.InternalServerError, string.Empty, "API request failed.")
    {
    }

    public Pencil2ApiException(string message)
        : this(HttpStatusCode.InternalServerError, string.Empty, message)
    {
    }

    public Pencil2ApiException(string message, Exception innerException)
        : this(HttpStatusCode.InternalServerError, string.Empty, message, innerException: innerException)
    {
    }

    public Pencil2ApiException(
        HttpStatusCode statusCode,
        string errorCode,
        string message,
        string? failureKind = null,
        string? traceId = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode ?? string.Empty;
        FailureKind = failureKind;
        TraceId = traceId;
    }

    public HttpStatusCode StatusCode { get; }

    public string ErrorCode { get; }

    public string? FailureKind { get; }

    public string? TraceId { get; }
}

/// <summary>Typed HTTP pilot client contract for Pencil2.Server endpoints.</summary>
public interface IPencil2PilotClient
{
    string? SessionToken { get; set; }

    string? ActiveCycleCode { get; set; }

    string? SelectedSchoolYear { get; set; }

    void SetDestination(string? cycleCode, string? schoolYear)
    {
        ActiveCycleCode = cycleCode;
        SelectedSchoolYear = schoolYear;
    }

    string AppVersion { get; set; }

    long LastObservedConfigVersion { get; }

    event Action<long>? ConfigVersionChanged;

    Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default);

    Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default);

    Task LogoutAsync(CancellationToken ct = default);

    Task<SessionInfoDto> GetMeAsync(CancellationToken ct = default);

    Task<StudentListResponse> ListStudentsAsync(StudentListRequest request, CancellationToken ct = default);

    Task<StudentSearchResponse> SearchStudentsAsync(StudentSearchRequest request, CancellationToken ct = default);

    Task<DailyAbsencesScreenResponse> GetDailyAbsencesScreenAsync(
        string schoolYear,
        string section,
        DateOnly absenceDate,
        CancellationToken ct = default);

    Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(
        SaveDailyAbsencesRequest request,
        string? operationId = null,
        CancellationToken ct = default);

    Task<HistoricalAbsenceSnapshotDto> GetHistoricalAbsenceSnapshotAsync(
        long studentId, string schoolYear, DateOnly absenceDate, CancellationToken ct = default);

    Task<HistoricalAbsenceCorrectResponse> CorrectHistoricalAbsenceAsync(
        HistoricalAbsenceCorrectRequest request,
        string? operationId = null,
        CancellationToken ct = default);

    Task<AbsenceAnalyticsResponse> GetAbsenceAnalyticsAsync(string schoolYear, CancellationToken ct = default);

    Task<WeeklyAbsenceCatalogResponse> GetWeeklyAbsenceCatalogAsync(string schoolYear, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<AbsenceDto>> GetAnnualAbsenceRegisterAsync(string schoolYear, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<WeeklyAbsenceSectionResponse> GetWeeklyAbsenceSectionAsync(
        string schoolYear, string section, DateOnly weekStart, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<IReadOnlyList<StudentTransferRow>> GetStudentTransfersAsync(
        string year, MovementType direction, CancellationToken ct = default) => throw new NotSupportedException();
    Task<int> LinkStudentTransfersAsync(StudentTransferLinkRequest request, string operationId, CancellationToken ct = default) => throw new NotSupportedException();
    Task<bool> SaveStudentTransferDocumentsAsync(StudentTransferDocumentsRequest request, string operationId, CancellationToken ct = default) => throw new NotSupportedException();

    Task<SchoolFileCorrespondenceRegister> GetSchoolFileRegisterAsync(
        string year, MovementType direction, CancellationToken ct = default) => throw new NotSupportedException();
    Task<Guid> PrepareSchoolFileAsync(SchoolFileLetterRequest request,
        string operationId, CancellationToken ct = default) => throw new NotSupportedException();
    Task<bool> AdoptSchoolFileAsync(SchoolFileAdoptionRequest request, string operationId, CancellationToken ct = default) => throw new NotSupportedException();
    Task<SchoolFileCorrectionResult> CorrectSchoolFileAsync(
        SchoolFileCorrectionRequest request, string operationId, CancellationToken ct = default) => throw new NotSupportedException();
    Task<bool> DispatchSchoolFileAsync(SchoolFileDispatchRequest request, string operationId, CancellationToken ct = default) => throw new NotSupportedException();
    Task<bool> ReceiveSchoolFileAsync(SchoolFileReceiptRequest request, string operationId, CancellationToken ct = default) => throw new NotSupportedException();

    Task<InspectorPage> QueryInspectorsAsync(InspectorFilter filter, CancellationToken ct = default) => throw new NotSupportedException();
    Task<IReadOnlyList<UserAdminDto>> GetUserDirectoryAsync(CancellationToken ct = default) => throw new NotSupportedException();
    Task<bool> RecordStudentAccessOutputAsync(StudentAccessOutputNotice[] notices, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<InspectorStats> GetInspectorStatsAsync(string year, CancellationToken ct = default) => throw new NotSupportedException();
    Task<IReadOnlyList<string>> GetInspectorSpecialtiesAsync(string year, CancellationToken ct = default) => throw new NotSupportedException();
    Task<InspectorSaveResult> SaveInspectorAsync(Inspector inspector, string operationId, CancellationToken ct = default) => throw new NotSupportedException();
    Task<bool> RemoveInspectorAsync(InspectorRemoveRequest request, string operationId, CancellationToken ct = default) => throw new NotSupportedException();

    Task<CorrectionPrepareResponse> PrepareCorrectionAsync(
        CorrectionPrepareRequest request,
        CancellationToken ct = default);

    Task<CalendarYearsOverviewResponse> GetCalendarYearsAsync(CancellationToken ct = default);

    Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default);

    Task<SchoolIdentityResponse> GetSchoolIdentityAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<SchoolIdentityResponse> SaveSchoolIdentityAsync(
        SchoolIdentityUpdateRequest request, string operationId, CancellationToken ct = default) => throw new NotSupportedException();

    Task<ContinuousAssessmentMarksCatalog> GetContinuousAssessmentCatalogAsync(
        string schoolYear, string? section, CancellationToken ct = default) => throw new NotSupportedException();

    Task<ContinuousAssessmentMarksSheet> GetContinuousAssessmentSheetAsync(
        ContinuousAssessmentMarksRequest request, CancellationToken ct = default) => throw new NotSupportedException();

    Task<PeriodicGradeSheetOptions> GetPeriodicGradeSheetOptionsAsync(
        string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();

    Task<PeriodicExamCountSuggestion> GetPeriodicExamCountSuggestionAsync(
        string schoolYear, string section, string? subject, CancellationToken ct = default) => throw new NotSupportedException();

    Task<PeriodicGradeSheetDocumentData> BuildPeriodicGradeSheetAsync(
        PeriodicGradeSheetRequest request, CancellationToken ct = default) => throw new NotSupportedException();

    Task<ClassResultsScreenResponse> GetClassResultsAsync(
        ClassResultsQuery query, CancellationToken ct = default) => throw new NotSupportedException();

    Task<ExamPaperTrackingViewResult> GetExamPaperTrackingAsync(
        ExamPaperTrackingFilter filter, CancellationToken ct = default) => throw new NotSupportedException();

    Task<ExamPaperReceiptMutationResult> RecordExamPaperReceiptAsync(
        RecordExamPaperReceiptRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<ExamPaperReceiptMutationResult> CorrectExamPaperReceiptAsync(
        CorrectExamPaperReceiptRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<T> GetStageRulesSectionAsync<T>(string section, string schoolYear, string? level = null,
        string? stream = null, int? limit = null, CancellationToken ct = default) => throw new NotSupportedException();
}
