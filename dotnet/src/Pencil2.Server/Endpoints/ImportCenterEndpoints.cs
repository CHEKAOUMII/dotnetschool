using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Contracts;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Server-backed Import Center (<c>settings-imports</c>) and Massar roster commit
/// (<c>students-roster-preview</c>) endpoints under <c>/api/v1/imports</c>.
/// </summary>
public static class ImportCenterEndpoints
{
    private const string ImportCenterPageId = "settings-imports";
    private const string MassarRosterPreviewPageId = "students-roster-preview";

    /// <summary>Maps Import Center state, preview, commit, undo, and departed-status endpoints under <c>/api/v1/imports</c>.</summary>
    public static RouteGroupBuilder MapImportCenterEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/imports");

        group.MapGet("/state", GetStateAsync);
        group.MapPost("/preview", PreviewAsync);

        group.MapPost("/commit", CommitAsync)
            .WithMetadata(new IdempotencyMetadata(
                "imports.commit",
                Capability.ImportWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        group.MapPost("/massar-roster/commit", CommitMassarRosterAsync)
            .WithMetadata(new IdempotencyMetadata("imports.massar-roster.commit", Capability.ImportWrite))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        group.MapPost("/grades/{batchId:int}/undo", UndoGradeImportAsync)
            .WithMetadata(new IdempotencyMetadata("imports.grades.undo", Capability.ImportWrite))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        group.MapPost("/departed-status", UpdateDepartedStatusAsync)
            .WithMetadata(new IdempotencyMetadata("imports.departed-status", Capability.ImportWrite))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        return group;
    }

    private static async Task<IResult> GetStateAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory,
            requestContext.Session.Role,
            ImportCenterPageId,
            ct).ConfigureAwait(false);

