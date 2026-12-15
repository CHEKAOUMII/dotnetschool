using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Absences;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.ImportCenter.Ppr;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Contracts;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Resources;

namespace Pencil2.Server.ImportCenter;

/// <summary>
/// Authenticated caller for server Import Center endpoints. Values come from the
/// validated server session and headers, never from untrusted request payloads.
/// </summary>
public sealed record ImportCenterCaller(
    long ActorUserId,
    string SessionTokenHash,
    string CycleCode,
    string SchoolYear);

public sealed record ImportCenterPreviewWork(
    ImportCenterStagedPreviewResponse? Preview,
    ImportCenterRefusal? Refusal);

public sealed record ImportCenterCommitWork(
    ImportCenterCommitResponse? Commit,
    ImportCenterRefusal? Refusal);

public sealed record ImportCenterRefusal(
    int StatusCode,
    string ErrorCode,
    string Message,
    ImportFailure? Failure = null);

/// <summary>
/// Server-side orchestration for <c>settings-imports</c> and <c>students-roster-preview</c> commit,
/// backed by the shared <see cref="ImportStageStore"/>, <see cref="IServerStagedUploadStore"/>,
/// <see cref="IImportLeaseManager"/>, and <see cref="ImportPipeline"/>.
/// </summary>
public sealed class ServerImportCenterService
{
    private const int StreamBufferSize = 81920;

    private static readonly IReadOnlyList<ImportKind> SupportedKinds =
    [
        ImportKind.MassarStudents,
        ImportKind.PprTeachers,
        ImportKind.FetTimetable,
        ImportKind.Grades,
        ImportKind.Absences,
        ImportKind.StudentStatus,
        ImportKind.StudentArrivals,
        ImportKind.StudentDepartures,
    ];

    private readonly IServerStagedUploadStore _uploads;
    private readonly IImportLeaseManager _leaseManager;
    private readonly ImportStageStore _stages;
    private readonly IActorProvider _actor;
    private readonly IDbContextFactory<Pencil2DbContext> _dbFactory;
    private readonly AmbientDbScope _dbScope;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAcademicWriteGuard _guard;
    private readonly ISchoolIdentityStore _schoolIdentityStore;
    private readonly IStudentRepository _studentRepo;
    private readonly IStudentTransferStore _transferStore;
    private readonly GradeService _gradeService;
    private readonly IGradeStore _gradeStore;
    private readonly IGradeImportStore _gradeImportStore;
    private readonly IGradeImportUndo _gradeImportUndo;
    private readonly AbsenceService _absenceService;
    private readonly IAbsenceRepository _absenceRepo;
    private readonly ITeacherRepository _teacherRepo;
    private readonly IAffiliationRepository _affiliationRepo;
    private readonly AffiliationService _affiliationService;
    private readonly ITeacherImportStore _teacherImportStore;
    private readonly ITimetableDataStore _timetableDataStore;
    private readonly ISubjectAliasStore _subjectAliasStore;
    private readonly ISectionStore _sectionStore;
    private readonly IFetSectionMappingStore _fetSectionMappingStore;
    private readonly IImportBatchStore _batchStore;
    private readonly IImportBatchHistoryReader _batchHistoryReader;
    private readonly IImportAuditSink _importAuditSink;
    private readonly IAuditReader _auditReader;
    private readonly TimeProvider _clock;
    private readonly IServerCorrectionTokenService? _correctionTokens;
    private readonly TenantFileLayout? _tenantFiles;
    private readonly TenantOperationScope? _tenantScope;
    private readonly TenantImportDestinationGuard? _tenantDestinationGuard;

