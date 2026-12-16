// Batch-15 wave-8 write-path enforcement (feature 15): the write-path
// inventory plus the isWrite:true gate helper the coordinator calls from
// server write paths. DISABLED BY DEFAULT through the same gate as
// SubscriptionEnforcement: with the gate off this helper never queries the
// subscription store and allows exactly what TenantRouter allows today
// (operational Active, nothing else). It is NOT registered in Program.cs and
// no endpoint calls it yet; coordinator integration is a separate step (see
// the patch notes in the wave-8 agent-5 report). Audit writes, backups and
// authorized operator procedures are system continuations and must never be
// routed through this gate (SubscriptionEnforcement docs).
using Pencil2.Server.DirectorLicensing;

namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>
/// Classification of one HTTP write-verb route for subscription enforcement.
/// <see cref="BusinessWrite"/>, <see cref="ImportPreview"/> and
/// <see cref="SideEffectRead"/> are write-gated (<c>isWrite: true</c>);
/// <see cref="ReadQuery"/> routes that merely ride on POST for a body are
/// read-shaped; <see cref="Authentication"/> and
/// <see cref="AuditContinuation"/> routes stay available under a read-only
/// subscription (spec section 6.2).
/// </summary>
public enum SubscriptionWritePathKind
{
    BusinessWrite,
    ImportPreview,
    SideEffectRead,
    ReadQuery,
    Authentication,
    AuditContinuation,
}

/// <summary>
/// One inventoried write-verb route: the endpoint file that maps it today,
/// its route template as written in that file, the handler name, and its
/// subscription classification. Group prefixes are applied by the endpoint
/// files themselves and are not duplicated here.
/// </summary>
public sealed record SubscriptionWritePathEntry(
    string EndpointFile,
    string RouteTemplate,
    string HandlerName,
    SubscriptionWritePathKind Kind)
{
    /// <summary>True when the coordinator must enforce <c>isWrite: true</c>.</summary>
    public bool IsWriteGated =>
        Kind is SubscriptionWritePathKind.BusinessWrite
            or SubscriptionWritePathKind.ImportPreview
            or SubscriptionWritePathKind.SideEffectRead;
}

/// <summary>
/// Thrown by <see cref="SubscriptionWriteGate"/> when a write-shaped
/// operation is denied. Carries only the stable reason code: no tenant,
/// operator, payload or connection detail ever reaches this exception.
/// </summary>
public sealed class SubscriptionWriteDeniedException : InvalidOperationException
{
    public SubscriptionWriteDeniedException(string reasonCode)
        : base($"Subscription write denied ({reasonCode}).")
    {
        ReasonCode = reasonCode;
    }

    public string ReasonCode { get; }
}

/// <summary>
/// Point-by-point inventory of every POST/PUT/DELETE/PATCH route in
/// <c>dotnet/src/Pencil2.Server/Endpoints</c> (124 routes at wave-8 scan)
/// plus the four office-binding routes in
/// <c>dotnet/src/Pencil2.Server/Tenancy/OfficeBindingEndpoints.cs</c>
/// (129 entries including individual office reapproval),
/// classified for the coordinator's <c>isWrite: true</c> wiring. Classification
/// rules, applied handler by handler: mutations of school business data are
/// <see cref="SubscriptionWritePathKind.BusinessWrite"/>; staged import
/// previews that persist preview state are
/// <see cref="SubscriptionWritePathKind.ImportPreview"/>; pure compute
/// previews and body-carrying queries are
/// <see cref="SubscriptionWritePathKind.ReadQuery"/> (coordinator must
/// re-verify no persistence hides in those handlers before relying on this);
/// credential endpoints are <see cref="SubscriptionWritePathKind.Authentication"/>;
/// audit-recording endpoints are
/// <see cref="SubscriptionWritePathKind.AuditContinuation"/> (system
/// continuations, never gated). GET routes are read-shaped at resolve time;
/// the one known side effect on a read is calendar reconciliation inside
/// <c>SchoolCalendar</c> loads (spec section 6.2), which the coordinator must
/// classify at its call site, not here. Background writers are not HTTP
/// routes: they must call <see cref="SubscriptionWriteGate"/> with
/// <c>isWrite: true</c> once per tenant job before mutating.
/// </summary>
public static class SubscriptionWritePathInventory
{
    private static SubscriptionWritePathEntry E(string file, string route, string handler, SubscriptionWritePathKind kind) =>
        new(file, route, handler, kind);

