using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Primitives;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

public static class TimetableAndImportExtrasEndpoints
{
    private const string TimetablePageId = "timetable";
    private const string ImportCenterPageId = "settings-imports";

    public static void MapTimetableAndImportExtrasEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder timetable = app.MapGroup("/api/v1/timetable/store");
        timetable.MapGet("/document", GetDocumentAsync);
        timetable.MapGet("/documents", ListDocumentsAsync);
        timetable.MapPut("/document", UpsertDocumentAsync)
            .WithMetadata(new IdempotencyMetadata(
                "timetable.store.upsert",
                Capability.TimetableWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        timetable.MapDelete("/document", DeleteDocumentAsync)
            .WithMetadata(new IdempotencyMetadata(
                "timetable.store.delete",
                Capability.TimetableWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        timetable.MapPost("/audit", RecordAuditAsync)
            .WithMetadata(new IdempotencyMetadata(
                "timetable.store.audit",
                Capability.TimetableWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        RouteGroupBuilder mappings = app.MapGroup("/api/v1/imports/fet-mappings");
        mappings.MapGet("/subject-aliases", ListSubjectAliasesAsync);
        mappings.MapPut("/subject-aliases", UpsertSubjectAliasAsync)
            .WithMetadata(new IdempotencyMetadata(
                "imports.fet-mappings.subject-alias.upsert",
                Capability.ImportWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        mappings.MapGet("/sections", ListSectionsAsync);
        mappings.MapGet("/section-aliases", ListSectionAliasesAsync);
        mappings.MapGet("/section-mappings", ListSectionMappingsAsync);
        mappings.MapPut("/section-mappings", UpsertSectionMappingAsync)
            .WithMetadata(new IdempotencyMetadata(
                "imports.fet-mappings.section-mapping.upsert",
                Capability.ImportWrite,
                IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
    }

    private static async Task<IResult> GetDocumentAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ITimetableDataStore store,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, accessor, schoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, accessor.Current!.Session.Role, TimetablePageId, ct).ConfigureAwait(false);
        TimetableDataRow? row = await store.GetAsync(resolvedYear, cycleCode, ct).ConfigureAwait(false);
        return row is null ? Results.NotFound() : Results.Ok(ToDto(row));
    }

    private static async Task<IResult> ListDocumentsAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ITimetableDataStore store,
        CancellationToken ct)
    {
        if (!TryResolveScope(
                httpContext,
                accessor,
                schoolYear,
                out string cycleCode,
                out string resolvedYear,
                out IResult? error))
        {
            return error!;
        }

        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, accessor.Current!.Session.Role, TimetablePageId, ct).ConfigureAwait(false);
        IReadOnlyList<TimetableDataRow> rows = await store
            .ListByYearAndCycleAsync(resolvedYear, cycleCode, ct)
            .ConfigureAwait(false);
        return Results.Ok(rows.Select(ToDto).ToArray());
    }

    private static async Task<IResult> UpsertDocumentAsync(
        HttpContext httpContext,
        TimetableDataUpsertRequest? request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ITimetableDataStore store,
        IImportLifecycleAuditSink importAuditSink,
        IAcademicWriteGuard writeGuard,
        IActorProvider actorProvider,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        if (request is null)
        {
            return BadRequest(httpContext, "INVALID_INPUT", "Request body is required.");
        }

        if (!TryResolveScope(httpContext, accessor, request.SchoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        if (!CycleMatches(request.CycleCode, cycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "The request cycle does not match the active cycle.");
        }

        ServerRequestContext requestContext = accessor.Current!;
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContext.Session.Role, TimetablePageId, ct).ConfigureAwait(false);
        await writeGuard.EnsureWritableAsync(resolvedYear, Capability.TimetableWrite, ct).ConfigureAwait(false);
        Func<IResult, CancellationToken, Task> writeOutcome = RequireOutcomeWriter(requestContext);

        return await unitOfWork.ExecuteAsync(async token =>
        {
            await store.UpsertAsync(
                resolvedYear,
                cycleCode,
                request.DataJson,
                request.ExpectedRevision,
                request.ExpectedGenerationId,
                request.PolicyJson,
                request.NewGenerationId,
                token).ConfigureAwait(false);
            TimetableDataRow row = await store.GetAsync(resolvedYear, cycleCode, token).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The timetable row was not available after a successful save.");
            IResult response = Results.Ok(ToDto(row));
            await writeOutcome(response, token).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> DeleteDocumentAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ITimetableDataStore store,
        IAcademicWriteGuard writeGuard,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, accessor, schoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        ServerRequestContext requestContext = accessor.Current!;
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContext.Session.Role, TimetablePageId, ct).ConfigureAwait(false);
        await writeGuard.EnsureWritableAsync(resolvedYear, Capability.TimetableWrite, ct).ConfigureAwait(false);
        Func<IResult, CancellationToken, Task> writeOutcome = RequireOutcomeWriter(requestContext);

        return await unitOfWork.ExecuteAsync(async token =>
        {
            TimetableDataRow? existing = await store.GetAsync(resolvedYear, cycleCode, token).ConfigureAwait(false);
            if (existing is not null)
            {
                await store.DeleteAsync(resolvedYear, cycleCode, token).ConfigureAwait(false);
            }

            IResult response = Results.NoContent();
            await writeOutcome(response, token).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> RecordAuditAsync(
        HttpContext httpContext,
        TimetableAuditRequest? request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ITimetableAuditSink auditSink,
        IAcademicWriteGuard writeGuard,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        if (request is null)
        {
            return BadRequest(httpContext, "INVALID_INPUT", "Request body is required.");
        }

        if (!TryResolveScope(httpContext, accessor, request.SchoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        if (!CycleMatches(request.CycleCode, cycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "The request cycle does not match the active cycle.");
        }

        ServerRequestContext requestContext = accessor.Current!;
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContext.Session.Role, TimetablePageId, ct).ConfigureAwait(false);
        await writeGuard.EnsureWritableAsync(
            resolvedYear, Capability.TimetableWrite, ct).ConfigureAwait(false);
        Func<IResult, CancellationToken, Task> writeOutcome = RequireOutcomeWriter(requestContext);
        TimetableDocument document = TimetableDocumentCodec.Decode(request.DocumentJson);

        return await unitOfWork.ExecuteAsync(async token =>
        {
            await auditSink.RecordAsync(
                actorProvider.Current,
                resolvedYear,
                cycleCode,
                request.PreviousRevision,
                request.NewRevision,
                request.GenerationId,
                request.ChangedLessonsSummary,
                document,
                request.IsNew,
                token).ConfigureAwait(false);
            IResult response = Results.NoContent();
            await writeOutcome(response, token).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> ListSubjectAliasesAsync(
        HttpContext httpContext,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ISubjectAliasStore store,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, accessor, null, out string cycleCode, out _, out IResult? error))
        {
            return error!;
        }

        await RequireImportPageAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        IReadOnlyList<SubjectAlias> rows = await store.ListByCycleAsync(cycleCode, ct).ConfigureAwait(false);
        return Results.Ok(rows.Select(ToDto).ToArray());
    }

    private static async Task<IResult> UpsertSubjectAliasAsync(
        HttpContext httpContext,
        SubjectAliasUpsertRequest? request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ISubjectAliasStore store,
        IAcademicWriteGuard writeGuard,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        if (request is null)
        {
            return BadRequest(httpContext, "INVALID_INPUT", "Request body is required.");
        }

        if (!TryResolveScope(httpContext, accessor, null, out string cycleCode, out string schoolYear, out IResult? error))
        {
            return error!;
        }

        if (!CycleMatches(request.CycleCode, cycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "The request cycle does not match the active cycle.");
        }

        ServerRequestContext requestContext = accessor.Current!;
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContext.Session.Role, ImportCenterPageId, ct).ConfigureAwait(false);
        await writeGuard.EnsureWritableAsync(schoolYear, Capability.ImportWrite, ct).ConfigureAwait(false);
        Func<IResult, CancellationToken, Task> writeOutcome = RequireOutcomeWriter(requestContext);

        return await unitOfWork.ExecuteAsync(async token =>
        {
            await store.UpsertAsync(cycleCode, request.RawAlias, request.SubjectCode, request.Source, token)
                .ConfigureAwait(false);
            IResult response = Results.NoContent();
            await writeOutcome(response, token).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> ListSectionsAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ISectionStore store,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, accessor, schoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        await RequireImportPageAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        IReadOnlyList<Section> rows = await store.ListActiveByYearAndCycleAsync(resolvedYear, cycleCode, ct)
            .ConfigureAwait(false);
        return Results.Ok(rows.Select(ToDto).ToArray());
    }

    private static async Task<IResult> ListSectionAliasesAsync(
        HttpContext httpContext,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ISectionStore store,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, accessor, null, out string cycleCode, out _, out IResult? error))
        {
            return error!;
        }

        await RequireImportPageAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        IReadOnlyList<SectionAlias> rows = await store.ListAliasesByCycleAsync(cycleCode, ct).ConfigureAwait(false);
        return Results.Ok(rows.Select(ToDto).ToArray());
    }

    private static async Task<IResult> ListSectionMappingsAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IFetSectionMappingStore store,
        CancellationToken ct)
    {
        if (!TryResolveScope(httpContext, accessor, schoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        await RequireImportPageAsync(accessor, dbFactory, ct).ConfigureAwait(false);
        IReadOnlyList<FetSectionMapping> rows = await store.ListByYearAndCycleAsync(
            resolvedYear, cycleCode, ct).ConfigureAwait(false);
        return Results.Ok(rows.Select(ToDto).ToArray());
    }

    private static async Task<IResult> UpsertSectionMappingAsync(
        HttpContext httpContext,
        FetSectionMappingUpsertRequest? request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IFetSectionMappingStore store,
        IAcademicWriteGuard writeGuard,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        if (request is null)
        {
            return BadRequest(httpContext, "INVALID_INPUT", "Request body is required.");
        }

        if (!TryResolveScope(httpContext, accessor, request.SchoolYear, out string cycleCode, out string resolvedYear, out IResult? error))
        {
            return error!;
        }

        if (!CycleMatches(request.CycleCode, cycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "The request cycle does not match the active cycle.");
        }

        ServerRequestContext requestContext = accessor.Current!;
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, requestContext.Session.Role, ImportCenterPageId, ct).ConfigureAwait(false);
        await writeGuard.EnsureWritableAsync(resolvedYear, Capability.ImportWrite, ct).ConfigureAwait(false);
        Func<IResult, CancellationToken, Task> writeOutcome = RequireOutcomeWriter(requestContext);

        return await unitOfWork.ExecuteAsync(async token =>
        {
            await store.UpsertAsync(
                resolvedYear, cycleCode, request.SourceName, request.SectionCode, token).ConfigureAwait(false);
            IResult response = Results.NoContent();
            await writeOutcome(response, token).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task RequireImportPageAsync(
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        ServerRequestContext context = accessor.Current
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory, context.Session.Role, ImportCenterPageId, ct).ConfigureAwait(false);
    }

    private static Func<IResult, CancellationToken, Task> RequireOutcomeWriter(ServerRequestContext context) =>
        context.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("This write requires an idempotency claim.");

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

        if (!HasHeader(httpContext.Request.Headers, Pencil2HttpHeaders.CycleCode)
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
            error = BadRequest(httpContext, "SCHOOL_YEAR_REQUIRED", "The session school year is required.");
            return false;
        }

        string sessionYear = context.SelectedSchoolYear.Trim();
        string requested = string.IsNullOrWhiteSpace(requestedSchoolYear)
            ? sessionYear
            : requestedSchoolYear.Trim();
        if (!string.Equals(requested, sessionYear, StringComparison.Ordinal))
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
        schoolYear = sessionYear;
        error = null;
        return true;
    }

    private static bool HasHeader(IHeaderDictionary headers, string name) =>
        headers.TryGetValue(name, out StringValues values)
        && values.Count == 1
        && !string.IsNullOrWhiteSpace(values[0]);

    private static bool CycleMatches(string? suppliedCycle, string activeCycle) =>
        string.IsNullOrWhiteSpace(suppliedCycle)
        || string.Equals(suppliedCycle.Trim(), activeCycle, StringComparison.Ordinal);

    private static TimetableDataDocumentDto ToDto(TimetableDataRow row) =>
        new(
            row.SchoolYear,
            row.CycleCode,
            row.DataJson,
            row.UpdatedAt,
            row.Revision,
            row.GenerationId,
            row.PolicyJson);

    private static SubjectAliasDto ToDto(SubjectAlias row) =>
        new(
            row.CycleCode,
            row.RawAlias,
            row.NormalizedAlias,
            row.SubjectCode,
            row.Source,
            row.NormalizerVersion);

    private static SectionDto ToDto(Section row) =>
        new(
            row.SectionCode,
            row.RawName,
            row.NormalizedName,
            row.CycleCode,
            row.LevelCode,
            row.StreamCode,
            row.SchoolYear,
            row.IsActive,
            row.NormalizerVersion);

    private static SectionAliasDto ToDto(SectionAlias row) =>
        new(
            row.CycleCode,
            row.RawAlias,
            row.NormalizedAlias,
            row.SectionCode,
            row.Source,
            row.NormalizerVersion);

    private static FetSectionMappingDto ToDto(FetSectionMapping row) =>
        new(row.SchoolYear, row.CycleCode, row.SourceName, row.SectionCode);

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));
}
