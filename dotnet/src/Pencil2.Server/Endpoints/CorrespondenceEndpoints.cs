using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Read-only correspondence listing endpoint scoped by page access, active education cycle,
/// session school year, and authoritative correspondence record queries.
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
        await ServerPageAccessGuard.RequirePageAccessAsync(
            dbFactory,
            requestContext.Session.Role,
            CorrespondencePageKey,
            ct).ConfigureAwait(false);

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

        return Results.Ok(new CorrespondenceListResponse(cycleCode, resolvedSchoolYear, letters));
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