    private static readonly SubscriptionWritePathKind W = SubscriptionWritePathKind.BusinessWrite;
    private static readonly SubscriptionWritePathKind P = SubscriptionWritePathKind.ImportPreview;
    private static readonly SubscriptionWritePathKind S = SubscriptionWritePathKind.SideEffectRead;
    private static readonly SubscriptionWritePathKind R = SubscriptionWritePathKind.ReadQuery;
    private static readonly SubscriptionWritePathKind A = SubscriptionWritePathKind.Authentication;
    private static readonly SubscriptionWritePathKind U = SubscriptionWritePathKind.AuditContinuation;

    /// <summary>Every write-verb route, grouped by endpoint file as mapped today.</summary>
    public static IReadOnlyList<SubscriptionWritePathEntry> Entries { get; } =
    [
        E("AuthEndpoints.cs", "/login", "LoginAsync", A),
        E("AuthEndpoints.cs", "/change-password", "ChangePasswordAsync", A),
        E("AuthEndpoints.cs", "/logout", "LogoutAsync", A),

        E("CalendarAndSettingsEndpoints.cs", "/calendar/years/{year}/transition", "TransitionSchoolYearAsync", W),
        E("CalendarAndSettingsEndpoints.cs", "/settings/school-identity", "SaveSchoolIdentityAsync", W),
        E("CalendarAndSettingsEndpoints.cs", "/admin/users/{userId:long}/revoke-sessions", "RevokeUserSessionsAsync", W),
        E("CalendarAndSettingsEndpoints.cs", "/admin/users", "CreateUserAsync", W),
        E("CalendarAndSettingsEndpoints.cs", "/admin/users/{userId:long}/profile", "UpdateUserProfileAsync", W),
        E("CalendarAndSettingsEndpoints.cs", "/admin/users/{userId:long}/role", "SetUserRoleAsync", W),
        E("CalendarAndSettingsEndpoints.cs", "/admin/users/{userId:long}/disabled", "SetUserDisabledAsync", W),
        E("CalendarAndSettingsEndpoints.cs", "/admin/users/{userId:long}/reset-password", "ResetUserPasswordAsync", W),
        E("CalendarAndSettingsEndpoints.cs", "/settings/kv/{key}", "SetSettingValueAsync", W),

        E("ClassCouncilOverviewEndpoints.cs", "/review", "SaveDraftReviewAsync", W),
        E("ClassCouncilOverviewEndpoints.cs", "/approve", "ApproveDecisionsAsync", W),
        E("ClassCouncilOverviewEndpoints.cs", "/revise", "CreateRevisionAsync", W),

        E("CorrespondenceEndpoints.cs", "/letters", "SaveLetterAsync", W),
        E("CorrespondenceEndpoints.cs", "/letters/batch", "SaveBatchAsync", W),
        E("CorrespondenceEndpoints.cs", "/letters/{id:long}/mark-printed", "MarkPrintedAsync", W),
        E("CorrespondenceEndpoints.cs", "/letters/mark-printed-batch", "MarkPrintedBatchAsync", W),

        // Route template is composed by the endpoint file (variable `route`).
        E("DailyAbsencesEndpoints.cs", "(composed route)", "SaveDailyAbsencesAsync", W),
        E("DailyAbsencesEndpoints.cs", "/absences/historical-correct", "CorrectHistoricalDayAsync", W),
        E("DailyAbsencesEndpoints.cs", "/corrections/prepare", "PrepareCorrection", S),

        E("GradeStoreEndpoints.cs", "/list", "ListAsync", R),
        E("GradeStoreEndpoints.cs", "/zero-grades", "ListZeroGradesAsync", R),
        E("GradeStoreEndpoints.cs", "/resolve-teacher", "ResolveTeacherAsync", R),
        E("GradeStoreEndpoints.cs", "/save", "SaveAsync", W),
        E("GradeStoreEndpoints.cs", "/save-many", "SaveManyAsync", W),
        E("GradeStoreEndpoints.cs", "/{id:int}", "DeleteAsync", W),
        E("GradeStoreEndpoints.cs", "/preview-reassignment", "PreviewReassignmentAsync", R),
        E("GradeStoreEndpoints.cs", "/reassign-teacher", "ReassignTeacherAsync", W),
        E("GradeStoreEndpoints.cs", "/correct", "CorrectAsync", W),
        E("GradeStoreEndpoints.cs", "/teacher-correct", "CorrectTeacherAsync", W),

        E("GradeWorkflowEndpoints.cs", "/periodic-sheets/screen", "BuildPeriodicSheetAsync", R),
        E("GradeWorkflowEndpoints.cs", "/results/screen", "GetClassResultsAsync", R),
        E("GradeWorkflowEndpoints.cs", "/exam-paper-tracking/screen", "GetExamPaperTrackingAsync", R),
        E("GradeWorkflowEndpoints.cs", "/exam-paper-tracking/record", "RecordExamPaperReceiptAsync", W),
        E("GradeWorkflowEndpoints.cs", "/exam-paper-tracking/correct", "CorrectExamPaperReceiptAsync", W),

        E("ImportCenterEndpoints.cs", "/preview", "PreviewAsync", P),
        E("ImportCenterEndpoints.cs", "/commit", "CommitAsync", W),
        E("ImportCenterEndpoints.cs", "/massar-roster/commit", "CommitMassarRosterAsync", W),
        E("ImportCenterEndpoints.cs", "/grades/{batchId:int}/undo", "UndoGradeImportAsync", W),
        E("ImportCenterEndpoints.cs", "/departed-status", "UpdateDepartedStatusAsync", W),

        E("ImportStagingEndpoints.cs", "/stage", "StageUploadAsync", W),
        E("ImportStagingEndpoints.cs", "/leases/acquire", "AcquireLeaseAsync", W),
        E("ImportStagingEndpoints.cs", "/leases/heartbeat", "HeartbeatLeaseAsync", W),
        E("ImportStagingEndpoints.cs", "/leases/release", "ReleaseLeaseAsync", W),

        E("InspectorEndpoints.cs", "/query", "QueryAsync", R),
        E("InspectorEndpoints.cs", "/save", "SaveAsync", W),
        E("InspectorEndpoints.cs", "/remove", "RemoveAsync", W),

        E("MassarRosterPreviewEndpoints.cs", "/preview", "PreviewAsync", P),

        E("OrientationEndpoints.cs", "/choices", "SaveChoicesAsync", W),
        E("OrientationEndpoints.cs", "/approve", "ApproveDecisionAsync", W),
        E("OrientationEndpoints.cs", "/reopen", "ReopenDecisionAsync", W),

        E("ReferenceDataEndpoints.cs", "/coefficients/upsert", "UpsertCoefficientAsync", W),
        E("ReferenceDataEndpoints.cs", "/exam-counts/upsert", "UpsertExamCountAsync", W),
        E("ReferenceDataEndpoints.cs", "/weights/upsert", "UpsertWeightAsync", W),
        E("ReferenceDataEndpoints.cs", "/coefficients/reset", "ResetCoefficientAsync", W),
        E("ReferenceDataEndpoints.cs", "/exam-counts/reset", "ResetExamCountAsync", W),
        E("ReferenceDataEndpoints.cs", "/weights/reset", "ResetWeightAsync", W),
        E("ReferenceDataEndpoints.cs", "/labels/update", "UpdateLabelAsync", W),
        E("ReferenceDataEndpoints.cs", "/labels/reset", "ResetLabelAsync", W),

        E("RosterEndpoints.cs", "/list", "ListStudentsAsync", R),
        E("RosterEndpoints.cs", "/search", "SearchStudentsAsync", R),
        E("RosterEndpoints.cs", "/students", "ArchiveStudentAsync", W),
        E("RosterEndpoints.cs", "/teachers", "ArchiveTeacherAsync", W),

        E("SchoolFileEndpoints.cs", "/prepare", "PrepareAsync", W),
        E("SchoolFileEndpoints.cs", "/adopt", "AdoptAsync", W),
        E("SchoolFileEndpoints.cs", "/correct", "CorrectAsync", W),
        E("SchoolFileEndpoints.cs", "/dispatch", "DispatchAsync", W),
        E("SchoolFileEndpoints.cs", "/receive", "ReceiveAsync", W),

        E("StaffAttendanceAndTeachersEndpoints.cs", "/query", "QueryAttendanceAsync", R),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/affected-sections", "GetAffectedSectionsAsync", R),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/schedule", "GetScheduleAsync", R),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/schedulable-dates", "GetSchedulableDatesAsync", R),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/impact", "PreviewAbsenceImpactAsync", R),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/save", "SaveAttendanceAsync", W),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/update", "UpdateAttendanceAsync", W),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/{id:int}", "DeleteAttendanceAsync", W),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/add", "AddTeacherAsync", W),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/update", "UpdateTeacherAsync", W),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/{id:int}", "SoftDeleteTeacherAsync", W),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/delete-year", "SoftDeleteTeachersByYearAsync", W),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/profile", "SaveTeacherProfileDetailsAsync", W),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/affiliations/upsert", "UpsertTeacherAffiliationAsync", W),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/affiliations", "DeleteManualTeacherAffiliationAsync", W),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/affiliations/audit", "AuditTeacherAffiliationAsync", R),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/assignments/decision", "UpdateAssignmentDecisionAsync", W),
        E("StaffAttendanceAndTeachersEndpoints.cs", "/assignments/suggestions", "AddAssignmentSuggestionsAsync", W),

        E("StaffOperationsEndpoints.cs", "/compensation/seed", "SeedCompensationAsync", W),
        E("StaffOperationsEndpoints.cs", "/compensation/toggle", "ToggleCompensationAsync", W),
        E("StaffOperationsEndpoints.cs", "/daily-report/notes", "CreateDailyReportNoteAsync", W),
        E("StaffOperationsEndpoints.cs", "/daily-report/notes/{noteKey}", "UpdateDailyReportNoteAsync", W),
        E("StaffOperationsEndpoints.cs", "/daily-report/notes/{noteKey}", "DeleteDailyReportNoteAsync", W),
        E("StaffOperationsEndpoints.cs", "/work-certificates/issue", "IssueWorkCertificateAsync", W),
        E("StaffOperationsEndpoints.cs", "/work-certificates/remove", "RemoveWorkCertificatesAsync", W),
        E("StaffOperationsEndpoints.cs", "/minutes/layout", "SaveStaffMinutesLayoutAsync", W),

        E("StudentAccessOutputEndpoints.cs", "/api/v1/students/access-codes/output-audit", "RecordAsync", U),

        E("StudentManagementEndpoints.cs", "/register/code-cycle-lookup", "GetCodeCycleLookupAsync", R),
        E("StudentManagementEndpoints.cs", "/register/save", "SaveStudentAsync", W),
        E("StudentManagementEndpoints.cs", "/register/delete", "DeleteStudentAsync", W),
        E("StudentManagementEndpoints.cs", "/movements/record", "RecordMovementAsync", W),
        E("StudentManagementEndpoints.cs", "/movements/correct", "CorrectMovementAsync", W),
        E("StudentManagementEndpoints.cs", "/status/query", "QueryStatusAsync", R),
        E("StudentManagementEndpoints.cs", "/status/bulk-update", "BulkUpdateStatusAsync", W),
        E("StudentManagementEndpoints.cs", "/files/toggle", "ToggleFileAsync", W),
        E("StudentManagementEndpoints.cs", "/files/bulk", "BulkUpsertFilesAsync", W),
        E("StudentManagementEndpoints.cs", "/files/correct", "CorrectFileAsync", W),

        E("StudentProfileFullEndpoints.cs", "/tabs/save", "SaveTabAsync", W),
        E("StudentProfileFullEndpoints.cs", "/risk-snapshot", "SaveRiskSnapshotAsync", W),
        E("StudentProfileFullEndpoints.cs", "/issuance/prepare", "PrepareIssuanceAsync", W),
        E("StudentProfileFullEndpoints.cs", "/issuance/{id:int}/submitted", "MarkIssuanceSubmittedAsync", W),
        E("StudentProfileFullEndpoints.cs", "/issuance/{id:int}/cancelled", "MarkIssuanceCancelledAsync", W),
        E("StudentProfileFullEndpoints.cs", "/issuance/{id:int}/failed", "MarkIssuanceFailedAsync", W),

        E("StudentTransferEndpoints.cs", "/link", "LinkAsync", W),
        E("StudentTransferEndpoints.cs", "/documents", "SaveDocumentsAsync", W),

        E("TimetableAndImportExtrasEndpoints.cs", "/document", "UpsertDocumentAsync", W),
        E("TimetableAndImportExtrasEndpoints.cs", "/document", "DeleteDocumentAsync", W),
        E("TimetableAndImportExtrasEndpoints.cs", "/audit", "RecordAuditAsync", U),
        E("TimetableAndImportExtrasEndpoints.cs", "/subject-aliases", "UpsertSubjectAliasAsync", W),
        E("TimetableAndImportExtrasEndpoints.cs", "/section-mappings", "UpsertSectionMappingAsync", W),

        E("TimetableRedistributionEndpoints.cs", "/grade-impact", "EvaluateGradeImpactAsync", R),
        E("TimetableRedistributionEndpoints.cs", "/save", "SaveRedistributionAsync", W),

        E("WeeklyAbsenceEndpoints.cs", "/api/v1/absences/students/save", "SaveAnnualAbsenceAsync", W),
        E("WeeklyAbsenceEndpoints.cs", "/api/v1/absences/students/{id:long}", "DeleteAnnualAbsenceAsync", W),
        E("WeeklyAbsenceEndpoints.cs", "/api/v1/absences/students/delete-year", "DeleteAnnualAbsencesByYearAsync", W),

        // Tenancy/OfficeBindingEndpoints.cs (stage-08 repair, V12/V25):
        // binding an office workstation (directeur bind or enrollment
        // redemption) persists a new tenant binding, issuing an enrollment
        // token persists tenant state, and revoking a binding mutates it.
        // All four are therefore write-gated BusinessWrites — creating
        // office bindings is denied while the entitlement is read-only,
        // exactly like creating any other tenant state, and an unclassified
        // office route would fail closed as UnknownSchoolWrite instead.
        // Templates are file-local, as elsewhere in this inventory; the
        // bind/redeem pair rides on the pre-session enrollment paths, so
        // the host must route those through the write policy for the gate
        // to bite there (parent wiring).
        E("OfficeBindingEndpoints.cs", "/bind-directeur", "BindDirecteurAsync", W),
        E("OfficeBindingEndpoints.cs", "/redeem", "RedeemAsync", W),
        E("OfficeBindingEndpoints.cs", "/enrollments", "CreateEnrollmentAsync", W),
        E("OfficeBindingEndpoints.cs", "/{bindingId:guid}/revoke", "RevokeAsync", W),
        E("OfficeSuspensionEndpoints.cs", "/{bindingId:guid}/reapprove", "ReapproveAsync", W),
    ];

    /// <summary>
    /// The entries the coordinator must gate with <c>isWrite: true</c> before
    /// any mutation (BusinessWrite + ImportPreview + SideEffectRead).
    /// </summary>
    public static IEnumerable<SubscriptionWritePathEntry> WriteGatedEntries =>
        Entries.Where(entry => entry.IsWriteGated);
}