        if (!TryResolveSchoolYear(httpContext, requestContext, schoolYear, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ImportCenterCaller caller = CreateCaller(requestContext, resolvedYear);
        ImportCenterStateResponse response = await importService.GetStateAsync(caller, ct).ConfigureAwait(false);
        return Results.Ok(response);
    }

    private static async Task<IResult> PreviewAsync(
        HttpContext httpContext,
        ImportCenterStagedPreviewRequest? request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory,
            requestContext.Session.Role,
            ImportCenterPageId,
            ct).ConfigureAwait(false);

        if (!TryResolveSchoolYear(httpContext, requestContext, request?.SchoolYear, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ImportCenterCaller caller = CreateCaller(requestContext, resolvedYear);
        try
        {
            ImportCenterPreviewWork work = await importService.PreviewAsync(caller, request, ct).ConfigureAwait(false);
            if (work.Refusal is { } refusal)
            {
                return ToRefusalResult(httpContext, refusal, "ImportPreview");
            }

            if (work.Preview is null)
            {
                return Results.Json(
                    new ApiErrorResponse(
                        "IMPORT_PREVIEW_FAILED",
                        "The import preview did not produce a review.",
                        "ImportPreview",
                        GetTraceId(httpContext)),
                    statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            return Results.Ok(work.Preview);
        }
        catch (StagedUploadAccessException ex)
        {
            return ToStagedUploadError(httpContext, ex);
        }
    }

    private static async Task<IResult> CommitAsync(
        HttpContext httpContext,
        ImportCenterCommitRequest? request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory,
            requestContext.Session.Role,
            ImportCenterPageId,
            ct).ConfigureAwait(false);

        if (!TryResolveSchoolYear(httpContext, requestContext, request?.SchoolYear, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ImportCenterCaller caller = CreateCaller(requestContext, resolvedYear);
        return await ExecuteCommitAsync(httpContext, requestContext, caller, request, importService, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> CommitMassarRosterAsync(
        HttpContext httpContext,
        MassarRosterStagedCommitRequest? request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        await RequireMassarRosterCommitPageAccessAsync(dbFactory, requestContext.Session.Role, ct)
            .ConfigureAwait(false);

        if (!TryResolveSchoolYear(httpContext, requestContext, request?.SchoolYear, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ImportCenterCommitRequest? commitRequest = request is null
            ? null
            : new ImportCenterCommitRequest(
                request.StageToken,
                ImportKind.MassarStudents,
                request.UploadId,
                request.ChangesConfirmed,
                request.ConfirmedCorrection,
                request.SchoolYear,
                request.CycleCode);

        ImportCenterCaller caller = CreateCaller(requestContext, resolvedYear);
        return await ExecuteCommitAsync(httpContext, requestContext, caller, commitRequest, importService, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> UndoGradeImportAsync(
        HttpContext httpContext,
        int batchId,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory,
            requestContext.Session.Role,
            ImportCenterPageId,
            ct).ConfigureAwait(false);

        if (batchId <= 0)
        {
            return BadRequest(httpContext, "INVALID_BATCH_ID", "BatchId must be a positive integer.");
        }

        if (!TryResolveSchoolYear(httpContext, requestContext, requestedSchoolYear: null, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ImportCenterCaller caller = CreateCaller(requestContext, resolvedYear);
        GradeUndoResult result = await importService.UndoGradeImportAsync(caller, batchId, ct).ConfigureAwait(false);
        return Results.Ok(result);
    }

    private static async Task<IResult> UpdateDepartedStatusAsync(
        HttpContext httpContext,
        ImportDepartedStatusRequest? request,
        ServerRequestContextAccessor requestContextAccessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireAuthorizedImportContext(requestContextAccessor, actorProvider);
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory,
            requestContext.Session.Role,
            ImportCenterPageId,
            ct).ConfigureAwait(false);

        if (request is null)
        {
            return BadRequest(httpContext, "INVALID_INPUT", "Request body is required.");
        }

        if (!TryResolveSchoolYear(httpContext, requestContext, request.SchoolYear, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ImportCenterCaller caller = CreateCaller(requestContext, resolvedYear);
        ImportDepartedStatusResponse response = await importService
            .UpdateDepartedStatusAsync(caller, request, ct)
            .ConfigureAwait(false);
        return Results.Ok(response);
    }

    private static async Task<IResult> ExecuteCommitAsync(
        HttpContext httpContext,
        ServerRequestContext requestContext,
        ImportCenterCaller caller,
        ImportCenterCommitRequest? request,
        ServerImportCenterService importService,
        CancellationToken ct)
    {
        // Handler mode: Massar notes commits record the replay outcome inside the
        // import data transaction via this delegate. When the service did not write
        // it in-transaction (other kinds), the outcome is written here after the
        // commit, preserving the previous post-commit behavior for those kinds.
        bool outcomeWritten = false;
        Func<IResult, CancellationToken, Task>? writeOutcome = null;
        if (requestContext.WriteIdempotencyOutcome is { } endpointWriteOutcome)
        {
            writeOutcome = async (response, token) =>
            {
                await endpointWriteOutcome(response, token).ConfigureAwait(false);
                outcomeWritten = true;
            };
        }

        try
        {
            ImportCenterCommitWork work = await importService
                .CommitAsync(caller, request, writeOutcome, ct)
                .ConfigureAwait(false);
            if (work.Refusal is { } refusal)
            {
                return ToRefusalResult(httpContext, refusal, "ImportCommit");
            }

            if (work.Commit is null)
            {
                return Results.Json(
                    new ApiErrorResponse(
                        "IMPORT_COMMIT_FAILED",
                        "The import commit did not produce a result.",
                        "ImportCommit",
                        GetTraceId(httpContext)),
                    statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            IResult response = Results.Ok(work.Commit);
            if (writeOutcome is not null && !outcomeWritten)
            {
                await writeOutcome(response, CancellationToken.None).ConfigureAwait(false);
            }

            return response;
        }
        catch (StagedUploadAccessException ex)
        {
            return ToStagedUploadError(httpContext, ex);
        }
        catch (ImportLeaseFencedException ex)
        {
            return Results.Conflict(new ApiErrorResponse(
                ImportLeaseFencedException.DefaultErrorCode,
                ex.Message,
                "Conflict",
                GetTraceId(httpContext)));
        }
        catch (ImportLeaseConflictException ex)
        {
            return Results.Conflict(new ApiErrorResponse(
                ex.ErrorCode,
                ex.Message,
                "Conflict",
                GetTraceId(httpContext)));
        }
    }

    private static ServerRequestContext RequireAuthorizedImportContext(
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider)
    {
        ServerRequestContext? context = accessor.Current;
        if (context is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        AccessPolicy.Require(actorProvider.Current, Capability.ImportWrite);

        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        return context;
    }

    private static async Task RequireMassarRosterCommitPageAccessAsync(
        IDbContextFactory<Pencil2DbContext> dbFactory,
        string? role,
        CancellationToken ct)
    {
        try
        {
            await ServerPageAccessGuard.RequirePageAccessAsync(
                dbFactory,
                role,
                MassarRosterPreviewPageId,
                ct).ConfigureAwait(false);
        }
        catch (AuthorizationException)
        {
            await ServerPageAccessGuard.RequirePageAccessAsync(
                dbFactory,
                role,
                ImportCenterPageId,
                ct).ConfigureAwait(false);
        }
    }

    private static bool TryResolveSchoolYear(
        HttpContext httpContext,
        ServerRequestContext requestContext,
        string? requestedSchoolYear,
        out string validSchoolYear,
        out IResult? errorResult)
    {
        string? sessionYear = Normalize(requestContext.SelectedSchoolYear);
        string? explicitYear = Normalize(requestedSchoolYear);
        string? candidate = explicitYear ?? sessionYear;

        if (candidate is null)
        {
            validSchoolYear = string.Empty;
            errorResult = BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "SchoolYear is required.");
            return false;
        }

        try
        {
            validSchoolYear = SchoolYearCalendar.ValidateSchoolYear(candidate);
        }
        catch (ArgumentException ex)
        {
            validSchoolYear = string.Empty;
            errorResult = BadRequest(httpContext, "INVALID_SCHOOL_YEAR", ex.Message);
            return false;
        }

        if (sessionYear is not null)
        {
            string normalizedSessionYear;
            try
            {
                normalizedSessionYear = SchoolYearCalendar.ValidateSchoolYear(sessionYear);
            }
            catch (ArgumentException ex)
            {
                validSchoolYear = string.Empty;
                errorResult = BadRequest(httpContext, "INVALID_SCHOOL_YEAR", ex.Message);
                return false;
            }

            if (!string.Equals(normalizedSessionYear, validSchoolYear, StringComparison.Ordinal))
            {
                validSchoolYear = string.Empty;
                errorResult = BadRequest(
                    httpContext,
                    "SCHOOL_YEAR_MISMATCH",
                    "The requested school year does not match the session school year.");
                return false;
            }
        }

        errorResult = null;
        return true;
    }

    private static ImportCenterCaller CreateCaller(ServerRequestContext context, string schoolYear) =>
        new(
            context.Session.UserId,
            context.Session.TokenHash,
            context.ActiveCycleCode!.Trim(),
            schoolYear);

    private static IResult ToRefusalResult(
        HttpContext httpContext,
        ImportCenterRefusal refusal,
        string defaultFailureKind)
    {
        string failureKind = refusal.StatusCode == StatusCodes.Status400BadRequest
            ? "Validation"
            : defaultFailureKind;
        string traceId = GetTraceId(httpContext);

        if (refusal.Failure is not null)
        {
            return Results.Json(
                new ImportFailureApiErrorResponse(
                    refusal.ErrorCode,
                    refusal.Message,
                    failureKind,
                    traceId,
                    refusal.Failure),
                statusCode: refusal.StatusCode);
        }

        return Results.Json(
            new ApiErrorResponse(refusal.ErrorCode, refusal.Message, failureKind, traceId),
            statusCode: refusal.StatusCode);
    }

    private static IResult ToStagedUploadError(HttpContext httpContext, StagedUploadAccessException ex)
    {
        string failureKind = ex.StatusCode == StatusCodes.Status404NotFound ? "NotFound" : "Forbidden";
        return Results.Json(
            new ApiErrorResponse(ex.ErrorCode, ex.Message, failureKind, GetTraceId(httpContext)),
            statusCode: ex.StatusCode);
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", GetTraceId(httpContext)));

    private static string GetTraceId(HttpContext httpContext) =>
        Activity.Current?.Id ?? httpContext.TraceIdentifier;
}
