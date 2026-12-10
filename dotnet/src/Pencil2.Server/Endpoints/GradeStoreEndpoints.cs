using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.Teachers;
using Pencil2.Contracts;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

public static class GradeStoreEndpoints
{
    private const string PageId = "grades-sheets";

    public static void MapGradeStoreEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/grades/store");
        group.MapPost("/list", ListAsync);
        group.MapGet("/by-student", ListByStudentAsync);
        group.MapGet("/by-year", ListByYearAsync);
        group.MapPost("/zero-grades", ListZeroGradesAsync);
        group.MapGet("/unresolved-teachers", ListUnresolvedTeachersAsync);
        group.MapPost("/resolve-teacher", ResolveTeacherAsync)
            .WithMetadata(new IdempotencyMetadata(
                "grades.store.resolve-teacher",
                Capability.GradesWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/save", SaveAsync)
            .WithMetadata(new IdempotencyMetadata("grades.store.save", Capability.GradesWrite))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/save-many", SaveManyAsync)
            .WithMetadata(new IdempotencyMetadata("grades.store.save-many", Capability.GradesWrite))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapDelete("/{id:int}", DeleteAsync)
            .WithMetadata(new IdempotencyMetadata("grades.store.delete", Capability.GradesWrite))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapGet("/{id:int}", FindByIdAsync);
        group.MapPost("/preview-reassignment", PreviewReassignmentAsync);
        group.MapPost("/reassign-teacher", ReassignTeacherAsync)
            .WithMetadata(new IdempotencyMetadata("grades.store.reassign-teacher", Capability.GradesWrite))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapGet("/teacher-eligible", IsTeacherEligibleAsync);

        group.MapGet("/correction-snapshot/{gradeId:int}", GetCorrectionSnapshotAsync);
        group.MapPost("/correct", CorrectAsync)
            .WithMetadata(new IdempotencyMetadata(
                "grades.store.correct",
                Capability.GradesWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapGet("/teacher-correction-snapshot/{gradeId:int}", GetTeacherCorrectionSnapshotAsync);
        group.MapGet("/teacher-correction/eligible", ListEligibleTeachersAsync);
        group.MapPost("/teacher-correct", CorrectTeacherAsync)
            .WithMetadata(new IdempotencyMetadata(
                "grades.store.teacher-correct",
                Capability.GradesWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
    }

    private static async Task<IResult> ListAsync(
        GradeFilter filter,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IGradeStore store,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, filter.SchoolYear, ct).ConfigureAwait(false);
        filter.CycleCode = context.ActiveCycleCode!.Trim();
        return Results.Ok(await store.ListAsync(filter, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> ListByStudentAsync(
        string studentCode,
        string schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IGradeStore store,
        CancellationToken ct)
    {
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, schoolYear, ct).ConfigureAwait(false);
        return Results.Ok(await store
            .ListByStudentAsync(studentCode.Trim(), schoolYear.Trim(), context.ActiveCycleCode!.Trim(), ct)
            .ConfigureAwait(false));
    }

    private static async Task<IResult> ListByYearAsync(
        string schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IGradeStore store,
        CancellationToken ct)
    {
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, schoolYear, ct).ConfigureAwait(false);
        return Results.Ok(await store
            .ListByYearAsync(schoolYear.Trim(), context.ActiveCycleCode!.Trim(), ct)
            .ConfigureAwait(false));
    }

    private static async Task<IResult> ListZeroGradesAsync(
        GradeFilter filter,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IGradeStore store,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, filter.SchoolYear, ct).ConfigureAwait(false);
        filter.CycleCode = context.ActiveCycleCode!.Trim();
        return Results.Ok(await store.ListZeroGradesAsync(filter, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> ListUnresolvedTeachersAsync(
        string schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IGradeStore store,
        CancellationToken ct)
    {
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, schoolYear, ct).ConfigureAwait(false);
        return Results.Ok(await store
            .ListUnresolvedTeacherAsync(schoolYear.Trim(), context.ActiveCycleCode!.Trim(), ct)
            .ConfigureAwait(false));
    }

    private static async Task<IResult> ResolveTeacherAsync(
        ResolveGradeTeacherRequest request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IAcademicWriteGuard writeGuard,
        IGradeStore store,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, request.SchoolYear, ct).ConfigureAwait(false);
        string cycleCode = RequireCycle(request.CycleCode, context);
        string guardedCycle = writeGuard.Require(AcademicWriteIntent.ForYear(
            Capability.GradesWrite, request.SchoolYear.Trim()));
        if (!string.Equals(cycleCode, guardedCycle, StringComparison.Ordinal))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        var writeOutcome = context.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Grade teacher resolution requires an idempotency claim.");

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            IReadOnlyList<GradeRecord> rows = await store
                .ResolveTeacherAsync(request with { CycleCode = cycleCode }, writeCt)
                .ConfigureAwait(false);
            IResult response = Results.Ok(rows);
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> SaveAsync(
        GradeStoreSaveRequest request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actorProvider,
        IAcademicWriteGuard writeGuard,
        IConfigVersionService configVersion,
        IGradeStore store,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        GradeRecord record = request.Record ?? throw new ArgumentException("A grade record is required.", nameof(request));
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, record.SchoolYear, ct).ConfigureAwait(false);
        BindGrade(record, context, writeGuard);
        await store.SaveAsync(record, ActorId(actorProvider), ct).ConfigureAwait(false);
        return Results.Ok(new GradeStoreMutationResponse(true, configVersion.CurrentVersion));
    }

    private static async Task<IResult> SaveManyAsync(
        GradeStoreSaveManyRequest request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actorProvider,
        IAcademicWriteGuard writeGuard,
        IConfigVersionService configVersion,
        IGradeStore store,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Records is null)
        {
            throw new ArgumentException("Grade records are required.", nameof(request));
        }

        if (request.Records.Count == 0)
        {
            throw new ArgumentException("At least one grade record is required.", nameof(request));
        }

        foreach (GradeRecord record in request.Records)
        {
            ServerRequestContext context = await RequirePageAsync(
                accessor, dbFactory, record.SchoolYear, ct).ConfigureAwait(false);
            BindGrade(record, context, writeGuard);
        }

        IReadOnlyList<GradeWriteResult> results = await store
            .SaveManyWithResultsAsync(request.Records, ActorId(actorProvider), ct)
            .ConfigureAwait(false);
        return Results.Ok(new GradeStoreSaveManyResponse(results, configVersion.CurrentVersion));
    }

    private static async Task<IResult> DeleteAsync(
        int id,
        string schoolYear,
        string? reason,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IActorProvider actorProvider,
        IAcademicWriteGuard writeGuard,
        IConfigVersionService configVersion,
        IGradeStore store,
        CancellationToken ct)
    {
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, schoolYear, ct).ConfigureAwait(false);
        GradeRecord? record = await store.FindByIdAsync(id, ct).ConfigureAwait(false);
        if (record is null)
        {
            return Results.Ok(new GradeStoreMutationResponse(true, configVersion.CurrentVersion));
        }

        RequireMatchingScope(record.SchoolYear, record.CycleCode, context);
        string cycleCode = writeGuard.Require(AcademicWriteIntent.ForGrade(
            record.SchoolYear,
            record.Section,
            record.Subject,
            record.Semester));
        if (!string.Equals(record.CycleCode?.Trim(), cycleCode, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        await store.DeleteAsync(id, ActorId(actorProvider), reason, ct).ConfigureAwait(false);
        return Results.Ok(new GradeStoreMutationResponse(true, configVersion.CurrentVersion));
    }

    private static async Task<IResult> FindByIdAsync(
        HttpContext httpContext,
        int id,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IGradeStore store,
        CancellationToken ct)
    {
        ServerRequestContext current = RequireContext(accessor);
        string schoolYear = current.SelectedSchoolYear?.Trim()
            ?? throw new BusinessRuleException(AcademicWriteGuard.DefaultYearRequiredReason, "SCHOOL_YEAR_REQUIRED");
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, schoolYear, ct).ConfigureAwait(false);
        GradeRecord? record = await store.FindByIdAsync(id, ct).ConfigureAwait(false);
        if (record is null)
        {
            return Results.NotFound(new ApiErrorResponse(
                "GRADE_NOT_FOUND",
                "تعذر العثور على النقطة في النطاق المحدد.",
                "NotFound",
                httpContext.TraceIdentifier));
        }

        RequireMatchingScope(record.SchoolYear, record.CycleCode, context);
        return Results.Ok(record);
    }

    private static async Task<IResult> PreviewReassignmentAsync(
        ReassignGradeTeacherRequest request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IGradeStore store,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, request.SchoolYear, ct).ConfigureAwait(false);
        string cycleCode = RequireCycle(request.CycleCode, context);
        return Results.Ok(await store
            .PreviewReassignmentAsync(request with { CycleCode = cycleCode }, ct)
            .ConfigureAwait(false));
    }

    private static async Task<IResult> ReassignTeacherAsync(
        ReassignGradeTeacherRequest request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IAcademicWriteGuard writeGuard,
        IGradeStore store,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, request.SchoolYear, ct).ConfigureAwait(false);
        string cycleCode = RequireCycle(request.CycleCode, context);
        foreach (string semester in request.Semesters)
        {
            string guardedCycle = writeGuard.Require(AcademicWriteIntent.ForGrade(
                request.SchoolYear,
                request.ClassName,
                request.Subject,
                semester));
            if (!string.Equals(cycleCode, guardedCycle, StringComparison.Ordinal))
            {
                throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
            }
        }

        return Results.Ok(await store
            .ReassignTeacherAsync(request with { CycleCode = cycleCode }, ct)
            .ConfigureAwait(false));
    }

    private static async Task<IResult> IsTeacherEligibleAsync(
        int teacherId,
        string schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IGradeStore store,
        CancellationToken ct)
    {
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, schoolYear, ct).ConfigureAwait(false);
        return Results.Ok(await store.IsTeacherEligibleForCycleAsync(
            teacherId, schoolYear.Trim(), context.ActiveCycleCode!.Trim(), ct).ConfigureAwait(false));
    }

    private static async Task<IResult> GetCorrectionSnapshotAsync(
        HttpContext httpContext,
        int gradeId,
        string schoolYear,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IGradeCorrectionStore correctionStore,
        CancellationToken ct)
    {
        AccessPolicy.Require(actorProvider.Current, Capability.GradesWrite);
        AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, schoolYear, ct).ConfigureAwait(false);
        httpContext.Response.Headers.CacheControl = "no-store";

        GradeCorrectionSnapshot? snapshot = await correctionStore
            .ReadSnapshotAsync(gradeId, ct)
            .ConfigureAwait(false);
        if (snapshot is null)
        {
            return NotFound(httpContext, "GRADE_NOT_FOUND", "تعذر العثور على النقطة في النطاق المحدد.");
        }

        RequireMatchingScope(snapshot.SchoolYear, snapshot.CycleCode, context);
        return Results.Ok(snapshot);
    }