/// <summary>
/// Live <c>isWrite</c> gate for coordinator call sites: loads the tenant's
/// subscription from the registry store (gate on only — zero subscription
/// queries while the gate is off, matching <c>TenantRouter</c>), then applies
/// <see cref="SubscriptionEnforcement.Decide"/> with the resolved tenant id
/// binding. Operational precedence is inherited from that decision:
/// suspension/maintenance deny regardless of subscription, a renewed
/// subscription never overrides them, and Unknown/missing contracts deny
/// everything while the gate is on. Call once per tenant operation, before
/// the mutation; never cache the decision across requests.
/// <para>
/// Stage-08 seam (parent wiring): when an
/// <see cref="ITenantEntitlementEvaluator"/> is composed, it governs
/// instead — per-tenant Legacy/Shadow/Personal/Frozen mode decides (see
/// <see cref="DirectorEntitlementEvaluator"/>), the legacy side only where
/// the mode consults it. The evaluator carries its own legacy gate flag,
/// so <paramref name="gateEnabled"/> is then ignored by this gate except
/// as the historical default. Legacy-governed outcomes are returned
/// verbatim from the evaluator's legacy decision (identical behaviour to
/// the store-only path); Personal/Frozen outcomes are bridged onto
/// <see cref="SubscriptionEnforcementDecision"/> with only the stable
/// reason code crossing the boundary. Absent an evaluator (every current
/// call site) behaviour is exactly the store-only path above.
/// </para>
/// </summary>
public sealed class SubscriptionWriteGate
{
    private readonly RegistrySubscriptionStore _store;
    private readonly TimeProvider _clock;
    private readonly bool _gateEnabled;
    private readonly ITenantEntitlementEvaluator? _entitlements;

