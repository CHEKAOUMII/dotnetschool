using System.Net;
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
        Exception? innerException = null,
        string? passwordChangeReference = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode ?? string.Empty;
        FailureKind = failureKind;
        TraceId = traceId;
        PasswordChangeReference = passwordChangeReference;
    }

    public HttpStatusCode StatusCode { get; }

    public string ErrorCode { get; }

    public string? FailureKind { get; }

    public string? TraceId { get; }

    /// <summary>
    /// Short-lived, single-use reference issued with a forced password-change
    /// response, bound to one school and account. Mirrors
    /// <see cref="ApiErrorResponse.PasswordChangeReference"/> so the desktop can
    /// complete the change without holding a working session.
    /// </summary>
    public string? PasswordChangeReference { get; }
}

/// <summary>Typed HTTP pilot client contract for Pencil2.Server endpoints.</summary>
public interface IPencil2PilotClient
{
    string? SessionToken { get; set; }

    string? ActiveCycleCode { get; set; }

    string? SelectedSchoolYear { get; set; }

    /// <summary>
    /// Normalized tenant login code (<c>X-School-Code</c>) for the active session.
    /// Null in preserved single-school mode; default interface member keeps every
    /// existing implementation (including test fakes) compiling unchanged.
    /// </summary>
    string? SchoolCode
    {
        get => null;
        set { }
    }

    /// <summary>
    /// Bound workstation credential (<c>X-Office-Binding</c>) for the active session.
    /// Null in single-school or unbound legacy modes; default interface member keeps
    /// every existing implementation compiling unchanged.
    /// </summary>
    string? OfficeBinding
    {
        get => null;
        set { }
    }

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