    private static async Task<IResult> CorrectAsync(
        HttpContext httpContext,
        GradeCorrectionHttpRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IAcademicWriteGuard writeGuard,
        IServerCorrectionTokenService correctionTokenService,
        IGradeCorrectionStore correctionStore,
        IUnitOfWork unitOfWork,
        IConfigVersionService configVersion,
        TimeProvider clock,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Request);
        AccessPolicy.Require(actorProvider.Current, Capability.GradesWrite);
        AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);

        GradeCorrectionRequest raw = request.Request;
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, raw.SchoolYear, ct).ConfigureAwait(false);
        string cycleCode = RequireCycle(raw.CycleCode, context);
        if (request.ConfirmedCorrection is null
            || string.IsNullOrWhiteSpace(request.ConfirmedCorrection.Reason))
        {
            return BadRequest(
                httpContext,
                "CORRECTION_CONFIRMATION_REQUIRED",
                "A confirmed correction envelope with a reason is required.");
        }

        GradeCorrectionRequest correction = raw with
        {
            SchoolYear = raw.SchoolYear.Trim(),
            CycleCode = cycleCode,
            Reason = request.ConfirmedCorrection.Reason.Trim(),
        };
        GradeCorrection.Validate(correction);
        RequireHistoricalYear(correction.SchoolYear, clock);
        CorrectionOperation operation = GradeCorrection.For(correction, cycleCode);
        var writeOutcome = context.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Historical grade corrections require an idempotency claim.");
        return await ExecuteCorrectionAsync(
            request.ConfirmedCorrection,
            operation,
            context,
            writeOutcome,
            unitOfWork,
            configVersion,
            correctionTokenService,
            correctionCt =>
            {
                writeGuard.Require(new AcademicWriteIntent(
                    Capability.GradesWrite,
                    correction.SchoolYear,
                    correction.Section,
                    correction.SubjectCode ?? correction.Subject,
                    correction.Semester,
                    GradeId: correction.GradeId,
                    Operation: GradeCorrection.Operation,
                    TargetDigest: operation.Target.InputDigest));
                return correctionStore.CorrectAsync(correction, correctionCt);
            },
            ct).ConfigureAwait(false);
    }

    private static async Task<IResult> GetTeacherCorrectionSnapshotAsync(
        HttpContext httpContext,
        int gradeId,
        string schoolYear,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IGradeTeacherCorrectionStore correctionStore,
        CancellationToken ct)
    {
        RequireTeacherCorrectionAccess(actorProvider);
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, schoolYear, ct).ConfigureAwait(false);
        httpContext.Response.Headers.CacheControl = "no-store";

        GradeTeacherCorrectionSnapshot? snapshot = await correctionStore
            .ReadSnapshotAsync(gradeId, ct)
            .ConfigureAwait(false);
        if (snapshot is null)
        {
            return NotFound(httpContext, "GRADE_NOT_FOUND", "تعذر العثور على النقطة في النطاق المحدد.");
        }

        RequireMatchingScope(snapshot.SchoolYear, snapshot.CycleCode, context);
        return Results.Ok(snapshot);
    }

    private static async Task<IResult> ListEligibleTeachersAsync(
        string schoolYear,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IGradeTeacherCorrectionStore correctionStore,
        CancellationToken ct)
    {
        RequireTeacherCorrectionAccess(actorProvider);
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, schoolYear, ct).ConfigureAwait(false);
        return Results.Ok(await correctionStore
            .ListEligibleTeachersAsync(schoolYear.Trim(), context.ActiveCycleCode!.Trim(), ct)
            .ConfigureAwait(false));
    }

    private static async Task<IResult> CorrectTeacherAsync(
        HttpContext httpContext,
        GradeTeacherCorrectionHttpRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IAcademicWriteGuard writeGuard,
        IServerCorrectionTokenService correctionTokenService,
        IGradeTeacherCorrectionStore correctionStore,
        IUnitOfWork unitOfWork,
        IConfigVersionService configVersion,
        TimeProvider clock,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Request);
        RequireTeacherCorrectionAccess(actorProvider);

        GradeTeacherCorrectionRequest raw = request.Request;
        ServerRequestContext context = await RequirePageAsync(
            accessor, dbFactory, raw.SchoolYear, ct).ConfigureAwait(false);
        string cycleCode = RequireCycle(raw.CycleCode, context);
        if (request.ConfirmedCorrection is null
            || string.IsNullOrWhiteSpace(request.ConfirmedCorrection.Reason))
        {
            return BadRequest(
                httpContext,
                "CORRECTION_CONFIRMATION_REQUIRED",
                "A confirmed correction envelope with a reason is required.");
        }

        GradeTeacherCorrectionRequest correction = raw with
        {
            SchoolYear = raw.SchoolYear.Trim(),
            CycleCode = cycleCode,
            Reason = request.ConfirmedCorrection.Reason.Trim(),
        };
        GradeTeacherCorrection.Validate(correction);
        RequireHistoricalYear(correction.SchoolYear, clock);
        CorrectionOperation operation = GradeTeacherCorrection.For(correction, cycleCode);
        var writeOutcome = context.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Historical grade teacher corrections require an idempotency claim.");
        return await ExecuteCorrectionAsync(
            request.ConfirmedCorrection,
            operation,
            context,
            writeOutcome,
            unitOfWork,
            configVersion,
            correctionTokenService,
            correctionCt =>
            {
                writeGuard.Require(new AcademicWriteIntent(
                    Capability.GradesWrite,
                    correction.SchoolYear,
                    correction.Section,
                    correction.SubjectCode ?? correction.Subject,
                    correction.Semester,
                    GradeId: correction.GradeId,
                    Operation: GradeTeacherCorrection.Operation,
                    CycleCode: cycleCode,
                    TargetDigest: operation.Target.InputDigest));
                return correctionStore.CorrectAsync(correction, correctionCt);
            },
            ct).ConfigureAwait(false);
    }

    private static Task<IResult> ExecuteCorrectionAsync(
        ConfirmedCorrectionEnvelope envelope,
        CorrectionOperation operation,
        ServerRequestContext requestContext,
        Func<IResult, CancellationToken, Task> writeOutcome,
        IUnitOfWork unitOfWork,
        IConfigVersionService configVersion,
        IServerCorrectionTokenService correctionTokenService,
        Func<CancellationToken, Task> action,
        CancellationToken ct) =>
        correctionTokenService.ExecuteWithConfirmedCorrectionAsync(
            envelope,
            operation,
            async correctionCt =>
            {
                try
                {
                    return await unitOfWork.ExecuteAsync(async writeCt =>
                    {
                        await action(writeCt).ConfigureAwait(false);
                        IResult response = Results.Ok(new GradeStoreMutationResponse(
                            true, configVersion.CurrentVersion));
                        await writeOutcome(response, writeCt).ConfigureAwait(false);
                        return response;
                    }, correctionCt).ConfigureAwait(false);
                }
                catch
                {
                    if (unitOfWork is IDataTransactionObservation { LastDataTransactionRolledBack: true })
                    {
                        requestContext.RestoreCorrectionOnRollback?.Invoke();
                    }

                    throw;
                }
                finally
                {
                    requestContext.RestoreCorrectionOnRollback = null;
                }
            },
            ct);

    private static async Task<ServerRequestContext> RequirePageAsync(
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        string schoolYear,
        CancellationToken ct) =>
        await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, schoolYear, PageId, ct)
            .ConfigureAwait(false);

    private static ServerRequestContext RequireContext(ServerRequestContextAccessor accessor) =>
        accessor.Current ?? throw new AuthorizationException(
            AuthorizationErrorCodes.AuthRequired,
            "Authentication is required.");

    private static string RequireCycle(string? requestedCycle, ServerRequestContext context)
    {
        string activeCycle = context.ActiveCycleCode!.Trim();
        if (!string.IsNullOrWhiteSpace(requestedCycle)
            && !string.Equals(requestedCycle.Trim(), activeCycle, StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "The requested education cycle differs from the active session cycle.");
        }

        return activeCycle;
    }

    private static void RequireMatchingScope(
        string schoolYear,
        string? cycleCode,
        ServerRequestContext context)
    {
        if (!string.Equals(schoolYear.Trim(), context.SelectedSchoolYear?.Trim(), StringComparison.Ordinal)
            || !string.Equals(cycleCode?.Trim(), context.ActiveCycleCode?.Trim(), StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "The requested grade record is outside the active academic scope.");
        }
    }

    private static void BindGrade(
        GradeRecord record,
        ServerRequestContext context,
        IAcademicWriteGuard writeGuard)
    {
        string cycleCode = writeGuard.Require(AcademicWriteIntent.ForGradeEntry(
            record.SchoolYear,
            record.Section,
            record.Subject,
            record.Semester));
        if (!string.IsNullOrWhiteSpace(record.CycleCode)
            && !string.Equals(record.CycleCode.Trim(), cycleCode, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        if (!string.Equals(record.SchoolYear.Trim(), context.SelectedSchoolYear?.Trim(), StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "The requested data school year differs from the active session school year.");
        }

        record.CycleCode = cycleCode;
    }

    private static void RequireTeacherCorrectionAccess(IActorProvider actorProvider)
    {
        ActorContext actor = actorProvider.Current;
        AccessPolicy.Require(actor, Capability.GradesWrite);
        AccessPolicy.Require(actor, Capability.TeachersWrite);
        AccessPolicy.Require(actor, Capability.YearReopen);
        if (!AssignmentReviewService.IsManager(actor))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "Historical grade teacher corrections are restricted to managers.");
        }
    }

    private static void RequireHistoricalYear(string schoolYear, TimeProvider clock)
    {
        string year = SchoolYearCalendar.ValidateSchoolYear(schoolYear);
        string currentYear = SchoolYearCalendar.FromTimeProvider(clock);
        if (string.CompareOrdinal(year, currentYear) >= 0)
        {
            throw new BusinessRuleException(
                "التصحيح مخصص للسنوات السابقة فقط.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }
    }

    private static string ActorId(IActorProvider actorProvider) =>
        actorProvider.Current.UserId.ToString(CultureInfo.InvariantCulture);

    private static IResult NotFound(HttpContext httpContext, string code, string message) =>
        Results.NotFound(new ApiErrorResponse(code, message, "NotFound", httpContext.TraceIdentifier));

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));
}