    public SubscriptionWriteGate(RegistrySubscriptionStore store, TimeProvider? clock, bool gateEnabled)
        : this(store, clock, gateEnabled, entitlements: null)
    {
    }

    /// <summary>
    /// Evaluator-composed gate (stage-08 seam for the parent host; internal
    /// because the evaluator belongs to the director-licensing assembly
    /// surface). When <paramref name="entitlements"/> is supplied it
    /// governs; the store/clock/flag remain for the legacy-only path.
    /// </summary>
    internal SubscriptionWriteGate(
        RegistrySubscriptionStore store,
        TimeProvider? clock,
        bool gateEnabled,
        ITenantEntitlementEvaluator? entitlements)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _clock = clock ?? TimeProvider.System;
        _gateEnabled = gateEnabled;
        _entitlements = entitlements;
    }

    /// <summary>
    /// Requires writes to be allowed for <paramref name="tenantId"/>; returns
    /// the decision (including the grace-warning flag) or throws
    /// <see cref="SubscriptionWriteDeniedException"/> carrying only the stable
    /// reason code.
    /// </summary>
    public async Task<SubscriptionEnforcementDecision> RequireWriteAllowedAsync(
        Guid tenantId,
        TenantOperationalState operational,
        CancellationToken ct = default)
    {
        SubscriptionEnforcementDecision decision = await EvaluateAsync(tenantId, operational, isWrite: true, ct)
            .ConfigureAwait(false);
        if (!decision.Allowed)
        {
            throw new SubscriptionWriteDeniedException(decision.ReasonCode);
        }

        return decision;
    }

    /// <summary>
    /// Requires the given read/write shape to be allowed; returns the decision
    /// or throws <see cref="SubscriptionWriteDeniedException"/>. Reads under
    /// an effective ReadOnly/Expired subscription are allowed; Unknown or
    /// missing contracts deny reads too while the gate is on.
    /// </summary>
    public async Task<SubscriptionEnforcementDecision> RequireAllowedAsync(
        Guid tenantId,
        TenantOperationalState operational,
        bool isWrite,
        CancellationToken ct = default)
    {
        SubscriptionEnforcementDecision decision = await EvaluateAsync(tenantId, operational, isWrite, ct)
            .ConfigureAwait(false);
        if (!decision.Allowed)
        {
            throw new SubscriptionWriteDeniedException(decision.ReasonCode);
        }

        return decision;
    }

    private async Task<SubscriptionEnforcementDecision> EvaluateAsync(
        Guid tenantId,
        TenantOperationalState operational,
        bool isWrite,
        CancellationToken ct)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        if (_entitlements is not null)
        {
            DirectorEntitlementDecision decision = await _entitlements
                .EvaluateAsync(tenantId, operational, isWrite, ct).ConfigureAwait(false);
            return BridgeEntitlementDecision(decision, operational, isWrite);
        }

        RegistrySubscriptionRecord? subscription = null;
        if (_gateEnabled)
        {
            subscription = await _store.GetAsync(tenantId, ct).ConfigureAwait(false);
        }

        return SubscriptionEnforcement.Decide(
            operational,
            subscription,
            tenantId,
            _clock.GetUtcNow(),
            isWrite,
            _gateEnabled);
    }

    private static SubscriptionEnforcementDecision BridgeEntitlementDecision(
        DirectorEntitlementDecision decision,
        TenantOperationalState operational,
        bool isWrite)
    {
        // Legacy-governed modes (Legacy and Shadow) return the legacy
        // decision verbatim: identical allowances, reason codes and grace
        // handling to the store-only path above.
        if (decision.GoverningSource == DirectorEntitlementSource.Legacy
            && decision.LegacyDecision is not null)
        {
            return decision.LegacyDecision;
        }

        TenantOperationalState normalizedOperational =
            Enum.IsDefined(operational) ? operational : TenantOperationalState.Unknown;
        SubscriptionState effective = decision.GoverningSource switch
        {
            DirectorEntitlementSource.Personal when decision.PersonalAllowed == true
                => SubscriptionState.Active,
            DirectorEntitlementSource.Personal when decision.IsReadOnlyOutcome
                => SubscriptionState.Expired,
            _ => SubscriptionState.Unknown,
        };
        return new SubscriptionEnforcementDecision(
            normalizedOperational,
            effective,
            Allowed: decision.Allowed,
            IsWrite: isWrite,
            GateEnabled: decision.GateEnabled,
            IsGraceWarningRequired: decision.IsGraceWarningRequired,
            ReasonCode: decision.ReasonCode,
            Detail: decision.Detail);
    }
}