    Task<DraftAccessResponse> GetDraftAccessAsync(DraftAccessRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();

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
    Task<UserAdminDto?> GetUserByIdAsync(long userId, CancellationToken ct = default) => throw new NotSupportedException();
    Task<UserAccountHistoryPage> GetUserHistoryAsync(
        long userId, int page = 1, int pageSize = UserAdminService.DefaultHistoryPageSize, CancellationToken ct = default) =>
        throw new NotSupportedException();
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

    Task<AgeRiskCohortSnapshot> GetAgeRiskCohortAsync(string schoolYear, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RosterArchivePage> ListArchivedStudentsAsync(string schoolYear, RosterListScope scope, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RosterArchivePage> ListArchivedTeachersAsync(string schoolYear, RosterListScope scope, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RosterArchiveCandidate?> FindArchivedStudentByCodeAsync(string code, string schoolYear, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RosterArchiveResult> ArchiveStudentAsync(RosterArchiveRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RosterArchiveResult> ArchiveTeacherAsync(RosterArchiveRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<AnnualAbsenceMutationResponse> SaveAnnualAbsenceAsync(Absence row, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<AnnualAbsenceMutationResponse> DeleteAnnualAbsenceAsync(long id, string schoolYear, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<AnnualAbsenceMutationResponse> DeleteAnnualAbsencesByYearAsync(string schoolYear, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<AdminCreateUserResponse> CreateUserAsync(CreateUserRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<UserAdminDto> UpdateUserProfileAsync(
        long userId, UpdateUserProfileRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<UserAdminDto> SetUserRoleAsync(
        long userId, ChangeUserRoleRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<UserAdminDto> SetUserDisabledAsync(
        long userId, SetUserDisabledRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<PasswordResetResult> ResetUserPasswordAsync(
        long userId, ResetUserPasswordRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RevokeUserSessionsResponse> RevokeUserSessionsAsync(
        long userId, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<OfficeBindingDirectoryResponse> GetOfficeBindingsAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<SuspendedOfficesResponse> GetSuspendedOfficesAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<CreateOfficeEnrollmentResponse> ReapproveOfficeAsync(Guid bindingId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<CreateOfficeEnrollmentResponse> CreateOfficeEnrollmentAsync(
        CreateOfficeEnrollmentRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RevokeOfficeBindingResponse> RevokeOfficeBindingAsync(
        Guid bindingId, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<SettingKeyValueDto> GetSettingValueAsync(string key, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<SettingKeyValueDto> SetSettingValueAsync(string key, string value, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RuleEditResult> UpsertCoefficientRuleAsync(UpsertCoefficientRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RuleEditResult> UpsertExamCountRuleAsync(UpsertExamCountRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RuleEditResult> UpsertWeightRuleAsync(UpsertWeightRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RuleEditResult> ResetCoefficientRuleAsync(ResetCoefficientRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RuleEditResult> ResetExamCountRuleAsync(ResetExamCountRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RuleEditResult> ResetWeightRuleAsync(ResetWeightRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RuleEditResult> UpdateLabelRuleAsync(UpdateLabelRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<RuleEditResult> ResetLabelRuleAsync(ResetLabelRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    // Staff Attendance (full CRUD + timetable impact)
    Task<StaffAttendancePage> QueryStaffAttendanceAsync(StaffAttendanceEntryFilter filter, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<StaffAttendanceMonthStats> GetStaffAttendanceStatsAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<IReadOnlyList<StaffTeacherOption>> GetStaffAttendanceTeacherOptionsAsync(string? subject, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<IReadOnlyList<string>> GetStaffAttendanceSubjectOptionsAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<bool> GetStaffAttendanceHasTimetableAsync(CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<IReadOnlyList<string>> GetStaffAttendanceAffectedSectionsAsync(StaffAttendanceScheduleQueryRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<IReadOnlyList<string>> GetStaffAttendanceScheduleAsync(StaffAttendanceScheduleQueryRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<IReadOnlyList<DateOnly>> GetStaffAttendanceSchedulableDatesAsync(StaffAttendanceRangeQueryRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<StaffAbsenceImpact> PreviewStaffAbsenceImpactAsync(StaffAttendanceRangeQueryRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<StaffAttendanceSaveOutcome> SaveStaffAttendanceAsync(StaffAttendanceSaveRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<bool> UpdateStaffAttendanceAsync(StaffAttendanceSaveRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<bool> DeleteStaffAttendanceAsync(int id, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    // Teachers full management (CRUD, profile, affiliations, assignments, roster sections)
    Task<IReadOnlyList<Teacher>> ListTeachersRawAsync(string schoolYear, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<IReadOnlyList<Teacher>> ListActiveTeachersForCycleAsync(string schoolYear, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<Teacher?> FindTeacherByIdAsync(int id, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<TeacherAddResponse> AddTeacherAsync(Teacher teacher, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<bool> UpdateTeacherAsync(TeacherUpdateRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<bool> SoftDeleteTeacherAsync(int id, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<TeacherDeleteYearResponse> SoftDeleteTeachersByYearAsync(string schoolYear, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<IReadOnlyList<TeacherRosterSection>> ListTeacherRosterSectionsAsync(string schoolYear, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<TeacherProfileDetailsSnapshot?> GetTeacherProfileDetailsAsync(int teacherId, string schoolYear, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<TeacherProfileDetailsSnapshot> SaveTeacherProfileDetailsAsync(TeacherProfileSaveRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<IReadOnlyList<TeacherCycleAffiliation>> ListTeacherAffiliationsAsync(int teacherId, string schoolYear, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<TeacherCycleAffiliation?> FindTeacherAffiliationAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<AffiliationCycleStatusResponse> GetAffiliationCycleStatusAsync(string cycleCode, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<bool> UpsertTeacherAffiliationAsync(TeacherCycleAffiliation affiliation, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<bool> DeleteManualTeacherAffiliationAsync(int teacherId, string schoolYear, string cycleCode, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<bool> AuditTeacherAffiliationAsync(AffiliationAuditRequest request, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<IReadOnlyList<AssignmentReviewRow>> ListTeacherAssignmentsAsync(int teacherId, string schoolYear, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<IReadOnlyList<AssignmentReviewRow>> ListAssignmentReviewQueueAsync(string schoolYear, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<AssignmentReviewRow?> FindAssignmentReviewAsync(int id, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<bool> UpdateAssignmentDecisionAsync(AssignmentUpdateDecisionRequest request, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<AssignmentAddSuggestionsResponse> AddAssignmentSuggestionsAsync(IReadOnlyList<TeacherTeachingAssignment> suggestions, string operationId, CancellationToken ct = default) =>
        throw new NotSupportedException();
}