    public ServerImportCenterService(
        IServerStagedUploadStore uploads,
        IImportLeaseManager leaseManager,
        ImportStageStore stages,
        IActorProvider actor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        AmbientDbScope dbScope,
        IUnitOfWork unitOfWork,
        IAcademicWriteGuard guard,
        ISchoolIdentityStore schoolIdentityStore,
        IStudentRepository studentRepo,
        IStudentTransferStore transferStore,
        GradeService gradeService,
        IGradeStore gradeStore,
        IGradeImportStore gradeImportStore,
        IGradeImportUndo gradeImportUndo,
        AbsenceService absenceService,
        IAbsenceRepository absenceRepo,
        ITeacherRepository teacherRepo,
        IAffiliationRepository affiliationRepo,
        AffiliationService affiliationService,
        ITeacherImportStore teacherImportStore,
        ITimetableDataStore timetableDataStore,
        ISubjectAliasStore subjectAliasStore,
        ISectionStore sectionStore,
        IFetSectionMappingStore fetSectionMappingStore,
        IImportBatchStore batchStore,
        IImportBatchHistoryReader batchHistoryReader,
        IImportAuditSink importAuditSink,
        IAuditReader auditReader,
        TimeProvider? clock = null,
        IServerCorrectionTokenService? correctionTokens = null,
        TenantFileLayout? tenantFiles = null,
        TenantOperationScope? tenantScope = null,
        TenantImportDestinationGuard? tenantDestinationGuard = null)
    {
        if ((tenantFiles is null) != (tenantScope is null))
        {
            throw new ArgumentException(
                "Tenant file layout and tenant operation scope must be supplied together.",
                nameof(tenantFiles));
        }
        _uploads = uploads ?? throw new ArgumentNullException(nameof(uploads));
        _leaseManager = leaseManager ?? throw new ArgumentNullException(nameof(leaseManager));
        _stages = stages ?? throw new ArgumentNullException(nameof(stages));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _dbFactory = dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));
        _dbScope = dbScope ?? throw new ArgumentNullException(nameof(dbScope));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _schoolIdentityStore = schoolIdentityStore ?? throw new ArgumentNullException(nameof(schoolIdentityStore));
        _studentRepo = studentRepo ?? throw new ArgumentNullException(nameof(studentRepo));
        _transferStore = transferStore ?? throw new ArgumentNullException(nameof(transferStore));
        _gradeService = gradeService ?? throw new ArgumentNullException(nameof(gradeService));
        _gradeStore = gradeStore ?? throw new ArgumentNullException(nameof(gradeStore));
        _gradeImportStore = gradeImportStore ?? throw new ArgumentNullException(nameof(gradeImportStore));
        _gradeImportUndo = gradeImportUndo ?? throw new ArgumentNullException(nameof(gradeImportUndo));
        _absenceService = absenceService ?? throw new ArgumentNullException(nameof(absenceService));
        _absenceRepo = absenceRepo ?? throw new ArgumentNullException(nameof(absenceRepo));
        _teacherRepo = teacherRepo ?? throw new ArgumentNullException(nameof(teacherRepo));
        _affiliationRepo = affiliationRepo ?? throw new ArgumentNullException(nameof(affiliationRepo));
        _affiliationService = affiliationService ?? throw new ArgumentNullException(nameof(affiliationService));
        _teacherImportStore = teacherImportStore ?? throw new ArgumentNullException(nameof(teacherImportStore));
        _timetableDataStore = timetableDataStore ?? throw new ArgumentNullException(nameof(timetableDataStore));
        _subjectAliasStore = subjectAliasStore ?? throw new ArgumentNullException(nameof(subjectAliasStore));
        _sectionStore = sectionStore ?? throw new ArgumentNullException(nameof(sectionStore));
        _fetSectionMappingStore = fetSectionMappingStore ?? throw new ArgumentNullException(nameof(fetSectionMappingStore));
        _batchStore = batchStore ?? throw new ArgumentNullException(nameof(batchStore));
        _batchHistoryReader = batchHistoryReader ?? throw new ArgumentNullException(nameof(batchHistoryReader));
        _importAuditSink = importAuditSink ?? throw new ArgumentNullException(nameof(importAuditSink));
        _auditReader = auditReader ?? throw new ArgumentNullException(nameof(auditReader));
        _clock = clock ?? TimeProvider.System;
        _correctionTokens = correctionTokens;
        _tenantFiles = tenantFiles;
        _tenantScope = tenantScope;
        _tenantDestinationGuard = tenantDestinationGuard;
    }

    public static string PreviewRootDirectory { get; } =
        Path.Combine(Path.GetTempPath(), "pencil2-import-center-preview");

    public async Task<ImportCenterStateResponse> GetStateAsync(
        ImportCenterCaller caller,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        EnsureCaller(caller);

        string schoolYear = SchoolYearCalendar.ValidateSchoolYear(caller.SchoolYear);
        string cycleCode = caller.CycleCode.Trim();

        return await _dbScope.ReadAsync(async token =>
        {
            SchoolIdentity identity = await _schoolIdentityStore.GetAsync(token).ConfigureAwait(false);
            (string yearState, DateTime? reopenUntilUtc) =
                await ReadYearStateAsync(schoolYear, token).ConfigureAwait(false);

            int studentsCount = await _studentRepo.CountTotalAsync(schoolYear, cycleCode, token).ConfigureAwait(false);
            int gradesCount = await _gradeService.CountAsync(schoolYear, token).ConfigureAwait(false);
            int absencesCount = await _absenceService.CountAsync(schoolYear, token).ConfigureAwait(false);

            IReadOnlyList<Teacher> teachers = await _teacherImportStore
                .ListByYearAsync(schoolYear, token)
                .ConfigureAwait(false);
            int ministryTeachersCount = teachers.Count(teacher =>
                string.Equals(teacher.Source, "agent_xml", StringComparison.Ordinal));

            TimetableDataRow? timetable = await _timetableDataStore
                .GetAsync(schoolYear, cycleCode, token)
                .ConfigureAwait(false);
            FetPendingSummary? fetSummary = timetable is null ? null : TryReadFetSummary(timetable.DataJson);

            IReadOnlyList<ImportBatchSummary> attempts = await _batchHistoryReader
                .ListInScopeAsync(
                    caller.ActorUserId,
                    schoolYear,
                    cycleCode,
                    ImportBatchHistoryService.DefaultListLimit,
                    token)
                .ConfigureAwait(false);

            IReadOnlyList<AuditLogEntry> rawLogs = await _auditReader
                .ListAsync(["Student", "Grade", "Absence", "ImportRun"], pageSize: 15, cancellationToken: token)
                .ConfigureAwait(false);
            List<ImportAuditEntryDto> auditLogs = rawLogs
                .Where(log => log.CycleCode is null
                    || string.Equals(log.CycleCode, cycleCode, StringComparison.OrdinalIgnoreCase))
                .Select(static log => new ImportAuditEntryDto(
                    log.Id,
                    log.UtcAt,
                    log.ActorUserId,
                    log.Action,
                    log.EntityType,
                    log.EntityId,
                    log.CycleCode,
                    log.AfterJson,
                    log.Reason))
                .ToList();

            HashSet<int> gradeBatchIds = attempts
                .Where(attempt => attempt.GradeBatchId.HasValue)
                .Select(attempt => attempt.GradeBatchId!.Value)
                .ToHashSet();
            foreach (ImportAuditEntryDto log in auditLogs)
            {
                if (string.Equals(log.EntityType, "Grade", StringComparison.Ordinal)
                    && int.TryParse(log.EntityId, NumberStyles.Integer, CultureInfo.InvariantCulture, out int batchId))
                {
                    gradeBatchIds.Add(batchId);
                }
            }

            List<int> undoableBatchIds = [];
            if (gradeBatchIds.Count > 0)
            {
                try
                {
                    IReadOnlySet<int> undoable = await _gradeImportUndo
                        .ListUndoableAsync(schoolYear, gradeBatchIds, token)
                        .ConfigureAwait(false);
                    undoableBatchIds.AddRange(undoable.OrderBy(static id => id));
                }
                catch (AuthorizationException)
                {
                    // Users without Capability.GradesWrite can still inspect history without undo buttons.
                }
            }

            return new ImportCenterStateResponse(
                CycleCode: cycleCode,
                SchoolYear: schoolYear,
                InstitutionCode: _tenantScope?.RequireCurrent().RegisteredSchoolCode
                    ?? (string.IsNullOrWhiteSpace(identity.SchoolCode) ? null : identity.SchoolCode),
                InstitutionName: string.IsNullOrWhiteSpace(identity.SchoolName) ? null : identity.SchoolName,
                SchoolYearState: yearState,
                ReopenUntilUtc: reopenUntilUtc,
                StudentsCount: studentsCount,
                MinistryTeachersCount: ministryTeachersCount,
                IsFetTimetableLoaded: fetSummary is not null,
                FetTeacherCount: fetSummary?.TeacherCount,
                FetUnresolvedTeacherCount: fetSummary?.UnresolvedTeacherCount ?? 0,
                FetUnresolvedSubjectCount: fetSummary?.UnresolvedSubjectCount ?? 0,
                FetUnresolvedSectionCount: fetSummary?.UnresolvedSectionCount ?? 0,
                GradesCount: gradesCount,
                AbsencesCount: absencesCount,
                AvailableKinds: SupportedKinds,
                Attempts: attempts,
                AuditLogs: auditLogs,
                UndoableGradeBatchIds: undoableBatchIds);
        }, ct).ConfigureAwait(false);
    }

    public async Task<ImportCenterPreviewWork> PreviewAsync(
        ImportCenterCaller caller,
        ImportCenterStagedPreviewRequest? request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        EnsureCaller(caller);

        if (request is null)
        {
            return RefusedPreview(StatusCodes.Status400BadRequest, "INVALID_INPUT", "Request body is required.");
        }

        if (!ImportTargetKinds.IsSupported(request.Kind))
        {
            return RefusedPreview(
                StatusCodes.Status400BadRequest,
                ImportErrorCodes.ImportUnavailable,
                $"Import kind '{request.Kind}' is not supported on the server.");
        }

        if (string.IsNullOrWhiteSpace(request.UploadId))
        {
            return RefusedPreview(StatusCodes.Status400BadRequest, "UPLOAD_ID_REQUIRED", "UploadId is required.");
        }

        if (AuthorizeDestinationConfirmation(caller, request.SchoolYear, request.CycleCode) is { } mismatch)
        {
            return new ImportCenterPreviewWork(null, mismatch);
        }

        string uploadId = request.UploadId.Trim();
        string targetKind = ImportTargetKinds.ForKind(request.Kind);
        string workspaceRoot = ResolvePreviewWorkspaceRoot();
        string workspace = CreateWorkspace(workspaceRoot);
        try
        {
            string materializedPath;
            await using (StagedUploadClaim claim = await _uploads.OpenVerifiedClaimAsync(
                uploadId,
                caller.ActorUserId,
                caller.SessionTokenHash.Trim(),
                caller.CycleCode.Trim(),
                caller.SchoolYear.Trim(),
                targetKind,
                ct).ConfigureAwait(false))
            {
                materializedPath = await MaterializeAsync(
                    claim,
                    Path.Combine(workspace, SanitizeFileName(claim.OriginalFileName)),
                    ct).ConfigureAwait(false);
            }

            DateTime? lastImportUtc = await FindLastSuccessfulImportUtcAsync(
                caller,
                request.Kind,
                ct).ConfigureAwait(false);

            // In multi-school hosting the destination identity is read from the
            // current tenant's own school identity, never trusted from the request.
            string institutionCode = request.InstitutionCode?.Trim() ?? string.Empty;
            string institutionName = request.InstitutionName?.Trim() ?? string.Empty;
            string? destinationCode = null;
            string? destinationName = null;
            SchoolIdentity? tenantIdentity = null;
            if (_tenantScope is not null)
            {
                tenantIdentity = await _dbScope.ReadAsync(
                    token => _schoolIdentityStore.GetAsync(token), ct).ConfigureAwait(false);
                destinationCode = _tenantScope.RequireCurrent().RegisteredSchoolCode
                    ?? (string.IsNullOrWhiteSpace(tenantIdentity.SchoolCode) ? null : tenantIdentity.SchoolCode.Trim());
                string normalizedDestName = SchoolIdentity.NormalizeDocumentSchoolName(tenantIdentity.SchoolName);
                destinationName = normalizedDestName.Length == 0 ? null : normalizedDestName;
                institutionCode = destinationCode ?? string.Empty;
                institutionName = destinationName ?? string.Empty;
            }

            ImportContext context = new(
                caller.SchoolYear.Trim(),
                institutionCode,
                caller.CycleCode.Trim(),
                caller.ActorUserId,
                LastImportUtc: lastImportUtc,
                InstitutionName: institutionName);

            ImportPipeline pipeline = BuildPipeline(batchStore: null);
            ImportPreview preview = await _dbScope.ReadAsync(
                token => pipeline.PreviewAsync(request.Kind, materializedPath, context, token),
                ct).ConfigureAwait(false);

            if (preview.Failure is not null || preview.Review is null || preview.Token is null)
            {
                ImportFailure failure = preview.Failure ?? new ImportFailure(
                    ImportErrorCodes.Unknown,
                    ImportSaveState.NoneSaved,
                    Path.GetFileName(materializedPath),
                    []);
                string message = failure.Details.Count == 0
                    ? failure.Code
                    : string.Join(" ", failure.Details);
                return new ImportCenterPreviewWork(
                    null,
                    new ImportCenterRefusal(StatusCodes.Status422UnprocessableEntity, failure.Code, message, failure));
            }

            string? destinationStatus = null;
            bool? isProvisional = null;
            SchoolNameSuggestionDto? schoolNameSuggestion = null;
            if (_tenantDestinationGuard is not null && _tenantScope is not null)
            {
                ImportStage? staged = _stages.Peek(preview.Token);
                if (staged is not null)
                {
                    TenantImportDestinationDecision decision =
                        await _tenantDestinationGuard.EvaluateAsync(staged, ct).ConfigureAwait(false);
                    destinationStatus = decision.Status.ToString();
                    destinationCode = decision.DestinationInstitutionCode ?? destinationCode;
                    destinationName = decision.DestinationInstitutionName ?? destinationName;
                    isProvisional = tenantIdentity?.IsSchoolNameProvisional == true ? true : null;
                    schoolNameSuggestion = BuildSchoolNameSuggestion(decision, tenantIdentity, _actor.Current);
                }
            }

            ImportReviewReport sanitizedReview = preview.Review with { ValidationPayload = null };
            ImportCenterStagedPreviewResponse response = new(
                ImportCenterStagedPreviewResponse.PreviewOutcome,
                uploadId,
                request.Kind,
                sanitizedReview.FileName,
                preview.SourceSha256?.ToLowerInvariant(),
                caller.CycleCode.Trim(),
                caller.SchoolYear.Trim(),
                targetKind,
                preview.Token.Id,
                sanitizedReview)
            {
                DestinationSchoolCode = destinationCode,
                DestinationSchoolName = destinationName,
                DestinationStatus = destinationStatus,
                IsDestinationSchoolNameProvisional = isProvisional,
                SchoolNameSuggestion = schoolNameSuggestion,
            };
            return new ImportCenterPreviewWork(response, null);
        }
        finally
        {
            DeleteWorkspace(workspace, workspaceRoot);
        }
    }

    public async Task<ImportCenterCommitWork> CommitAsync(
        ImportCenterCaller caller,
        ImportCenterCommitRequest? request,
        Func<IResult, CancellationToken, Task>? writeIdempotencyOutcome = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        EnsureCaller(caller);

        if (request is null)
        {
            return RefusedCommit(StatusCodes.Status400BadRequest, "INVALID_INPUT", "Request body is required.");
        }

        if (!ImportTargetKinds.IsSupported(request.Kind))
        {
            return RefusedCommit(
                StatusCodes.Status400BadRequest,
                ImportErrorCodes.ImportUnavailable,
                $"Import kind '{request.Kind}' is not supported on the server.");
        }

        if (string.IsNullOrWhiteSpace(request.StageToken))
        {
            return RefusedCommit(StatusCodes.Status400BadRequest, "STAGE_TOKEN_REQUIRED", "StageToken is required.");
        }

        if (AuthorizeDestinationConfirmation(caller, request.SchoolYear, request.CycleCode) is { } mismatch)
        {
            return new ImportCenterCommitWork(null, mismatch);
        }

        if (ValidateSchoolNameDecisionInput(request.SchoolNameDecision) is { } inputRefusal)
        {
            return inputRefusal;
        }

        ImportStageToken stageToken = new(request.StageToken.Trim());
        ImportStage? peeked = _stages.Claim(stageToken, out string? claimError);
        if (peeked is null)
        {
            string refusalCode = claimError ?? ImportErrorCodes.StageExpired;
            ImportFailure failure = new(refusalCode, ImportSaveState.NoneSaved, null, []);
            return new ImportCenterCommitWork(
                null,
                new ImportCenterRefusal(StatusCodes.Status422UnprocessableEntity, refusalCode, refusalCode, failure));
        }

        string? targetSchoolNameToSave = null;
        // Multi-school destination check (T26): a file that explicitly belongs to a
        // different school is never committed here, and a file without verifiable
        // school evidence needs the authorized user's explicit confirmation. The
        // claim is released either way, so no tenant row changes on refusal.
        if (_tenantDestinationGuard is not null && _tenantScope is not null)
        {
            TenantImportDestinationDecision decision;
            try
            {
                decision = await _tenantDestinationGuard.EvaluateAsync(peeked, ct).ConfigureAwait(false);
            }
            catch
            {
                _stages.Release(stageToken);
                throw;
            }
            if (decision.Status == TenantImportDestinationStatus.BlockedExplicitMismatch
                || (decision.Status == TenantImportDestinationStatus.ConfirmationRequired && !request.ChangesConfirmed))
            {
                _stages.Release(stageToken);
                ImportFailure failure = new(
                    ImportErrorCodes.InstitutionCodeMismatch,
                    ImportSaveState.NoneSaved,
                    peeked.FileName,
                    [decision.Message]);
                return new ImportCenterCommitWork(
                    null,
                    new ImportCenterRefusal(
                        StatusCodes.Status422UnprocessableEntity,
                        ImportErrorCodes.InstitutionCodeMismatch,
                        decision.Message,
                        failure));
            }

            if (ResolveTargetSchoolName(request.SchoolNameDecision, decision, peeked.FileName, out targetSchoolNameToSave) is { } nameRefusal)
            {
                _stages.Release(stageToken);
                return nameRefusal;
            }
        }
        else if (request.SchoolNameDecision is { Action: not SchoolNameUpdateAction.KeepCurrent } nonTenantNameDecision)
        {
            SchoolIdentity currentIdentity = await _dbScope.ReadAsync(
                token => _schoolIdentityStore.GetAsync(token), ct).ConfigureAwait(false);
            TenantImportDestinationDecision localDecision = TenantImportDestinationGuard.Evaluate(peeked, currentIdentity);
            if (ResolveTargetSchoolName(nonTenantNameDecision, localDecision, peeked.FileName, out targetSchoolNameToSave) is { } nameRefusal)
            {
                _stages.Release(stageToken);
                return nameRefusal;
            }
        }

        // Phase 1: staged-input preparation. Owns the peeked stage claim until
        // it transfers ownership to the pipeline, plus any re-materialized file.
        (PreparedImportCommit? prepared, ImportCenterCommitWork? preparationRefusal) =
            await PrepareStagedCommitAsync(caller, request, stageToken, peeked, ct).ConfigureAwait(false);
        if (preparationRefusal is not null || prepared is null)
        {
            return preparationRefusal ?? RefusedCommit(
                StatusCodes.Status422UnprocessableEntity,
                ImportErrorCodes.StageExpired,
                ImportErrorCodes.StageExpired);
        }

        using PreparedImportCommit preparedCommit = prepared;
        // Phase 2: transactional execution. The lease, the fencing check, the
        // data writes, the audit/terminal attempt outcome, and the complete
        // replay response (including departed students) share one transaction.
        ImportCenterCommitWork work = await ExecuteTransactionalCommitAsync(
            preparedCommit,
            caller,
            request,
            targetSchoolNameToSave,
            writeIdempotencyOutcome,
            ct).ConfigureAwait(false);

        // Phase 3: post-commit cleanup. Runs only after the data transaction
        // committed, so a cleanup failure cannot lose the recorded response.
        if (work.Commit is not null)
        {
            await CleanupAfterCommitAsync(preparedCommit, caller).ConfigureAwait(false);
        }

        return work;
    }

    /// <summary>
    /// Validates the peeked stage against the commit request and re-materializes
    /// a missing source file from the staged upload when needed. On success the
    /// stage claim is released (ownership passes to the pipeline's own claim)
    /// and the returned <see cref="PreparedImportCommit"/> owns the workspace.
    /// </summary>
    private async Task<(PreparedImportCommit? Prepared, ImportCenterCommitWork? Refusal)> PrepareStagedCommitAsync(
        ImportCenterCaller caller,
        ImportCenterCommitRequest request,
        ImportStageToken stageToken,
        ImportStage stage,
        CancellationToken ct)
    {
        string? materializedWorkspace = null;
        string? materializedParentRoot = null;
        try
        {
            if (stage.Kind != request.Kind)
            {
                _stages.Release(stageToken);
                return (null, RefusedCommit(
                    StatusCodes.Status400BadRequest,
                    "IMPORT_KIND_MISMATCH",
                    "The staged preview kind does not match the commit request."));
            }

            if (stage.Context.ActorUserId != 0 && stage.Context.ActorUserId != caller.ActorUserId)
            {
                _stages.Release(stageToken);
                return (null, RefusedCommit(
                    StatusCodes.Status403Forbidden,
                    ImportErrorCodes.Forbidden,
                    "The staged preview does not belong to the active user."));
            }

            if (!string.Equals(stage.Context.CycleCode?.Trim(), caller.CycleCode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                _stages.Release(stageToken);
                return (null, RefusedCommit(
                    StatusCodes.Status400BadRequest,
                    ImportErrorCodes.CycleMismatch,
                    "The staged preview education cycle does not match the active cycle."));
            }

            if (!string.Equals(stage.Context.SchoolYear?.Trim(), caller.SchoolYear.Trim(), StringComparison.Ordinal))
            {
                _stages.Release(stageToken);
                return (null, RefusedCommit(
                    StatusCodes.Status400BadRequest,
                    ImportErrorCodes.SchoolYearMismatch,
                    "The staged preview school year does not match the active school year."));
            }

            string? uploadId = string.IsNullOrWhiteSpace(request.UploadId) ? null : request.UploadId.Trim();
            string targetKind = ImportTargetKinds.ForKind(request.Kind);

            if (!string.IsNullOrWhiteSpace(stage.SourcePath) && !File.Exists(stage.SourcePath))
            {
                if (uploadId is null)
                {
                    _stages.Release(stageToken);
                    ImportFailure sourceMissing = new(ImportErrorCodes.SourceChanged, ImportSaveState.NoneSaved, stage.FileName, []);
                    return (null, new ImportCenterCommitWork(
                        null,
                        new ImportCenterRefusal(
                            StatusCodes.Status422UnprocessableEntity,
                            ImportErrorCodes.SourceChanged,
                            ImportErrorCodes.SourceChanged,
                            sourceMissing)));
                }

                string targetPath = ValidateTempMaterializationPath(stage.SourcePath);
                materializedWorkspace = Path.GetDirectoryName(targetPath)!;
                materializedParentRoot = Path.GetDirectoryName(materializedWorkspace)!;
                Directory.CreateDirectory(materializedWorkspace);

                await using StagedUploadClaim claim = await _uploads.OpenVerifiedClaimAsync(
                    uploadId,
                    caller.ActorUserId,
                    caller.SessionTokenHash.Trim(),
                    caller.CycleCode.Trim(),
                    caller.SchoolYear.Trim(),
                    targetKind,
                    ct).ConfigureAwait(false);

                if (stage.SourceSha256 is not null
                    && !string.Equals(claim.ContentSha256, stage.SourceSha256, StringComparison.OrdinalIgnoreCase))
                {
                    _stages.Release(stageToken);
                    DeleteWorkspace(materializedWorkspace, materializedParentRoot);
                    materializedWorkspace = null;
                    ImportFailure digestMismatch = new(ImportErrorCodes.SourceChanged, ImportSaveState.NoneSaved, stage.FileName, []);
                    return (null, new ImportCenterCommitWork(
                        null,
                        new ImportCenterRefusal(
                            StatusCodes.Status422UnprocessableEntity,
                            ImportErrorCodes.SourceChanged,
                            ImportErrorCodes.SourceChanged,
                            digestMismatch)));
                }

                await MaterializeAsync(claim, targetPath, ct).ConfigureAwait(false);
            }

            _stages.Release(stageToken);
            PreparedImportCommit prepared = new(
                stageToken,
                stage,
                uploadId,
                targetKind,
                materializedWorkspace,
                materializedParentRoot);
            materializedWorkspace = null;
            return (prepared, null);
        }
        catch
        {
            _stages.Release(stageToken);
            if (materializedWorkspace is not null && materializedParentRoot is not null)
            {
                DeleteWorkspace(materializedWorkspace, materializedParentRoot);
            }

            throw;
        }
    }

    /// <summary>
    /// Runs the import pipeline inside its single data transaction. The leased
    /// batch store owns the lease and heartbeat for the duration of this phase;
    /// disposing it stops renewal and releases the lease
    /// only after the transaction has committed or rolled back.
    /// </summary>
    private async Task<ImportCenterCommitWork> ExecuteTransactionalCommitAsync(
        PreparedImportCommit prepared,
        ImportCenterCaller caller,
        ImportCenterCommitRequest request,
        string? targetSchoolNameToSave,
        Func<IResult, CancellationToken, Task>? writeIdempotencyOutcome,
        CancellationToken ct)
    {
        ImportCenterCommitResponse? response = null;

        await using LeasedImportBatchStore leasedBatchStore = new(
            _batchStore,
            _leaseManager,
            _dbScope,
            _clock,
            caller.ActorUserId,
            caller.CycleCode.Trim(),
            caller.SchoolYear.Trim(),
            prepared.TargetKind);
        ImportPipeline pipeline = BuildPipeline(leasedBatchStore, CaptureResponseAsync);
        (ImportCommitResult? result, ImportFailure? failure) = await ExecuteCommitWithOptionalCorrectionAsync(
            pipeline,
            prepared.StageToken,
            request.Kind,
            caller,
            request.ChangesConfirmed,
            request.ConfirmedCorrection,
            ct).ConfigureAwait(false);

        if (result is null)
        {
            ImportFailure resolvedFailure = failure ?? new ImportFailure(
                ImportErrorCodes.Unknown,
                ImportSaveState.NoneSaved,
                prepared.Stage.FileName,
                []);
            string message = resolvedFailure.Details.Count == 0
                ? resolvedFailure.Code
                : string.Join(" ", resolvedFailure.Details);
            return new ImportCenterCommitWork(
                null,
                new ImportCenterRefusal(
                    StatusCodes.Status422UnprocessableEntity,
                    resolvedFailure.Code,
                    message,
                    resolvedFailure));
        }

        return new ImportCenterCommitWork(
            response ?? throw new InvalidOperationException("The import transaction did not produce a replay response."),
            null);

        // The original HTTP response and every replay use the same snapshot.
        // A retried data transaction replaces the previous, rolled-back snapshot.
        async Task CaptureResponseAsync(ImportCommitResult committed, CancellationToken token)
        {
            if (targetSchoolNameToSave is not null)
            {
                SchoolIdentity currentIdentity = await _schoolIdentityStore.GetAsync(token).ConfigureAwait(false);
                await _schoolIdentityStore.SaveAsync(
                    currentIdentity with
                    {
                        SchoolName = targetSchoolNameToSave,
                        IsSchoolNameProvisional = false,
                    },
                    token).ConfigureAwait(false);
            }

            var departed = await ComputeDepartedStudentsInTransactionAsync(caller, request.Kind, committed, token)
                .ConfigureAwait(false);
            response = new ImportCenterCommitResponse(ImportCenterCommitResponse.CommittedOutcome, committed, departed)
            {
                UpdatedSchoolName = targetSchoolNameToSave,
            };
            if (writeIdempotencyOutcome is not null)
            {
                await writeIdempotencyOutcome(Results.Ok(response), token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Computes departed students from the roster as written by this same
    /// transaction, so the recorded replay response carries them even when the
    /// HTTP response is lost after commit.
    /// </summary>
    private async Task<IReadOnlyList<ImportDepartedStudentDto>> ComputeDepartedStudentsInTransactionAsync(
        ImportCenterCaller caller,
        ImportKind kind,
        ImportCommitResult result,
        CancellationToken ct)
    {
        if (kind != ImportKind.MassarStudents
            || result.StudentCoverage is not { FileCodes.Count: > 0 } coverage)
        {
            return [];
        }

        IReadOnlyList<Student> activeStudents = await _studentRepo
            .GetActiveCodesAsync(caller.SchoolYear.Trim(), caller.CycleCode.Trim(), ct)
            .ConfigureAwait(false);
        return DepartedStudentsDetector.Find(coverage, activeStudents)
            .Select(static s => new ImportDepartedStudentDto(s.Id, s.Code, s.FullName, s.Section))
            .ToList();
    }

    /// <summary>
    /// Post-commit cleanup only: consumes the staged upload after the data
    /// transaction (and its recorded replay response) has committed. A cleanup
    /// failure here must never affect the committed outcome.
    /// </summary>
    private async Task CleanupAfterCommitAsync(PreparedImportCommit prepared, ImportCenterCaller caller)
    {
        if (prepared.UploadId is not { } uploadId)
        {
            return;
        }

        try
        {
            await _uploads.ConsumeAndDeleteAsync(
                uploadId,
                caller.ActorUserId,
                caller.SessionTokenHash.Trim(),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (StagedUploadAccessException)
        {
            // Upload may already be consumed or expired; commit already succeeded.
        }
    }

    /// <summary>
    /// Owns the re-materialized source workspace for one commit. The stage
    /// claim is owned by preparation until transfer, then by the pipeline.
    /// </summary>
    private sealed class PreparedImportCommit(
        ImportStageToken stageToken,
        ImportStage stage,
        string? uploadId,
        string targetKind,
        string? workspace,
        string? workspaceRoot) : IDisposable
    {
        public ImportStageToken StageToken { get; } = stageToken;

        public ImportStage Stage { get; } = stage;

        public string? UploadId { get; } = uploadId;

        public string TargetKind { get; } = targetKind;

        private string? Workspace { get; } = workspace;

        private string? WorkspaceRoot { get; } = workspaceRoot;

        public void Dispose()
        {
            if (Workspace is not null && WorkspaceRoot is not null)
            {
                DeleteWorkspace(Workspace, WorkspaceRoot);
            }
        }
    }

    public async Task<GradeUndoResult> UndoGradeImportAsync(
        ImportCenterCaller caller,
        int batchId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        EnsureCaller(caller);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchId);

        string schoolYear = SchoolYearCalendar.ValidateSchoolYear(caller.SchoolYear);
        return await _gradeImportUndo.UndoLatestAsync(schoolYear, batchId, ct).ConfigureAwait(false);
    }

    public async Task<ImportDepartedStatusResponse> UpdateDepartedStatusAsync(
        ImportCenterCaller caller,
        ImportDepartedStatusRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        EnsureCaller(caller);

        AccessPolicy.Require(_actor.Current, Capability.ImportWrite);
        string schoolYear = SchoolYearCalendar.ValidateSchoolYear(caller.SchoolYear);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, schoolYear));

        if (!string.Equals(cycle, caller.CycleCode.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        if (request.Items is null || request.Items.Count == 0)
        {
            return new ImportDepartedStatusResponse(0);
        }

        if (request.Items.Count > Student.MaxStatusBulkBatch)
        {
            throw new StudentValidationException(
                "حجم الدفعة يتجاوز الحد الأقصى المسموح به (500).",
                "STUDENT_STATUS_BATCH_SIZE_EXCEEDED");
        }

        List<(long StudentId, string Status)> items = new(request.Items.Count);
        foreach (ImportDepartedStatusItemDto item in request.Items)
        {
            if (item.StudentId <= 0 || !StudentStatusCodes.IsValid(item.Status))
            {
                throw new BusinessRuleException("معطيات تحيين وضعية التلميذ غير صالحة.", "INVALID_STUDENT_STATUS");
            }

            items.Add((item.StudentId, item.Status.Trim()));
        }

        int updated = await _unitOfWork.ExecuteAsync(async token =>
        {
            long[] targetIds = items
                .Select(item => item.StudentId)
                .Where(id => id > 0 && id <= int.MaxValue)
                .Distinct()
                .ToArray();
            IReadOnlyList<StudentRecordYear> recordYears = await _studentRepo
                .ListRecordYearsByIdsAsync(targetIds, cycle, token)
                .ConfigureAwait(false);
            if (recordYears.Any(row =>
                    !string.Equals(row.SchoolYear, schoolYear, StringComparison.Ordinal)))
            {
                throw new BusinessRuleException(
                    "لا يمكن تحديث وضعية تلاميذ خارج سنة الجلسة المحددة.",
                    "SESSION_SCHOOL_YEAR_MISMATCH");
            }

            return await _studentRepo.UpdateStatusBulkAsync(items, cycle, token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        return new ImportDepartedStatusResponse(updated);
    }

    private Task<(ImportCommitResult? Result, ImportFailure? Failure)> ExecuteCommitWithOptionalCorrectionAsync(
        ImportPipeline pipeline,
        ImportStageToken stageToken,
        ImportKind kind,
        ImportCenterCaller caller,
        bool changesConfirmed,
        ConfirmedCorrectionEnvelope? correctionEnvelope,
        CancellationToken ct)
    {
        if (correctionEnvelope is null || _correctionTokens is null)
        {
            return pipeline.CommitAsync(stageToken, changesConfirmed, ct);
        }

        CorrectionOperation expectedOperation = new(
            Name: "import-center-commit",
            SchoolYear: caller.SchoolYear.Trim(),
            CycleCode: caller.CycleCode.Trim(),
            Capability: Capability.ImportWrite,
            Target: new CorrectionTarget("ImportCenter", kind.ToString(), stageToken.Id));

        return _correctionTokens.ExecuteWithConfirmedCorrectionAsync(
            correctionEnvelope,
            expectedOperation,
            token => pipeline.CommitAsync(stageToken, changesConfirmed, token),
            ct);
    }

    private ImportPipeline BuildPipeline(
        IImportBatchStore? batchStore,
        Func<ImportCommitResult, CancellationToken, Task>? beforeDataCommitCallback = null)
    {
        IImportReader[] readers =
        [
            new XlsxReader(),
            new XlsReader(),
            new CsvReader(),
            new NotesCcReader(),
            new PprXmlReader(),
            new FetReader(),
            new MassarAbsenceReader(),
            new MassarStudentTransferReader(ImportKind.StudentArrivals),
            new MassarStudentTransferReader(ImportKind.StudentDepartures),
        ];

        IImportValidator[] validators =
        [
            new StudentsValidator(_studentRepo),
            new StudentStatusValidator(_studentRepo),
            new StudentTransferImport(ImportKind.StudentArrivals, _transferStore, _studentRepo, _guard),
            new StudentTransferImport(ImportKind.StudentDepartures, _transferStore, _studentRepo, _guard),
            new GradesValidator(_studentRepo, _gradeStore, _guard),
            new PprTeachersValidator(_teacherRepo, _affiliationRepo),
            new FetTimetableValidator(_teacherImportStore, _timetableDataStore, _subjectAliasStore),
            new AbsencesValidator(_studentRepo, _absenceRepo, _guard),
        ];

        IImportCommitter[] committers =
        [
            new StudentsCommitter(_studentRepo),
            new StudentStatusCommitter(_studentRepo),
            new StudentTransferImport(ImportKind.StudentArrivals, _transferStore, _studentRepo, _guard),
            new StudentTransferImport(ImportKind.StudentDepartures, _transferStore, _studentRepo, _guard),
            new GradesCommitter(_gradeService, _gradeImportStore, _unitOfWork, _clock),
            new PprTeachersCommitter(_teacherImportStore, _affiliationService, _affiliationRepo, _unitOfWork, _actor),
            new FetTimetableCommitter(
                _timetableDataStore,
                _teacherImportStore,
                _unitOfWork,
                _subjectAliasStore,
                workspaceSession: null,
                _clock,
                _sectionStore,
                _fetSectionMappingStore),
            new AbsencesCommitter(_absenceService, _unitOfWork, _actor),
        ];

        return new ImportPipeline(
            readers: readers,
            validators: validators,
            committers: committers,
            actor: _actor,
            auditSink: batchStore is null ? null : _importAuditSink,
            unitOfWork: batchStore is null ? null : _unitOfWork,
            stages: _stages,
            guard: _guard,
            batchStore: batchStore,
            clock: _clock,
            beforeDataCommitCallback: batchStore is null ? null : beforeDataCommitCallback);
    }

    private async Task<(string State, DateTime? ReopenUntilUtc)> ReadYearStateAsync(
        string schoolYear,
        CancellationToken ct)
    {
        await using Pencil2DbContext db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        SchoolYearRow? row = await db.SchoolYears
            .AsNoTracking()
            .FirstOrDefaultAsync(y => y.SchoolYear == schoolYear, ct)
            .ConfigureAwait(false);

        SchoolYearCalendar calendar = row is null
            ? SchoolYearCalendar.CreateDefault(schoolYear)
            : new SchoolYearCalendar(
                SchoolYear: row.SchoolYear,
                StartDate: row.StartDate,
                EndDate: row.EndDate,
                ClosedAt: row.ClosedAt,
                ReopenedByUserId: row.ReopenedByUserId,
                ReopenedAt: row.ReopenedAt,
                ReopenUntil: row.ReopenUntil,
                ReopenReason: row.ReopenReason,
                Id: row.Id,
                PersistedState: row.State);

        SchoolYearState evaluated = SchoolYearStateEvaluator.EvaluateState(calendar, _clock.GetLocalNow());
        string stateText = evaluated switch
        {
            SchoolYearState.Preparing => "preparing",
            SchoolYearState.Active => "active",
            SchoolYearState.Closed => "closed",
            SchoolYearState.Reopened => "reopened",
            _ => "preparing",
        };
        DateTime? reopenUntil = evaluated == SchoolYearState.Reopened ? calendar.ReopenUntil : null;
        return (stateText, reopenUntil);
    }

    private async Task<DateTime?> FindLastSuccessfulImportUtcAsync(
        ImportCenterCaller caller,
        ImportKind kind,
        CancellationToken ct)
    {
        IReadOnlyList<ImportBatchSummary> recent = await _batchHistoryReader
            .ListInScopeAsync(
                caller.ActorUserId,
                caller.SchoolYear.Trim(),
                caller.CycleCode.Trim(),
                ImportBatchHistoryService.DefaultListLimit,
                ct)
            .ConfigureAwait(false);
        string kindName = kind.ToString();
        return recent
            .Where(attempt =>
                string.Equals(attempt.Kind, kindName, StringComparison.Ordinal)
                && attempt.Status is ImportBatchStatus.Succeeded or ImportBatchStatus.Partial
                && attempt.FinishedAtUtc.HasValue)
            .OrderByDescending(attempt => attempt.FinishedAtUtc)
            .Select(attempt => attempt.FinishedAtUtc)
            .FirstOrDefault();
    }

    private void EnsureCaller(ImportCenterCaller caller)
    {
        if (caller.ActorUserId <= 0 || string.IsNullOrWhiteSpace(caller.SessionTokenHash))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (string.IsNullOrWhiteSpace(caller.CycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        ActorContext actor = _actor.Current;
        if (actor.UserId <= 0)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (actor.UserId != caller.ActorUserId)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        AccessPolicy.Require(actor, Capability.ImportWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        if (!string.Equals(cycle, caller.CycleCode.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }
    }

    private static ImportCenterRefusal? AuthorizeDestinationConfirmation(
        ImportCenterCaller caller,
        string? confirmedYearRaw,
        string? confirmedCycleRaw)
    {
        string? confirmedYear = Normalize(confirmedYearRaw);
        if (confirmedYear is not null
            && !string.Equals(confirmedYear, caller.SchoolYear.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return new ImportCenterRefusal(
                StatusCodes.Status400BadRequest,
                "SCHOOL_YEAR_MISMATCH",
                "The request school year does not match the authorized school year.");
        }

        string? confirmedCycle = Normalize(confirmedCycleRaw);
        if (confirmedCycle is not null
            && !string.Equals(confirmedCycle, caller.CycleCode.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return new ImportCenterRefusal(
                StatusCodes.Status400BadRequest,
                "CYCLE_MISMATCH",
                "The request education cycle does not match the authorized education cycle.");
        }

        return null;
    }

    private static async Task<string> MaterializeAsync(
        StagedUploadClaim claim,
        string targetPath,
        CancellationToken ct)
    {
        using IncrementalHash hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        FileStreamOptions streamOptions = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = StreamBufferSize,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        };
        if (!OperatingSystem.IsWindows())
        {
            streamOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using (FileStream output = new(targetPath, streamOptions))
        {
            byte[] buffer = new byte[StreamBufferSize];
            while (true)
            {
                int read = await claim.Content.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                hasher.AppendData(buffer.AsSpan(0, read));
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }

            await output.FlushAsync(ct).ConfigureAwait(false);
        }

        string actualHash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        if (!string.Equals(actualHash, claim.ContentSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new StagedUploadAccessException(
                StatusCodes.Status403Forbidden,
                StagedUploadAccessException.IntegrityMismatchErrorCode,
                "The staged upload bytes do not match the recorded digest.");
        }

        return targetPath;
    }

    private string ResolvePreviewWorkspaceRoot() =>
        _tenantScope is null
            ? PreviewRootDirectory
            : _tenantFiles!.ImportPreviewsDirectory(_tenantScope.RequireCurrent().TenantId);

    private string ValidateTempMaterializationPath(string candidatePath)
    {
        string fullTarget = Path.GetFullPath(candidatePath);
        string tempRoot = Path.GetFullPath(Path.GetTempPath())
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        bool underTemp = fullTarget.StartsWith(tempRoot, comparison);
        bool underTenantWorkspace = _tenantScope is not null
            && _tenantScope.RequireCurrent() is { } tenant
            && fullTarget.StartsWith(
                _tenantFiles!.ImportPreviewsDirectory(tenant.TenantId) + Path.DirectorySeparatorChar,
                comparison);
        if (!underTemp && !underTenantWorkspace)
        {
            throw new StagedUploadAccessException(
                StatusCodes.Status403Forbidden,
                StagedUploadAccessException.IntegrityMismatchErrorCode,
                "Staged source path escapes the server temporary directory.");
        }

        return fullTarget;
    }

    private static string CreateWorkspace(string rootDirectory)
    {
        string workspace = Path.Combine(rootDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        return workspace;
    }

    private static void DeleteWorkspace(string workspace, string rootDirectory)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(workspace))
                {
                    Directory.Delete(workspace, recursive: true);
                }

                if (Directory.Exists(rootDirectory)
                    && !Directory.EnumerateFileSystemEntries(rootDirectory).Any())
                {
                    Directory.Delete(rootDirectory, recursive: false);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 2)
                {
                    return;
                }

                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
    }

    private static string SanitizeFileName(string originalFileName)
    {
        string name = Path.GetFileName(originalFileName.Trim());
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
        {
            return "import.bin";
        }

        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        return name.Length <= 120 ? name : name[..120];
    }

    internal static SchoolNameSuggestionDto? BuildSchoolNameSuggestion(
        TenantImportDestinationDecision decision,
        SchoolIdentity? identity,
        ActorContext actor)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(actor);

        if (decision.Status != TenantImportDestinationStatus.Allowed
            || !decision.HasMatchingOfficialCode
            || string.IsNullOrWhiteSpace(decision.ConsistentFileSchoolName)
            || SchoolIdentity.IsPlaceholderSchoolName(decision.ConsistentFileSchoolName)
            || !AccessPolicy.IsAllowed(actor, Capability.SchoolSettingsWrite))
        {
            return null;
        }

        string extracted = decision.ConsistentFileSchoolName.Trim();
        string current = SchoolIdentity.NormalizeDocumentSchoolName(identity?.SchoolName);
        bool isProvisional = identity?.IsSchoolNameProvisional == true;
        if (!isProvisional && string.Equals(extracted, current, StringComparison.Ordinal))
        {
            return null;
        }

        string sourceLabel = string.IsNullOrWhiteSpace(decision.FileSchoolNameSource)
            ? "بيانات الملف المستورد"
            : decision.FileSchoolNameSource;
        return new SchoolNameSuggestionDto(current, extracted, sourceLabel, CanApply: true);
    }

    private ImportCenterCommitWork? ValidateSchoolNameDecisionInput(SchoolNameUpdateDecisionDto? decision)
    {
        if (decision is null || decision.Action == SchoolNameUpdateAction.KeepCurrent)
        {
            return null;
        }

        // Non-director importers cannot mutate document identity even via crafted requests.
        AccessPolicy.Require(_actor.Current, Capability.SchoolSettingsWrite);

        if (decision.Action == SchoolNameUpdateAction.AdoptExtracted)
        {
            return null;
        }

        if (decision.Action == SchoolNameUpdateAction.EditManually)
        {
            string normalized = SchoolIdentity.NormalizeDocumentSchoolName(decision.ManualSchoolName);
            if (normalized.Length == 0)
            {
                return RefusedCommit(
                    StatusCodes.Status400BadRequest,
                    "INVALID_SCHOOL_NAME",
                    "يرجى إدخال اسم مؤسسة صالح قبل اعتماد التعديل.");
            }

            return null;
        }

        return RefusedCommit(
            StatusCodes.Status400BadRequest,
            "INVALID_INPUT",
            "إجراء تحديث اسم المؤسسة غير معروف.");
    }

    private static ImportCenterCommitWork? ResolveTargetSchoolName(
        SchoolNameUpdateDecisionDto? requestDecision,
        TenantImportDestinationDecision destinationDecision,
        string? fileName,
        out string? targetSchoolName)
    {
        targetSchoolName = null;
        if (requestDecision is null || requestDecision.Action == SchoolNameUpdateAction.KeepCurrent)
        {
            return null;
        }

        if (requestDecision.Action == SchoolNameUpdateAction.AdoptExtracted)
        {
            string? extracted = SchoolIdentity.NormalizeDocumentSchoolName(destinationDecision.ConsistentFileSchoolName);
            if (destinationDecision.Status != TenantImportDestinationStatus.Allowed
                || !destinationDecision.HasMatchingOfficialCode
                || string.IsNullOrEmpty(extracted))
            {
                const string message = "لا يمكن اعتماد اسم المؤسسة من الملف لغياب رمز المؤسسة المطابق أو لوجود تعارض في بيانات الملف.";
                ImportFailure failure = new(
                    ImportErrorCodes.InstitutionCodeMismatch,
                    ImportSaveState.NoneSaved,
                    fileName,
                    [message]);
                return new ImportCenterCommitWork(
                    null,
                    new ImportCenterRefusal(
                        StatusCodes.Status422UnprocessableEntity,
                        ImportErrorCodes.InstitutionCodeMismatch,
                        message,
                        failure));
            }

            targetSchoolName = extracted;
            return null;
        }

        if (requestDecision.Action == SchoolNameUpdateAction.EditManually)
        {
            string manual = SchoolIdentity.NormalizeDocumentSchoolName(requestDecision.ManualSchoolName);
            if (manual.Length == 0)
            {
                return RefusedCommit(
                    StatusCodes.Status400BadRequest,
                    "INVALID_SCHOOL_NAME",
                    "يرجى إدخال اسم مؤسسة صالح قبل اعتماد التعديل.");
            }

            targetSchoolName = manual;
            return null;
        }

        return RefusedCommit(
            StatusCodes.Status400BadRequest,
            "INVALID_INPUT",
            "إجراء تحديث اسم المؤسسة غير معروف.");
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ImportCenterPreviewWork RefusedPreview(int statusCode, string code, string message) =>
        new(null, new ImportCenterRefusal(statusCode, code, message));

    private static ImportCenterCommitWork RefusedCommit(int statusCode, string code, string message) =>
        new(null, new ImportCenterRefusal(statusCode, code, message));

    private static FetPendingSummary? TryReadFetSummary(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!TryReadArrayLength(root, "teachers", out int teacherCount)
                || !TryReadArrayLength(root, "unresolvedTeacherKeys", out int unresolvedTeacherCount))
            {
                return null;
            }

            int unresolvedSubjectCount = TryReadArrayLength(root, "unresolvedSubjectSources", out int subjCount) ? subjCount : 0;
            int unresolvedSectionCount = TryReadArrayLength(root, "unresolvedSectionSources", out int sectCount) ? sectCount : 0;
            return new FetPendingSummary(teacherCount, unresolvedTeacherCount, unresolvedSubjectCount, unresolvedSectionCount);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryReadArrayLength(JsonElement root, string propertyName, out int length)
    {
        if (root.TryGetProperty(propertyName, out JsonElement property)
            && property.ValueKind == JsonValueKind.Array)
        {
            length = property.GetArrayLength();
            return true;
        }

        length = 0;
        return false;
    }

    private sealed record FetPendingSummary(
        int TeacherCount,
        int UnresolvedTeacherCount,
        int UnresolvedSubjectCount,
        int UnresolvedSectionCount);

}
