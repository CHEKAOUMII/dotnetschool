using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Absences;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Parent absence-letter endpoints: a read-only listing scoped by page access, active
/// education cycle, session school year and authoritative record queries, plus the
/// single, batch and print-status writes gated by <see cref="Capability.AbsenceLettersWrite"/>.
/// School-file correspondence stays on its own endpoints and capability.
/// Parent wires this via <c>app.MapCorrespondenceEndpoints()</c> in <c>Program.cs</c>.
/// </summary>
public static class CorrespondenceEndpoints
{
    public const string CorrespondencePageKey = "absence-correspondence";

    /// <summary>Maps read-only correspondence endpoints under <c>/api/v1/correspondence</c>.</summary>
    public static RouteGroupBuilder MapCorrespondenceEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/correspondence");
        group.MapGet("/letters", ListLettersAsync);
        group.MapPost("/letters", SaveLetterAsync)
            .WithMetadata(new IdempotencyMetadata("correspondence.save", Capability.AbsenceLettersWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/letters/batch", SaveBatchAsync)
            .WithMetadata(new IdempotencyMetadata("correspondence.save-batch", Capability.AbsenceLettersWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/letters/{id:long}/mark-printed", MarkPrintedAsync)
            .WithMetadata(new IdempotencyMetadata("correspondence.mark-printed", Capability.AbsenceLettersWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/letters/mark-printed-batch", MarkPrintedBatchAsync)
            .WithMetadata(new IdempotencyMetadata("correspondence.mark-printed-batch", Capability.AbsenceLettersWrite, IdempotencyTransactionMode.AfterHandler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        return group;
    }

    private static async Task<IResult> ListLettersAsync(
        HttpContext httpContext,
        string? schoolYear,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        ICorrespondenceRepository correspondenceRepository,
        IAbsenceStudentResolver studentResolver,
        IUnitOfWork unitOfWork,
        IActorProvider actorProvider,
        IAcademicWriteGuard writeGuard,
        CancellationToken ct)
    {
        ServerRequestContext requestContext = RequireActiveContext(requestContextAccessor);
        ServerPageAccessGuard.RequirePageAccess(
            requestContext.Session.Role,
            CorrespondencePageKey);

        if (string.IsNullOrWhiteSpace(requestContext.SelectedSchoolYear))
        {
            return BadRequest(
                httpContext,
                "SCHOOL_YEAR_REQUIRED",
                "The session school year (X-School-Year) is required.");
        }

        string sessionSchoolYear = requestContext.SelectedSchoolYear.Trim();
        string resolvedSchoolYear = string.IsNullOrWhiteSpace(schoolYear)
            ? sessionSchoolYear
            : schoolYear.Trim();
        if (!string.Equals(resolvedSchoolYear, sessionSchoolYear, StringComparison.Ordinal))
        {
            return BadRequest(
                httpContext,
                "CORRESPONDENCE_SCOPE_MISMATCH",
                "The correspondence school year must match the session school year.");
        }

        string cycleCode = requestContext.ActiveCycleCode!.Trim();
        CorrespondenceService correspondenceService =
            httpContext.RequestServices.GetService<CorrespondenceService>()
            ?? new CorrespondenceService(
                correspondenceRepository,
                studentResolver,
                unitOfWork,
                actorProvider,
                writeGuard);

        AmbientDbScope? ambientDbScope = httpContext.RequestServices.GetService<AmbientDbScope>();
        IReadOnlyList<CorrespondenceLetterDto> rows = ambientDbScope is not null
            ? await ambientDbScope
                .ReadAsync(token => correspondenceService.ListByYearAsync(resolvedSchoolYear, token), ct)
                .ConfigureAwait(false)
            : await correspondenceService.ListByYearAsync(resolvedSchoolYear, ct).ConfigureAwait(false);

        httpContext.Response.Headers.CacheControl = "no-store";

        List<CorrespondenceLetterSummaryDto> letters = rows
            .Where(row =>
                string.Equals(row.SchoolYear, resolvedSchoolYear, StringComparison.Ordinal)
                && string.Equals(row.CycleCode, cycleCode, StringComparison.Ordinal))
            .Select(row => new CorrespondenceLetterSummaryDto(
                row.Id,
                row.StudentCode,
                row.FullName,
                row.Section,
                row.LetterType,
                row.LetterDate,
                row.TotalHours,
                row.Printed))
            .ToList();

        AbsenceService? absenceService = httpContext.RequestServices.GetService<AbsenceService>();
        IStudentRepository? studentRepo = httpContext.RequestServices.GetService<IStudentRepository>();
        IReadOnlyList<StudentAbsenceSummaryDto> summaries = absenceService is not null
            ? await absenceService.GetSummaryByStudentAsync(resolvedSchoolYear, ct).ConfigureAwait(false)
            : [];
        IReadOnlyList<StudentSectionLevelDto> sectionCatalog = studentRepo is not null
            ? (await studentRepo.ListSectionLevelsAsync(resolvedSchoolYear, cycleCode, ct).ConfigureAwait(false))
                .Select(s => new StudentSectionLevelDto(s.Section, s.Level ?? string.Empty))
                .ToArray()
            : [];

        return Results.Ok(new CorrespondenceListResponse(cycleCode, resolvedSchoolYear, letters, summaries, sectionCatalog));
    }

    private static async Task<IResult> SaveLetterAsync(
        CorrespondenceLetter letter,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CorrespondenceService correspondenceService,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(letter);
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            requestContextAccessor,
            letter.SchoolYear,
            CorrespondencePageKey,
            ct).ConfigureAwait(false);
        letter.SchoolYear = context.SelectedSchoolYear!;
        letter.CycleCode = context.ActiveCycleCode!;
        long id = await correspondenceService.SaveAsync(letter, ct).ConfigureAwait(false);
        return Results.Ok(new SaveCorrespondenceLetterResponse(id));
    }

    private static async Task<IResult> SaveBatchAsync(
        IReadOnlyList<CorrespondenceLetter> letters,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CorrespondenceService correspondenceService,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(letters);
        string year = letters.Count > 0 && !string.IsNullOrWhiteSpace(letters[0].SchoolYear)
            ? letters[0].SchoolYear
            : requestContextAccessor.Current?.SelectedSchoolYear ?? string.Empty;
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            requestContextAccessor,
            year,
            CorrespondencePageKey,
            ct).ConfigureAwait(false);
        foreach (CorrespondenceLetter letter in letters)
        {
            letter.SchoolYear = context.SelectedSchoolYear!;
            letter.CycleCode = context.ActiveCycleCode!;
        }

        IReadOnlyList<long> ids = await correspondenceService.SaveBatchAsync(letters, ct).ConfigureAwait(false);
        return Results.Ok(new SaveCorrespondenceBatchResponse(ids));
    }

    private static async Task<IResult> MarkPrintedAsync(
        long id,
        string schoolYear,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CorrespondenceService correspondenceService,
        CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            requestContextAccessor,
            schoolYear,
            CorrespondencePageKey,
            ct).ConfigureAwait(false);
        await correspondenceService.MarkPrintedAsync(
            id, context.SelectedSchoolYear!, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    private static async Task<IResult> MarkPrintedBatchAsync(
        MarkCorrespondencePrintedBatchRequest request,
        ServerRequestContextAccessor requestContextAccessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CorrespondenceService correspondenceService,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            requestContextAccessor,
            request.SchoolYear,
            CorrespondencePageKey,
            ct).ConfigureAwait(false);
        await correspondenceService.MarkPrintedBatchAsync(
            request.Ids, context.SelectedSchoolYear!, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    private static ServerRequestContext RequireActiveContext(ServerRequestContextAccessor accessor)
    {
        ServerRequestContext? context = accessor.Current;
        if (context is null)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, "Authentication is required.");
        }

        if (string.IsNullOrWhiteSpace(context.ActiveCycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, "An active education cycle is required.");
        }

        return context;
    }

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));
}
