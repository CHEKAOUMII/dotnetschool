using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Primitives;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Server endpoints for Timetable Redistribution (<c>timetable-redistribution</c>):
/// workspace snapshot loading with cross-cycle occupancy and cycle-eligible candidate teachers,
/// server-side grade reassignment impact evaluation, and idempotent transactional save with
/// optimistic concurrency (<c>ExpectedRevision</c>, <c>ExpectedGenerationId</c>).
/// </summary>
public static class TimetableRedistributionEndpoints
{
    public const string RedistributionPageKey = "timetable-redistribution";
    public const string SaveCanonicalOperation = "timetable.redistribution.save";

    /// <summary>
    /// Registers timetable redistribution application services for server dependency injection
    /// when not already registered.
    /// </summary>
    public static IServiceCollection AddTimetableRedistributionServerServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ITimetableValidator, TimetableValidator>();
        services.TryAddTransient<ITimetableGradeSyncParticipantFactory, GradeReassignmentParticipantFactory>();
        services.TryAddTransient<ITimetableSaveService, TimetableSaveService>();
        services.TryAddTransient<GradeReassignmentReviewService>();
        services.TryAddTransient<ICandidateTeachersProvider, TimetableCandidateTeachersProvider>();

        return services;
    }

    /// <summary>Maps timetable redistribution endpoints under <c>/api/v1/timetable/redistribution</c>.</summary>
    public static RouteGroupBuilder MapTimetableRedistributionEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/timetable/redistribution");
        group.MapGet("/workspace", GetWorkspaceAsync);
        group.MapPost("/grade-impact", EvaluateGradeImpactAsync);
        group.MapPost("/save", SaveRedistributionAsync)
            .WithMetadata(new IdempotencyMetadata(SaveCanonicalOperation, Capability.TimetableWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        return group;
    }

    private static async Task<IResult> GetWorkspaceAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ITimetableDataStore dataStore,
        ITeacherRepository teacherRepository,
        IAcademicWriteGuard writeGuard,
        IActorProvider actorProvider,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, requestContextAccessor, schoolYear, out string cycleCode, out string resolvedYear, out IResult? scopeError))
        {
            return scopeError!;
        }

        await ServerPageAccessGuard.RequireAcademicPageAsync(
            requestContextAccessor,
            dbFactory,
            resolvedYear,
            RedistributionPageKey,
            ct).ConfigureAwait(false);

        IReadOnlyList<TimetableDataRow> allRows;
        IReadOnlyList<RedistributionCandidateTeacher> candidateTeachers;
        TimetableDataRow? currentRow;
        TimetableDocument doc;
        bool hasTimetable;

        AmbientDbScope? ambientDbScope = httpContext.RequestServices.GetService<AmbientDbScope>();

        (allRows, currentRow, doc, hasTimetable, candidateTeachers) = ambientDbScope is not null
            ? await ambientDbScope.ReadAsync(
                token => LoadWorkspaceReadDataAsync(
                    dbFactory,
                    dataStore,
                    teacherRepository,
                    httpContext.RequestServices.GetService<ICandidateTeachersProvider>(),
                    resolvedYear,
                    cycleCode,
                    token),
                ct).ConfigureAwait(false)
            : await LoadWorkspaceReadDataAsync(
                dbFactory,
                dataStore,
                teacherRepository,
                httpContext.RequestServices.GetService<ICandidateTeachersProvider>(),
                resolvedYear,
                cycleCode,
                ct).ConfigureAwait(false);

        OtherCycleOccupancy otherCycles = OtherCycleOccupancy.FromStoredRows(allRows, cycleCode);

        AcademicWriteDecision writeDecision = writeGuard.Evaluate(new AcademicWriteIntent(Capability.TimetableWrite, resolvedYear));
        bool isReadOnly = writeDecision.IsRefused;
        string? readOnlyReason = writeDecision.IsRefused ? writeDecision.Reason : null;

        ActorContext actor = actorProvider.Current;
        bool canSyncGrades = !isReadOnly
            && AccessPolicy.IsAllowed(actor, Capability.TimetableWrite)
            && AccessPolicy.IsAllowed(actor, Capability.GradesWrite);

        TimetableRedistributionWorkspaceResponse response = new(
            CycleCode: cycleCode,
            SchoolYear: resolvedYear,
            HasTimetable: hasTimetable,
            DataJson: currentRow?.DataJson,
            PolicyJson: currentRow?.PolicyJson,
            Revision: currentRow?.Revision ?? 0,
            GenerationId: currentRow?.GenerationId,
            OtherCycleOccupancy: ToDto(otherCycles),
            CandidateTeachers: candidateTeachers.Select(ToDto).ToArray(),
            IsReadOnly: isReadOnly,
            ReadOnlyReason: readOnlyReason,
            CanSyncGrades: canSyncGrades);

        return Results.Ok(response);
    }

    private static async Task<(
        IReadOnlyList<TimetableDataRow> AllRows,
        TimetableDataRow? CurrentRow,
        TimetableDocument Document,
        bool HasTimetable,
        IReadOnlyList<RedistributionCandidateTeacher> CandidateTeachers)> LoadWorkspaceReadDataAsync(
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ITimetableDataStore dataStore,
        ITeacherRepository teacherRepository,
        ICandidateTeachersProvider? candidateProvider,
        string schoolYear,
        string cycleCode,
        CancellationToken ct)
    {
        await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        IsolationLevel isolation = db.Database.IsNpgsql() ? IsolationLevel.RepeatableRead : IsolationLevel.Unspecified;
        await using IDbContextTransaction tx = isolation == IsolationLevel.Unspecified
            ? await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false)
            : await db.Database.BeginTransactionAsync(isolation, ct).ConfigureAwait(false);

        IReadOnlyList<TimetableDataRow> allRows = await dataStore.ListByYearAsync(schoolYear, ct).ConfigureAwait(false);
        TimetableDataRow? currentRow = allRows.FirstOrDefault(r =>
            string.Equals(r.CycleCode, cycleCode, StringComparison.OrdinalIgnoreCase));

        TimetableDocument doc;
        bool hasTimetable;
        if (currentRow is not null
            && !string.IsNullOrWhiteSpace(currentRow.DataJson)
            && TimetableDocumentCodec.TryDecode(currentRow.DataJson, out TimetableDocument? decoded, out _)
            && decoded is not null)
        {
            doc = decoded;
            hasTimetable = doc.Activities.Count > 0 || doc.Timetables.Count > 0;
        }
        else
        {
            doc = new TimetableDocument { Version = TimetableDocument.CurrentVersion };
            hasTimetable = false;
        }

        ICandidateTeachersProvider resolvedProvider = candidateProvider ?? new TimetableCandidateTeachersProvider(teacherRepository);
        IReadOnlyList<RedistributionCandidateTeacher> candidates =
            resolvedProvider.GetAllCandidateTeachers(schoolYear, cycleCode, doc);

        await tx.CommitAsync(ct).ConfigureAwait(false);
        return (allRows, currentRow, doc, hasTimetable, candidates);
    }

    private static async Task<IResult> EvaluateGradeImpactAsync(
        HttpContext httpContext,
        TimetableGradeImpactRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actorProvider,
        IGradeStore gradeStore,
        IAcademicWriteGuard writeGuard,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.SchoolYear))
        {
            return BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The SchoolYear field is required.");
        }

        if (!TryResolveScope(httpContext, requestContextAccessor, request.SchoolYear, out string cycleCode, out string resolvedYear, out IResult? scopeError))
        {
            return scopeError!;
        }

        if (!string.IsNullOrWhiteSpace(request.CycleCode)
            && !string.Equals(request.CycleCode.Trim(), cycleCode, StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "The requested education cycle differs from the active session cycle.");
        }

        await ServerPageAccessGuard.RequireAcademicPageAsync(
            requestContextAccessor,
            dbFactory,
            resolvedYear,
            RedistributionPageKey,
            ct).ConfigureAwait(false);

        ActorContext actor = actorProvider.Current;
        AccessPolicy.Require(actor, Capability.TimetableWrite);
        AccessPolicy.Require(actor, Capability.GradesWrite);

        if (request.Candidates is null)
        {
            return BadRequest(httpContext, "INVALID_INPUT", "Candidates list is required.");
        }

        for (int i = 0; i < request.Candidates.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(request.Candidates[i].ClassName))
            {
                return BadRequest(httpContext, "INVALID_INPUT", $"Candidates[{i}]: ClassName is required.");
            }
        }

        GradeReassignmentReviewService reviewService =
            httpContext.RequestServices.GetService<GradeReassignmentReviewService>()
            ?? new GradeReassignmentReviewService(gradeStore, writeGuard);

        AmbientDbScope? ambientDbScope = httpContext.RequestServices.GetService<AmbientDbScope>();

        List<GradeSyncReviewItemDto> evaluated = ambientDbScope is not null
            ? await ambientDbScope.ReadAsync(
                token => EvaluateCandidatesAsync(reviewService, resolvedYear, cycleCode, request.Candidates, actor, token),
                ct).ConfigureAwait(false)
            : await EvaluateCandidatesAsync(reviewService, resolvedYear, cycleCode, request.Candidates, actor, ct).ConfigureAwait(false);

        return Results.Ok(new TimetableGradeImpactResponse(cycleCode, resolvedYear, evaluated));
    }

    private static async Task<List<GradeSyncReviewItemDto>> EvaluateCandidatesAsync(
        GradeReassignmentReviewService reviewService,
        string schoolYear,
        string cycleCode,
        IReadOnlyList<GradeImpactCandidateDto> candidates,
        ActorContext actor,
        CancellationToken ct)
    {
        var results = new List<GradeSyncReviewItemDto>(candidates.Count);
        foreach (GradeImpactCandidateDto candidate in candidates)
        {
            IReadOnlyList<StudentGroupReference>? groups = candidate.StudentGroups?
                .Select(g => new StudentGroupReference(g.ClassName, g.Subgroup, g.OriginalLabel))
                .ToArray();

            GradeSyncReviewItem item = await reviewService.EvaluateCandidateAsync(
                schoolYear: schoolYear,
                cycleCode: cycleCode,
                className: candidate.ClassName.Trim(),
                subjectCode: candidate.SubjectCode ?? string.Empty,
                subjectName: candidate.SubjectName,
                oldTeacherKey: candidate.OldTeacherKey ?? string.Empty,
                oldTeacherId: candidate.OldTeacherId,
                oldTeacherName: candidate.OldTeacherName,
                newTeacherKey: candidate.NewTeacherKey ?? string.Empty,
                newTeacherId: candidate.NewTeacherId,
                newTeacherName: candidate.NewTeacherName,
                studentGroups: groups,
                selectedSemesters: candidate.SelectedSemesters ?? [],
                actor: actor,
                attributableStudentCodes: candidate.AttributableStudentCodes,
                ct: ct).ConfigureAwait(false);

            results.Add(ToDto(item));
        }

        return results;
    }

    private static async Task<IResult> SaveRedistributionAsync(
        HttpContext httpContext,
        TimetableRedistributionSaveRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ITimetableDataStore dataStore,
        IAcademicWriteGuard writeGuard,
        IActorProvider actorProvider,
        ITimetableAuditSink auditSink,
        IUnitOfWork unitOfWork,
        IGradeStore gradeStore,
        IConfigVersionService configVersion,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.SchoolYear))
        {
            return BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The SchoolYear field is required.");
        }

        if (!TryResolveScope(httpContext, requestContextAccessor, request.SchoolYear, out string cycleCode, out string resolvedYear, out IResult? scopeError))
        {
            return scopeError!;
        }

        if (!string.IsNullOrWhiteSpace(request.CycleCode)
            && !string.Equals(request.CycleCode.Trim(), cycleCode, StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "The requested education cycle differs from the active session cycle.");
        }

        ServerRequestContext requestContext = await ServerPageAccessGuard.RequireAcademicPageAsync(
            requestContextAccessor,
            dbFactory,
            resolvedYear,
            RedistributionPageKey,
            ct).ConfigureAwait(false);

        if (request.ConfirmedCorrection is not null && string.IsNullOrWhiteSpace(request.ConfirmedCorrection.Reason))
        {
            return BadRequest(httpContext, "CORRECTION_REASON_REQUIRED", "A non-empty correction reason is required.");
        }

        if (request.GradeSyncIntents is { Count: > 0 })
        {
            AccessPolicy.Require(actorProvider.Current, Capability.GradesWrite);
        }

        string? decodeError = null;
        if (string.IsNullOrWhiteSpace(request.DataJson)
            || !TimetableDocumentCodec.TryDecode(request.DataJson, out TimetableDocument? candidateDocument, out decodeError)
            || candidateDocument is null)
        {
            return Results.UnprocessableEntity(new ApiErrorResponse(
                "TIMETABLE_INVALID_DOCUMENT",
                decodeError ?? "تعذر قراءة بيانات جدول الحصص المرسلة.",
                "Validation",
                httpContext.TraceIdentifier));
        }

        ITimetableValidator validator = httpContext.RequestServices.GetService<ITimetableValidator>() ?? new TimetableValidator();
        ITimetableGradeSyncParticipantFactory participantFactory =
            httpContext.RequestServices.GetService<ITimetableGradeSyncParticipantFactory>()
            ?? new GradeReassignmentParticipantFactory(gradeStore, writeGuard);
        ITimetableSaveService saveService =
            httpContext.RequestServices.GetService<ITimetableSaveService>()
            ?? new TimetableSaveService(
                unitOfWork,
                dataStore,
                validator,
                writeGuard,
                actorProvider,
                auditSink,
                participantFactory);

        TimetableValidationPolicy? policy = !request.UpdateSchoolPolicy && !string.IsNullOrWhiteSpace(request.PolicyJson)
            ? TimetableValidationPolicy.FromJson(request.PolicyJson)
            : null;

        IReadOnlyList<TimetableGradeSyncIntent>? gradeSyncIntents = request.GradeSyncIntents is { Count: > 0 }
            ? request.GradeSyncIntents.Select(FromDto).ToArray()
            : null;

        OtherCycleOccupancy? baselineOtherCycles = request.BaselineOtherCycles is not null
            ? FromDto(request.BaselineOtherCycles)
            : null;

        TimetableSaveRequest saveRequest = new(
            SchoolYear: resolvedYear,
            CycleCode: cycleCode,
            Document: candidateDocument,
            ExpectedRevision: request.ExpectedRevision,
            ExpectedGenerationId: request.ExpectedGenerationId,
            Policy: policy,
            PolicyJson: request.UpdateSchoolPolicy ? request.PolicyJson : null,
            IsRedistribution: request.IsRedistribution,
            ChangeSummary: request.ChangeSummary,
            GradeSyncIntents: gradeSyncIntents,
            UpdateSchoolPolicy: request.UpdateSchoolPolicy,
            BaselineOtherCycles: baselineOtherCycles);

        TimetableSaveResult result = await saveService.SaveAsync(saveRequest, ct).ConfigureAwait(false);
        string traceId = httpContext.TraceIdentifier;

        switch (result.Status)
        {
            case TimetableSaveStatus.Saved:
            {
                string operationId = ResolveOperationId(httpContext, requestContext);
                return Results.Ok(new TimetableRedistributionSaveResponse(
                    result.CommittedRevision ?? 1,
                    result.CommittedGenerationId ?? string.Empty,
                    operationId,
                    configVersion.CurrentVersion));
            }

            case TimetableSaveStatus.StaleRevision:
                return Results.Conflict(new ApiErrorResponse(
                    "TIMETABLE_STALE_REVISION",
                    result.ErrorMessage ?? "تغيّرت نسخة جدول الحصص المحفوظة أثناء التعديل. أعد تحميل الجدول ثم حاول مجددًا.",
                    "Conflict",
                    traceId));

            case TimetableSaveStatus.ConcurrencyConflict:
                return Results.Conflict(new ApiErrorResponse(
                    "TIMETABLE_CONCURRENCY_CONFLICT",
                    result.ErrorMessage ?? "تم تعديل جدول الحصص أو النقط المرتبطة به في هذه الأثناء. أعد تحميل الصفحة ثم حاول مجددًا.",
                    "Conflict",
                    traceId));

            case TimetableSaveStatus.ClosedYear:
            {
                string closedCode = ResolveClosedErrorCode(result);
                return Results.Conflict(new ApiErrorResponse(
                    closedCode,
                    result.ErrorMessage ?? "السنة الدراسية أو الفترة مغلقة ولا تقبل التعديل.",
                    "Conflict",
                    traceId));
            }

            case TimetableSaveStatus.ValidationFailed:
            {
                string validationMessage = FormatValidationMessage(result);
                return Results.UnprocessableEntity(new ApiErrorResponse(
                    "TIMETABLE_VALIDATION_FAILED",
                    validationMessage,
                    "Validation",
                    traceId));
            }

            case TimetableSaveStatus.GradeReassignmentFailed:
                return Results.UnprocessableEntity(new ApiErrorResponse(
                    "TIMETABLE_GRADE_REASSIGNMENT_FAILED",
                    result.ErrorMessage ?? "تعذر تحديث إسناد الأساتذة في مسك النقط المرتبط بجدول الحصص.",
                    "Validation",
                    traceId));

            case TimetableSaveStatus.Unauthorized:
                return Results.Json(
                    new ApiErrorResponse(
                        AuthorizationErrorCodes.Forbidden,
                        result.ErrorMessage ?? "ليست لديك صلاحية لحفظ جدول الحصص أو مزامنة النقط.",
                        "Authorization",
                        traceId),
                    statusCode: StatusCodes.Status403Forbidden);

            case TimetableSaveStatus.AuditFailed:
            default:
                return Results.Json(
                    new ApiErrorResponse(
                        "TIMETABLE_AUDIT_FAILED",
                        result.ErrorMessage ?? "تعذر تسجيل أثر التدقيق لحفظ جدول الحصص. لم يتم حفظ التعديلات.",
                        "Unexpected",
                        traceId),
                    statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static string ResolveClosedErrorCode(TimetableSaveResult result)
    {
        if (result.FailureException is BusinessRuleException bre
            && string.Equals(bre.Code, AcademicWriteGuardErrorCodes.TermClosed, StringComparison.OrdinalIgnoreCase))
        {
            return AcademicWriteGuardErrorCodes.TermClosed;
        }

        if (!string.IsNullOrWhiteSpace(result.ErrorMessage)
            && result.ErrorMessage.Contains("الفترة", StringComparison.Ordinal))
        {
            return AcademicWriteGuardErrorCodes.TermClosed;
        }

        return AcademicWriteGuardErrorCodes.YearClosed;
    }

    private static string FormatValidationMessage(TimetableSaveResult result)
    {
        string[] blocking = result.ValidationResult?.BlockingViolations
            .Where(v => !v.IsBaseline || v.IsWorsened)
            .Select(v => v.Message)
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Distinct(StringComparer.Ordinal)
            .ToArray() ?? [];

        if (blocking.Length > 0)
        {
            return string.Join("؛ ", blocking);
        }

        return result.ErrorMessage ?? "تعذر حفظ جدول الحصص لوجود تعارضات أو مخالفات تمنع الحفظ.";
    }

    private static bool TryResolveScope(
        HttpContext httpContext,
        ServerRequestContextAccessor accessor,
        string? requestedSchoolYear,
        out string cycleCode,
        out string schoolYear,
        out IResult? error)
    {
        ServerRequestContext? context = accessor.Current;
        if (context is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (!HasNonWhitespaceHeader(httpContext.Request.Headers, Pencil2HttpHeaders.CycleCode)
            || string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.CycleRequired,
                "An explicit active education cycle is required.");
        }

        if (string.IsNullOrWhiteSpace(context.SelectedSchoolYear))
        {
            cycleCode = string.Empty;
            schoolYear = string.Empty;
            error = BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The session school year (X-School-Year) is required.");
            return false;
        }

        string sessionYear = context.SelectedSchoolYear.Trim();
        string resolvedYear = string.IsNullOrWhiteSpace(requestedSchoolYear)
            ? sessionYear
            : requestedSchoolYear.Trim();
        if (!string.Equals(resolvedYear, sessionYear, StringComparison.Ordinal))
        {
            cycleCode = string.Empty;
            schoolYear = string.Empty;
            error = BadRequest(
                httpContext,
                "SESSION_SCHOOL_YEAR_MISMATCH",
                "The requested school year must match the session school year.");
            return false;
        }

        cycleCode = context.ActiveCycleCode.Trim();
        schoolYear = resolvedYear;
        error = null;
        return true;
    }

    private static bool HasNonWhitespaceHeader(IHeaderDictionary headers, string headerName)
    {
        if (!headers.TryGetValue(headerName, out StringValues values))
        {
            return false;
        }

        for (int i = 0; i < values.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(values[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static string ResolveOperationId(HttpContext httpContext, ServerRequestContext requestContext) =>
        !string.IsNullOrWhiteSpace(requestContext.OperationId)
            ? requestContext.OperationId
            : httpContext.Request.Headers[Pencil2HttpHeaders.OperationId].FirstOrDefault()?.Trim() ?? string.Empty;

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));

    private static OtherCycleOccupancyDto ToDto(OtherCycleOccupancy occupancy) =>
        new(
            TeacherSlots: occupancy.TeacherSlots.Select(s => new OtherCycleTeacherSlotDto(
                s.CycleCode,
                s.Day,
                (int)s.Period,
                s.SlotKey,
                s.TeacherId,
                s.TeacherKey,
                s.TeacherDisplayName,
                s.ActivityId,
                s.SourceActivityId,
                s.SubjectName,
                s.ClassName,
                s.Room,
                s.SourceDocumentHash)).ToArray(),
            RoomSlots: occupancy.RoomSlots.Select(r => new OtherCycleRoomSlotDto(
                r.CycleCode,
                r.Day,
                (int)r.Period,
                r.SlotKey,
                r.NormalizedRoomKey,
                r.OriginalRoomLabel,
                r.ActivityId,
                r.TeacherKey,
                r.SubjectName,
                r.ClassName)).ToArray(),
            IncompleteCheckDiagnostics: occupancy.IncompleteCheckDiagnostics.Select(d => new TimetableDiagnosticDto(
                d.Code,
                d.Message,
                d.IsIncompleteCheck,
                d.CycleCode,
                d.TeacherKey,
                d.Room)).ToArray(),
            ActiveCycleCodes: occupancy.ActiveCycleCodes.ToArray());

    private static OtherCycleOccupancy FromDto(OtherCycleOccupancyDto dto) =>
        new(
            teacherSlots: dto.TeacherSlots?.Select(s => new OtherCycleTeacherSlot(
                s.CycleCode,
                s.Day,
                Enum.IsDefined((DayPeriod)s.Period) ? (DayPeriod)s.Period : DayPeriod.Morning,
                s.SlotKey,
                s.TeacherId,
                s.TeacherKey,
                s.TeacherDisplayName,
                s.ActivityId,
                s.SourceActivityId,
                s.SubjectName,
                s.ClassName,
                s.Room,
                s.SourceDocumentHash)),
            roomSlots: dto.RoomSlots?.Select(r => new OtherCycleRoomSlot(
                r.CycleCode,
                r.Day,
                Enum.IsDefined((DayPeriod)r.Period) ? (DayPeriod)r.Period : DayPeriod.Morning,
                r.SlotKey,
                r.NormalizedRoomKey,
                r.OriginalRoomLabel,
                r.ActivityId,
                r.TeacherKey,
                r.SubjectName,
                r.ClassName)),
            incompleteCheckDiagnostics: dto.IncompleteCheckDiagnostics?.Select(d => new TimetableValidationDiagnostic(
                d.Code,
                d.Message,
                d.IsIncompleteCheck,
                d.CycleCode,
                d.TeacherKey,
                d.Room)),
            activeCycleCodes: dto.ActiveCycleCodes);

    private static RedistributionCandidateTeacherDto ToDto(RedistributionCandidateTeacher teacher) =>
        new(
            teacher.TeacherId,
            teacher.TeacherKey,
            teacher.DisplayName,
            teacher.SpecialtySubject,
            teacher.IsAlternativeSpecialty,
            teacher.Warning);

    private static GradeSyncReviewItemDto ToDto(GradeSyncReviewItem item) =>
        new(
            item.ClassName,
            item.SubjectCode,
            item.SubjectName,
            item.OldTeacherKey,
            item.OldTeacherId,
            item.OldTeacherName,
            item.NewTeacherKey,
            item.NewTeacherId,
            item.NewTeacherName,
            item.SelectedSemesters,
            item.MatchedRecordsCount,
            item.PreviewedGradeIds,
            item.CanSync,
            item.IsSubgroupAmbiguous,
            item.IsPermissionDenied,
            item.Reason,
            item.AttributableStudentCodes);

    private static TimetableGradeSyncIntent FromDto(TimetableGradeSyncIntentDto dto) =>
        new(
            dto.Id,
            dto.ClassName,
            dto.SubjectCode,
            dto.OldTeacherKey,
            dto.NewTeacherKey,
            dto.Semesters ?? [],
            dto.RecordsCount,
            dto.Timestamp,
            dto.SubjectName,
            dto.OldTeacherName,
            dto.NewTeacherName,
            dto.Details,
            dto.OldTeacherId,
            dto.NewTeacherId,
            dto.PreviewedGradeIds,
            dto.AttributableStudentCodes,
            dto.IsSubgroupExcluded,
            dto.ExclusionReason);
}
