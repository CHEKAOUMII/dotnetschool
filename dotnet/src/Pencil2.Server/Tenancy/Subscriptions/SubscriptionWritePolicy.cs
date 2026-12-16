// Wave-9 task 3 (feature 15): central subscription write policy + middleware.
// DISABLED BY DEFAULT: the policy is inert until the coordinator binds
// SubscriptionEnforcement.ProposedGateConfigurationKey (same key that feeds
// TenantRouter/SubscriptionWriteGate through TenantHosting) to
// SubscriptionWritePolicyOptions. With the flag off the middleware is a
// pass-through and never touches the subscription store, so current writes
// behave exactly as today and no subscription is opened or seeded by it.
// Not registered by this file; coordinator binding points are listed in the
// wave-9 agent-3 report. The full route templates below expand the wave-8
// inventory (124 entries in SubscriptionWriteGate.cs); the one inventory
// entry mapped by a loop in DailyAbsencesEndpoints.cs produces two runtime
// templates, so there were 125 rules for 124 inventory entries (101 gated).
// Stage-08 repair (V12/V25): the four office-binding routes from
// Tenancy/OfficeBindingEndpoints.cs join the inventory and this rule set as
// BusinessWrites (including reapproval, 130 rules for 129 entries, 106 gated) — creating a
// binding, issuing an enrollment token and revoking a binding all persist
// tenant state and must be denied while the entitlement is read-only.
// bind-directeur/redeem are pre-session enrollment paths: this
// classification bites on them only once the host routes those paths
// through the policy middleware (parent wiring; the middleware branch in
// TenantAuthentication currently excludes pre-session paths).
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Contracts;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>One runtime write route: HTTP method, full template (group prefix
/// included), handler and endpoint file, classified exactly as in the wave-8
/// inventory (<see cref="SubscriptionWritePathInventory"/>).</summary>
public sealed record SubscriptionWriteRouteRule(
    string Method,
    string FullTemplate,
    string HandlerName,
    string EndpointFile,
    SubscriptionWritePathKind Kind)
{
    /// <summary>True when a write must be allowed by the subscription gate.</summary>
    public bool IsWriteGated => Kind is SubscriptionWritePathKind.BusinessWrite
        or SubscriptionWritePathKind.ImportPreview
        or SubscriptionWritePathKind.SideEffectRead;
}

/// <summary>One explicitly excluded non-business write area (never gated).</summary>
public sealed record SubscriptionWriteExclusion(
    string? Method,
    string PathPrefix,
    bool Exact,
    string Justification);

/// <summary>How one request is classified by <see cref="SubscriptionWritePolicy"/>.</summary>
public enum SubscriptionWriteClassificationOutcome
{
    /// <summary>GET/HEAD/OPTIONS: read-shaped, never gated here.</summary>
    ReadMethod,

    /// <summary>Inventoried business/import/side-effect write: gate with isWrite:true.</summary>
    WriteGated,

    /// <summary>Inventoried read-query/authentication/audit write verb: not gated.</summary>
    WriteUngated,

    /// <summary>Explicit exclusion (operator/monitoring/transport procedure): not gated.</summary>
    ExplicitlyExcluded,

    /// <summary>Write verb under /api/v1/ with no rule or exclusion: fail closed when on.</summary>
    UnknownSchoolWrite,

    /// <summary>Write verb outside the school API space: not this policy's concern.</summary>
    NonSchoolRequest,
}

/// <summary>Classification result; <see cref="Rule"/>/<see cref="Exclusion"/> when applicable.</summary>
public sealed record SubscriptionWriteClassification(
    SubscriptionWriteClassificationOutcome Outcome,
    SubscriptionWriteRouteRule? Rule,
    SubscriptionWriteExclusion? Exclusion);

/// <summary>
/// Central classifier for every school write verb. Matching is by HTTP
/// method plus full route template (a <c>{parameter}</c> template segment
/// matches any single non-empty path segment satisfying its constraint, if
/// any). There is deliberately no
/// subscription-state or tenant-kind special case here: <c>Trial</c> is a
/// tenant kind in this codebase, not a subscription state, so a Trial tenant
/// is governed by exactly the subscription decision the gate returns.
/// </summary>
public static class SubscriptionWritePolicy
{
    /// <summary>Stable denial code: gate on, but no tenant binding on the request.</summary>
    public const string TenantBindingMissingCode = "SubscriptionTenantBindingMissing";

    /// <summary>Stable denial code: gate on, unclassified write under /api/v1/.</summary>
    public const string UnknownWritePathCode = "SubscriptionUnknownWritePath";

    /// <summary>HttpContext.Items key set when a gated write passes under a grace warning.</summary>
    public const string GraceWarningItemKey = "Pencil2.SubscriptionGraceWarning";

    private static readonly SubscriptionWritePathKind W = SubscriptionWritePathKind.BusinessWrite;
    private static readonly SubscriptionWritePathKind P = SubscriptionWritePathKind.ImportPreview;
    private static readonly SubscriptionWritePathKind S = SubscriptionWritePathKind.SideEffectRead;
    private static readonly SubscriptionWritePathKind Rq = SubscriptionWritePathKind.ReadQuery;
    private static readonly SubscriptionWritePathKind A = SubscriptionWritePathKind.Authentication;
    private static readonly SubscriptionWritePathKind U = SubscriptionWritePathKind.AuditContinuation;

    private static SubscriptionWriteRouteRule Rule(
        string method, string template, string handler, string file, SubscriptionWritePathKind kind) =>
        new(method, template, handler, file, kind);

    /// <summary>
    /// All runtime write templates: 126 from Endpoints/*.cs plus the 5
    /// Tenancy office-binding/reapproval routes (131 rules for 130 inventory
    /// entries; 107 write-gated).
    /// </summary>
    public static IReadOnlyList<SubscriptionWriteRouteRule> Rules { get; } =
    [
        // AuthEndpoints.cs (group /api/v1/auth)
        Rule("POST", "/api/v1/auth/login", "LoginAsync", "AuthEndpoints.cs", A),
        Rule("POST", "/api/v1/auth/change-password", "ChangePasswordAsync", "AuthEndpoints.cs", A),
        Rule("POST", "/api/v1/auth/logout", "LogoutAsync", "AuthEndpoints.cs", A),

        // CalendarAndSettingsEndpoints.cs (group /api/v1)
        Rule("POST", "/api/v1/calendar/years/{year}/transition", "TransitionSchoolYearAsync", "CalendarAndSettingsEndpoints.cs", W),
        Rule("PUT", "/api/v1/settings/school-identity", "SaveSchoolIdentityAsync", "CalendarAndSettingsEndpoints.cs", W),
        Rule("POST", "/api/v1/admin/users/{userId:long}/revoke-sessions", "RevokeUserSessionsAsync", "CalendarAndSettingsEndpoints.cs", W),
        Rule("POST", "/api/v1/admin/users", "CreateUserAsync", "CalendarAndSettingsEndpoints.cs", W),
        Rule("PUT", "/api/v1/admin/users/{userId:long}/profile", "UpdateUserProfileAsync", "CalendarAndSettingsEndpoints.cs", W),
        Rule("PUT", "/api/v1/admin/users/{userId:long}/role", "SetUserRoleAsync", "CalendarAndSettingsEndpoints.cs", W),
        Rule("PUT", "/api/v1/admin/users/{userId:long}/disabled", "SetUserDisabledAsync", "CalendarAndSettingsEndpoints.cs", W),
        Rule("POST", "/api/v1/admin/users/{userId:long}/reset-password", "ResetUserPasswordAsync", "CalendarAndSettingsEndpoints.cs", W),
        Rule("PUT", "/api/v1/settings/kv/{key}", "SetSettingValueAsync", "CalendarAndSettingsEndpoints.cs", W),

        // ClassCouncilOverviewEndpoints.cs (group /api/v1/councils/class-council)
        Rule("POST", "/api/v1/councils/class-council/review", "SaveDraftReviewAsync", "ClassCouncilOverviewEndpoints.cs", W),
        Rule("POST", "/api/v1/councils/class-council/approve", "ApproveDecisionsAsync", "ClassCouncilOverviewEndpoints.cs", W),
        Rule("POST", "/api/v1/councils/class-council/revise", "CreateRevisionAsync", "ClassCouncilOverviewEndpoints.cs", W),

        // CorrespondenceEndpoints.cs (group /api/v1/correspondence)
        Rule("POST", "/api/v1/correspondence/letters", "SaveLetterAsync", "CorrespondenceEndpoints.cs", W),
        Rule("POST", "/api/v1/correspondence/letters/batch", "SaveBatchAsync", "CorrespondenceEndpoints.cs", W),
        Rule("POST", "/api/v1/correspondence/letters/{id:long}/mark-printed", "MarkPrintedAsync", "CorrespondenceEndpoints.cs", W),
        Rule("POST", "/api/v1/correspondence/letters/mark-printed-batch", "MarkPrintedBatchAsync", "CorrespondenceEndpoints.cs", W),

        // DailyAbsencesEndpoints.cs (group /api/v1); the loop maps two templates.
        Rule("POST", "/api/v1/absences/daily-save", "SaveDailyAbsencesAsync", "DailyAbsencesEndpoints.cs", W),
        Rule("POST", "/api/v1/absences/daily-save-checked", "SaveDailyAbsencesAsync", "DailyAbsencesEndpoints.cs", W),
        Rule("POST", "/api/v1/absences/historical-correct", "CorrectHistoricalDayAsync", "DailyAbsencesEndpoints.cs", W),
        Rule("POST", "/api/v1/corrections/prepare", "PrepareCorrection", "DailyAbsencesEndpoints.cs", S),

        // GradeStoreEndpoints.cs (group /api/v1/grades/store)
        Rule("POST", "/api/v1/grades/store/list", "ListAsync", "GradeStoreEndpoints.cs", Rq),
        Rule("POST", "/api/v1/grades/store/zero-grades", "ListZeroGradesAsync", "GradeStoreEndpoints.cs", Rq),
        Rule("POST", "/api/v1/grades/store/resolve-teacher", "ResolveTeacherAsync", "GradeStoreEndpoints.cs", Rq),
        Rule("POST", "/api/v1/grades/store/save", "SaveAsync", "GradeStoreEndpoints.cs", W),
        Rule("POST", "/api/v1/grades/store/save-many", "SaveManyAsync", "GradeStoreEndpoints.cs", W),
        Rule("DELETE", "/api/v1/grades/store/{id:int}", "DeleteAsync", "GradeStoreEndpoints.cs", W),
        Rule("POST", "/api/v1/grades/store/preview-reassignment", "PreviewReassignmentAsync", "GradeStoreEndpoints.cs", Rq),
        Rule("POST", "/api/v1/grades/store/reassign-teacher", "ReassignTeacherAsync", "GradeStoreEndpoints.cs", W),
        Rule("POST", "/api/v1/grades/store/correct", "CorrectAsync", "GradeStoreEndpoints.cs", W),
        Rule("POST", "/api/v1/grades/store/teacher-correct", "CorrectTeacherAsync", "GradeStoreEndpoints.cs", W),

        // GradeWorkflowEndpoints.cs (group /api/v1/grades)
        Rule("POST", "/api/v1/grades/periodic-sheets/screen", "BuildPeriodicSheetAsync", "GradeWorkflowEndpoints.cs", Rq),
        Rule("POST", "/api/v1/grades/results/screen", "GetClassResultsAsync", "GradeWorkflowEndpoints.cs", Rq),
        Rule("POST", "/api/v1/grades/exam-paper-tracking/screen", "GetExamPaperTrackingAsync", "GradeWorkflowEndpoints.cs", Rq),
        Rule("POST", "/api/v1/grades/exam-paper-tracking/record", "RecordExamPaperReceiptAsync", "GradeWorkflowEndpoints.cs", W),
        Rule("POST", "/api/v1/grades/exam-paper-tracking/correct", "CorrectExamPaperReceiptAsync", "GradeWorkflowEndpoints.cs", W),

        // ImportCenterEndpoints.cs (group /api/v1/imports)
        Rule("POST", "/api/v1/imports/preview", "PreviewAsync", "ImportCenterEndpoints.cs", P),
        Rule("POST", "/api/v1/imports/commit", "CommitAsync", "ImportCenterEndpoints.cs", W),
        Rule("POST", "/api/v1/imports/massar-roster/commit", "CommitMassarRosterAsync", "ImportCenterEndpoints.cs", W),
        Rule("POST", "/api/v1/imports/grades/{batchId:int}/undo", "UndoGradeImportAsync", "ImportCenterEndpoints.cs", W),
        Rule("POST", "/api/v1/imports/departed-status", "UpdateDepartedStatusAsync", "ImportCenterEndpoints.cs", W),

        // ImportStagingEndpoints.cs (group /api/v1/imports)
        Rule("POST", "/api/v1/imports/stage", "StageUploadAsync", "ImportStagingEndpoints.cs", W),
        Rule("POST", "/api/v1/imports/leases/acquire", "AcquireLeaseAsync", "ImportStagingEndpoints.cs", W),
        Rule("POST", "/api/v1/imports/leases/heartbeat", "HeartbeatLeaseAsync", "ImportStagingEndpoints.cs", W),
        Rule("POST", "/api/v1/imports/leases/release", "ReleaseLeaseAsync", "ImportStagingEndpoints.cs", W),

        // InspectorEndpoints.cs (group /api/v1/staff/inspectors)
        Rule("POST", "/api/v1/staff/inspectors/query", "QueryAsync", "InspectorEndpoints.cs", Rq),
        Rule("POST", "/api/v1/staff/inspectors/save", "SaveAsync", "InspectorEndpoints.cs", W),
        Rule("POST", "/api/v1/staff/inspectors/remove", "RemoveAsync", "InspectorEndpoints.cs", W),

        // MassarRosterPreviewEndpoints.cs (group /api/v1/imports/massar-roster)
        Rule("POST", "/api/v1/imports/massar-roster/preview", "PreviewAsync", "MassarRosterPreviewEndpoints.cs", P),

        // OrientationEndpoints.cs (group /api/v1/orientation)
        Rule("POST", "/api/v1/orientation/choices", "SaveChoicesAsync", "OrientationEndpoints.cs", W),
        Rule("POST", "/api/v1/orientation/approve", "ApproveDecisionAsync", "OrientationEndpoints.cs", W),
        Rule("POST", "/api/v1/orientation/reopen", "ReopenDecisionAsync", "OrientationEndpoints.cs", W),

        // ReferenceDataEndpoints.cs (group /api/v1/settings/stage-rules)
        Rule("POST", "/api/v1/settings/stage-rules/coefficients/upsert", "UpsertCoefficientAsync", "ReferenceDataEndpoints.cs", W),
        Rule("POST", "/api/v1/settings/stage-rules/exam-counts/upsert", "UpsertExamCountAsync", "ReferenceDataEndpoints.cs", W),
        Rule("POST", "/api/v1/settings/stage-rules/weights/upsert", "UpsertWeightAsync", "ReferenceDataEndpoints.cs", W),
        Rule("POST", "/api/v1/settings/stage-rules/coefficients/reset", "ResetCoefficientAsync", "ReferenceDataEndpoints.cs", W),
        Rule("POST", "/api/v1/settings/stage-rules/exam-counts/reset", "ResetExamCountAsync", "ReferenceDataEndpoints.cs", W),
        Rule("POST", "/api/v1/settings/stage-rules/weights/reset", "ResetWeightAsync", "ReferenceDataEndpoints.cs", W),
        Rule("POST", "/api/v1/settings/stage-rules/labels/update", "UpdateLabelAsync", "ReferenceDataEndpoints.cs", W),
        Rule("POST", "/api/v1/settings/stage-rules/labels/reset", "ResetLabelAsync", "ReferenceDataEndpoints.cs", W),

        // RosterEndpoints.cs (groups /api/v1/roster/students and /api/v1/roster/archive)
        Rule("POST", "/api/v1/roster/students/list", "ListStudentsAsync", "RosterEndpoints.cs", Rq),
        Rule("POST", "/api/v1/roster/students/search", "SearchStudentsAsync", "RosterEndpoints.cs", Rq),
        Rule("POST", "/api/v1/roster/archive/students", "ArchiveStudentAsync", "RosterEndpoints.cs", W),
        Rule("POST", "/api/v1/roster/archive/teachers", "ArchiveTeacherAsync", "RosterEndpoints.cs", W),

        // SchoolFileEndpoints.cs (group /api/v1/correspondence/school-files)
        Rule("POST", "/api/v1/correspondence/school-files/prepare", "PrepareAsync", "SchoolFileEndpoints.cs", W),
        Rule("POST", "/api/v1/correspondence/school-files/adopt", "AdoptAsync", "SchoolFileEndpoints.cs", W),
        Rule("POST", "/api/v1/correspondence/school-files/correct", "CorrectAsync", "SchoolFileEndpoints.cs", W),
        Rule("POST", "/api/v1/correspondence/school-files/dispatch", "DispatchAsync", "SchoolFileEndpoints.cs", W),
        Rule("POST", "/api/v1/correspondence/school-files/receive", "ReceiveAsync", "SchoolFileEndpoints.cs", W),

        // StaffAttendanceAndTeachersEndpoints.cs
        // (groups /api/v1/staff/attendance and /api/v1/teachers/manage)
        Rule("POST", "/api/v1/staff/attendance/query", "QueryAttendanceAsync", "StaffAttendanceAndTeachersEndpoints.cs", Rq),
        Rule("POST", "/api/v1/staff/attendance/affected-sections", "GetAffectedSectionsAsync", "StaffAttendanceAndTeachersEndpoints.cs", Rq),
        Rule("POST", "/api/v1/staff/attendance/schedule", "GetScheduleAsync", "StaffAttendanceAndTeachersEndpoints.cs", Rq),
        Rule("POST", "/api/v1/staff/attendance/schedulable-dates", "GetSchedulableDatesAsync", "StaffAttendanceAndTeachersEndpoints.cs", Rq),
        Rule("POST", "/api/v1/staff/attendance/impact", "PreviewAbsenceImpactAsync", "StaffAttendanceAndTeachersEndpoints.cs", Rq),
        Rule("POST", "/api/v1/staff/attendance/save", "SaveAttendanceAsync", "StaffAttendanceAndTeachersEndpoints.cs", W),
        Rule("PUT", "/api/v1/staff/attendance/update", "UpdateAttendanceAsync", "StaffAttendanceAndTeachersEndpoints.cs", W),
        Rule("DELETE", "/api/v1/staff/attendance/{id:int}", "DeleteAttendanceAsync", "StaffAttendanceAndTeachersEndpoints.cs", W),
        Rule("POST", "/api/v1/teachers/manage/add", "AddTeacherAsync", "StaffAttendanceAndTeachersEndpoints.cs", W),
        Rule("PUT", "/api/v1/teachers/manage/update", "UpdateTeacherAsync", "StaffAttendanceAndTeachersEndpoints.cs", W),
        Rule("DELETE", "/api/v1/teachers/manage/{id:int}", "SoftDeleteTeacherAsync", "StaffAttendanceAndTeachersEndpoints.cs", W),
        Rule("POST", "/api/v1/teachers/manage/delete-year", "SoftDeleteTeachersByYearAsync", "StaffAttendanceAndTeachersEndpoints.cs", W),
        Rule("PUT", "/api/v1/teachers/manage/profile", "SaveTeacherProfileDetailsAsync", "StaffAttendanceAndTeachersEndpoints.cs", W),
        Rule("POST", "/api/v1/teachers/manage/affiliations/upsert", "UpsertTeacherAffiliationAsync", "StaffAttendanceAndTeachersEndpoints.cs", W),
        Rule("DELETE", "/api/v1/teachers/manage/affiliations", "DeleteManualTeacherAffiliationAsync", "StaffAttendanceAndTeachersEndpoints.cs", W),
        Rule("POST", "/api/v1/teachers/manage/affiliations/audit", "AuditTeacherAffiliationAsync", "StaffAttendanceAndTeachersEndpoints.cs", Rq),
        Rule("PUT", "/api/v1/teachers/manage/assignments/decision", "UpdateAssignmentDecisionAsync", "StaffAttendanceAndTeachersEndpoints.cs", W),
        Rule("POST", "/api/v1/teachers/manage/assignments/suggestions", "AddAssignmentSuggestionsAsync", "StaffAttendanceAndTeachersEndpoints.cs", W),

        // StaffOperationsEndpoints.cs (group /api/v1/staff)
        Rule("POST", "/api/v1/staff/compensation/seed", "SeedCompensationAsync", "StaffOperationsEndpoints.cs", W),
        Rule("POST", "/api/v1/staff/compensation/toggle", "ToggleCompensationAsync", "StaffOperationsEndpoints.cs", W),
        Rule("POST", "/api/v1/staff/daily-report/notes", "CreateDailyReportNoteAsync", "StaffOperationsEndpoints.cs", W),
        Rule("PUT", "/api/v1/staff/daily-report/notes/{noteKey}", "UpdateDailyReportNoteAsync", "StaffOperationsEndpoints.cs", W),
        Rule("DELETE", "/api/v1/staff/daily-report/notes/{noteKey}", "DeleteDailyReportNoteAsync", "StaffOperationsEndpoints.cs", W),
        Rule("POST", "/api/v1/staff/work-certificates/issue", "IssueWorkCertificateAsync", "StaffOperationsEndpoints.cs", W),
        Rule("POST", "/api/v1/staff/work-certificates/remove", "RemoveWorkCertificatesAsync", "StaffOperationsEndpoints.cs", W),
        Rule("PUT", "/api/v1/staff/minutes/layout", "SaveStaffMinutesLayoutAsync", "StaffOperationsEndpoints.cs", W),

        // StudentAccessOutputEndpoints.cs (absolute template)
        Rule("POST", "/api/v1/students/access-codes/output-audit", "RecordAsync", "StudentAccessOutputEndpoints.cs", U),

        // StudentManagementEndpoints.cs (group /api/v1/students)
        Rule("POST", "/api/v1/students/register/code-cycle-lookup", "GetCodeCycleLookupAsync", "StudentManagementEndpoints.cs", Rq),
        Rule("POST", "/api/v1/students/register/save", "SaveStudentAsync", "StudentManagementEndpoints.cs", W),
        Rule("POST", "/api/v1/students/register/delete", "DeleteStudentAsync", "StudentManagementEndpoints.cs", W),
        Rule("POST", "/api/v1/students/movements/record", "RecordMovementAsync", "StudentManagementEndpoints.cs", W),
        Rule("POST", "/api/v1/students/movements/correct", "CorrectMovementAsync", "StudentManagementEndpoints.cs", W),
        Rule("POST", "/api/v1/students/status/query", "QueryStatusAsync", "StudentManagementEndpoints.cs", Rq),
        Rule("POST", "/api/v1/students/status/bulk-update", "BulkUpdateStatusAsync", "StudentManagementEndpoints.cs", W),
        Rule("POST", "/api/v1/students/files/toggle", "ToggleFileAsync", "StudentManagementEndpoints.cs", W),
        Rule("POST", "/api/v1/students/files/bulk", "BulkUpsertFilesAsync", "StudentManagementEndpoints.cs", W),
        Rule("POST", "/api/v1/students/files/correct", "CorrectFileAsync", "StudentManagementEndpoints.cs", W),

        // StudentProfileFullEndpoints.cs (group /api/v1/student-profile)
        Rule("POST", "/api/v1/student-profile/tabs/save", "SaveTabAsync", "StudentProfileFullEndpoints.cs", W),
        Rule("POST", "/api/v1/student-profile/risk-snapshot", "SaveRiskSnapshotAsync", "StudentProfileFullEndpoints.cs", W),
        Rule("POST", "/api/v1/student-profile/issuance/prepare", "PrepareIssuanceAsync", "StudentProfileFullEndpoints.cs", W),
        Rule("POST", "/api/v1/student-profile/issuance/{id:int}/submitted", "MarkIssuanceSubmittedAsync", "StudentProfileFullEndpoints.cs", W),
        Rule("POST", "/api/v1/student-profile/issuance/{id:int}/cancelled", "MarkIssuanceCancelledAsync", "StudentProfileFullEndpoints.cs", W),
        Rule("POST", "/api/v1/student-profile/issuance/{id:int}/failed", "MarkIssuanceFailedAsync", "StudentProfileFullEndpoints.cs", W),

        // StudentTransferEndpoints.cs (group /api/v1/students/transfers)
        Rule("POST", "/api/v1/students/transfers/link", "LinkAsync", "StudentTransferEndpoints.cs", W),
        Rule("PUT", "/api/v1/students/transfers/documents", "SaveDocumentsAsync", "StudentTransferEndpoints.cs", W),

        // TimetableAndImportExtrasEndpoints.cs
        // (groups /api/v1/timetable/store and /api/v1/imports/fet-mappings)
        Rule("PUT", "/api/v1/timetable/store/document", "UpsertDocumentAsync", "TimetableAndImportExtrasEndpoints.cs", W),
        Rule("DELETE", "/api/v1/timetable/store/document", "DeleteDocumentAsync", "TimetableAndImportExtrasEndpoints.cs", W),
        Rule("POST", "/api/v1/timetable/store/audit", "RecordAuditAsync", "TimetableAndImportExtrasEndpoints.cs", U),
        Rule("PUT", "/api/v1/imports/fet-mappings/subject-aliases", "UpsertSubjectAliasAsync", "TimetableAndImportExtrasEndpoints.cs", W),
        Rule("PUT", "/api/v1/imports/fet-mappings/section-mappings", "UpsertSectionMappingAsync", "TimetableAndImportExtrasEndpoints.cs", W),

        // TimetableRedistributionEndpoints.cs (group /api/v1/timetable/redistribution)
        Rule("POST", "/api/v1/timetable/redistribution/grade-impact", "EvaluateGradeImpactAsync", "TimetableRedistributionEndpoints.cs", Rq),
        Rule("POST", "/api/v1/timetable/redistribution/save", "SaveRedistributionAsync", "TimetableRedistributionEndpoints.cs", W),

        // WeeklyAbsenceEndpoints.cs (absolute templates)
        Rule("POST", "/api/v1/absences/students/save", "SaveAnnualAbsenceAsync", "WeeklyAbsenceEndpoints.cs", W),
        Rule("DELETE", "/api/v1/absences/students/{id:long}", "DeleteAnnualAbsenceAsync", "WeeklyAbsenceEndpoints.cs", W),
        Rule("POST", "/api/v1/absences/students/delete-year", "DeleteAnnualAbsencesByYearAsync", "WeeklyAbsenceEndpoints.cs", W),

        // Tenancy/OfficeBindingEndpoints.cs (stage-08 repair):
        // auth group is OfficeBindingRequestGuard.BaseAuthPath
        // (/api/v1/auth/office-bindings), admin group is literal.
        Rule("POST", "/api/v1/auth/office-bindings/bind-directeur", "BindDirecteurAsync", "OfficeBindingEndpoints.cs", W),
        Rule("POST", "/api/v1/auth/office-bindings/redeem", "RedeemAsync", "OfficeBindingEndpoints.cs", W),
        Rule("POST", "/api/v1/admin/office-bindings/enrollments", "CreateEnrollmentAsync", "OfficeBindingEndpoints.cs", W),
        Rule("POST", "/api/v1/admin/office-bindings/{bindingId:guid}/revoke", "RevokeAsync", "OfficeBindingEndpoints.cs", W),
        Rule("POST", "/api/v1/admin/offices/{bindingId:guid}/reapprove", "ReapproveAsync", "OfficeSuspensionEndpoints.cs", W),
    ];

    /// <summary>
    /// Write areas outside the school-business inventory, each excluded for a
    /// stated reason. Anything under /api/v1/ that is neither a rule above
    /// nor listed here fails closed when the gate is on.
    /// </summary>
    public static IReadOnlyList<SubscriptionWriteExclusion> ExplicitExclusions { get; } =
    [
        new("POST", "/api/v1/platform", Exact: false,
            "Platform-operator procedure: renew/extend/suspend change subscriptions themselves; gating them by a tenant subscription would block renewal."),
        new("POST", "/api/v1/auth/invitations", Exact: false,
            "Feature-14 invitation activation procedure for AwaitingActivation tenants; no school session exists yet."),
        new("POST", "/api/v1/drafts/access", Exact: true,
            "Mints a per-user draft key and reads an idempotency outcome; performs no school business mutation (coordinator re-verification duty)."),
        new("POST", "/api/v1/office-telemetry", Exact: true,
            "Monitoring continuation: records in-memory office metrics only, no school database mutation."),
        new("POST", "/api/v1/office-realtime", Exact: false,
            "SignalR transport negotiation; live revalidation happens per office-watch tick (TenantOfficeWatchGate)."),
        new(null, "/monitor", Exact: false,
            "Monitoring console and its own login/logout identity, outside the school tenant pipeline."),
    ];

    /// <summary>The inventoried rules that must be write-gated.</summary>
    public static IEnumerable<SubscriptionWriteRouteRule> WriteGatedRules => Rules.Where(rule => rule.IsWriteGated);

    /// <summary>Classifies one request method/path pair (no IO, no store access).</summary>
    public static SubscriptionWriteClassification Classify(string? method, string? path)
    {
        string normalizedMethod = (method ?? string.Empty).Trim().ToUpperInvariant();
        if (normalizedMethod is not ("POST" or "PUT" or "DELETE" or "PATCH"))
        {
            return new SubscriptionWriteClassification(SubscriptionWriteClassificationOutcome.ReadMethod, null, null);
        }

        string normalizedPath = NormalizePath(path);
        foreach (SubscriptionWriteExclusion exclusion in ExplicitExclusions)
        {
            if ((exclusion.Method is null || string.Equals(exclusion.Method, normalizedMethod, StringComparison.Ordinal))
                && PathMatchesExclusion(normalizedPath, exclusion))
            {
                return new SubscriptionWriteClassification(SubscriptionWriteClassificationOutcome.ExplicitlyExcluded, null, exclusion);
            }
        }

        foreach (SubscriptionWriteRouteRule rule in Rules)
        {
            if (string.Equals(rule.Method, normalizedMethod, StringComparison.Ordinal)
                && TemplateMatches(rule.FullTemplate, normalizedPath))
            {
                return new SubscriptionWriteClassification(
                    rule.IsWriteGated
                        ? SubscriptionWriteClassificationOutcome.WriteGated
                        : SubscriptionWriteClassificationOutcome.WriteUngated,
                    rule,
                    null);
            }
        }

        return new SubscriptionWriteClassification(
            IsSchoolApiPath(normalizedPath)
                ? SubscriptionWriteClassificationOutcome.UnknownSchoolWrite
                : SubscriptionWriteClassificationOutcome.NonSchoolRequest,
            null,
            null);
    }

    private static string NormalizePath(string? path)
    {
        string value = (path ?? string.Empty).Trim();
        if (value.Length > 1 && value.EndsWith('/'))
        {
            value = value[..^1];
        }

        return value;
    }

    private static bool IsSchoolApiPath(string path)
    {
        string[] segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 2
            && string.Equals(segments[0], "api", StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[1], "v1", StringComparison.OrdinalIgnoreCase);
    }

    private static bool PathMatchesExclusion(string path, SubscriptionWriteExclusion exclusion)
    {
        if (string.Equals(path, exclusion.PathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !exclusion.Exact
            && path.StartsWith(exclusion.PathPrefix + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TemplateMatches(string template, string path)
    {
        string[] templateSegments = template.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string[] pathSegments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (templateSegments.Length != pathSegments.Length)
        {
            return false;
        }

        for (int i = 0; i < templateSegments.Length; i++)
        {
            string templateSegment = templateSegments[i];
            string pathSegment = pathSegments[i];
            if (templateSegment.StartsWith('{'))
            {
                if (pathSegment.Length == 0 || !ConstraintMatches(templateSegment, pathSegment))
                {
                    return false;
                }
            }
            else if (!string.Equals(templateSegment, pathSegment, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    // Route constraints used by the inventoried templates ({id:int},
    // {id:long}, {tenantId:guid} shapes) must hold, exactly as endpoint
    // routing would require; otherwise a parameter segment would swallow a
    // literal sibling segment (e.g. DELETE .../teachers/manage/affiliations).
    private static bool ConstraintMatches(string templateSegment, string pathSegment)
    {
        int colon = templateSegment.IndexOf(':');
        if (colon < 0)
        {
            return true;
        }

        string constraint = templateSegment[(colon + 1)..].TrimEnd('}');
        return constraint switch
        {
            "int" => int.TryParse(pathSegment, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out _),
            "long" => long.TryParse(pathSegment, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out _),
            "guid" => Guid.TryParse(pathSegment, out _),
            _ => true,
        };
    }
}

/// <summary>
/// Options for <see cref="SubscriptionWritePolicyMiddleware"/>. Bound by the
/// coordinator from the same configuration key as the router/gate flag
/// (<see cref="SubscriptionEnforcement.ProposedGateConfigurationKey"/>);
/// absent or false means the middleware is a pure pass-through.
/// </summary>
public sealed class SubscriptionWritePolicyOptions(bool enabled = false)
{
    /// <summary>True only when feature-15 enforcement was explicitly enabled.</summary>
    public bool Enabled { get; } = enabled;
}

/// <summary>DI registration for the wave-9 central write policy (coordinator-owned call site).</summary>
public static class SubscriptionWritePolicyServiceCollectionExtensions
{
    /// <summary>
    /// Registers policy options from
    /// <see cref="SubscriptionEnforcement.ProposedGateConfigurationKey"/>
    /// (default false). Registering alone changes no behaviour: the gate
    /// object (<see cref="SubscriptionWriteGate"/>) must be composed with the
    /// same flag value and the middleware installed by the coordinator.
    /// </summary>
    public static IServiceCollection AddSubscriptionWritePolicy(
        this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        bool enabled = configuration.GetValue<bool>(SubscriptionEnforcement.ProposedGateConfigurationKey);
        services.AddSingleton(new SubscriptionWritePolicyOptions(enabled));
        return services;
    }
}

/// <summary>
/// Central write-path enforcement: classifies every request once, then —
/// only for inventoried gated writes and only while enabled — requires the
/// resolved tenant's subscription to allow a write via
/// <see cref="SubscriptionWriteGate"/> before the endpoint handler runs.
/// Denials answer 403 carrying only the stable reason code. The tenant id
/// comes solely from the tenant binding set by tenant authentication (never
/// from client input); gate-on with no binding fails closed. Operational
/// state is passed as Active because a binding exists only after
/// TenantRouter has resolved the tenant operationally Active for this
/// request (non-Active resolutions never reach this middleware).
/// </summary>
public sealed class SubscriptionWritePolicyMiddleware
{
    private readonly RequestDelegate _next;
    private readonly Func<Guid, TenantOperationalState, CancellationToken, Task<SubscriptionEnforcementDecision>> _requireWriteAllowed;
    private readonly SubscriptionWritePolicyOptions _options;

    /// <summary>DI constructor used by <c>UseMiddleware&lt;SubscriptionWritePolicyMiddleware&gt;()</c>.</summary>
    public SubscriptionWritePolicyMiddleware(
        RequestDelegate next, SubscriptionWriteGate gate, SubscriptionWritePolicyOptions options)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(options);
        _next = next;
        _requireWriteAllowed = gate.RequireWriteAllowedAsync;
        _options = options;
    }

    /// <summary>Test/coordinator seam: any write-allowance delegate with the gate's shape.</summary>
    internal SubscriptionWritePolicyMiddleware(
        RequestDelegate next,
        Func<Guid, TenantOperationalState, CancellationToken, Task<SubscriptionEnforcementDecision>> requireWriteAllowed,
        SubscriptionWritePolicyOptions options)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(requireWriteAllowed);
        ArgumentNullException.ThrowIfNull(options);
        _next = next;
        _requireWriteAllowed = requireWriteAllowed;
        _options = options;
    }

    /// <summary>Applies the policy, then calls the next middleware/endpoint when allowed.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!_options.Enabled)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        SubscriptionWriteClassification classification =
            SubscriptionWritePolicy.Classify(context.Request.Method, context.Request.Path.Value);
        switch (classification.Outcome)
        {
            case SubscriptionWriteClassificationOutcome.WriteGated:
                TenantRequestBinding? binding = context.GetTenantBinding();
                if (binding is null)
                {
                    await DenyAsync(context, SubscriptionWritePolicy.TenantBindingMissingCode).ConfigureAwait(false);
                    return;
                }

                SubscriptionEnforcementDecision decision;
                try
                {
                    decision = await _requireWriteAllowed(
                        binding.TenantId, TenantOperationalState.Active, context.RequestAborted).ConfigureAwait(false);
                }
                catch (SubscriptionWriteDeniedException denied)
                {
                    await DenyAsync(context, denied.ReasonCode).ConfigureAwait(false);
                    return;
                }

                if (decision.IsGraceWarningRequired)
                {
                    context.Items[SubscriptionWritePolicy.GraceWarningItemKey] = true;
                }

                await _next(context).ConfigureAwait(false);
                return;

            case SubscriptionWriteClassificationOutcome.UnknownSchoolWrite:
                await DenyAsync(context, SubscriptionWritePolicy.UnknownWritePathCode).ConfigureAwait(false);
                return;

            default:
                await _next(context).ConfigureAwait(false);
                return;
        }
    }

    private static async Task DenyAsync(HttpContext context, string reasonCode)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        ApiErrorResponse error = new(
            reasonCode,
            "The subscription does not permit this write.",
            "Subscription",
            context.TraceIdentifier);
        await context.Response.WriteAsJsonAsync(error, cancellationToken: context.RequestAborted).ConfigureAwait(false);
    }
}
