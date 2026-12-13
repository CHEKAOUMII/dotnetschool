using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>Handlers for the students-status page.</summary>
internal static class StudentStatusEndpoints
{
    internal static async Task<IResult> QueryStatusAsync(
        HttpContext httpContext,
        StudentStatusQueryRequest request,
        ServerRequestContextAccessor accessor,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, request.SchoolYear, StudentManagementEndpoints.StatusPageId, ct)
            .ConfigureAwait(false);
        StudentManagementEndpointSupport.RejectDifferentCycleWhenSpecified(
            request.CycleCode,
            context.ActiveCycleCode!.Trim());

        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);
        StudentQueryService queries = StudentManagementEndpoints.ResolveQueryService(httpContext.RequestServices);
        StudentsByStatusResult result = await queries
            .GetByStatusAsync(
                validYear,
                request.Status ?? string.Empty,
                request.Section ?? string.Empty,
                request.SearchTerm ?? string.Empty,
                ct)
            .ConfigureAwait(false);

        return Results.Ok(result);
    }

    internal static async Task<IResult> BulkUpdateStatusAsync(
        HttpContext httpContext,
        StudentStatusBulkUpdateRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IStudentRepository repository,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);

        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, request.SchoolYear, StudentManagementEndpoints.StatusPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = context.ActiveCycleCode!.Trim();
        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);

        if (request.Items is null)
        {
            return StudentManagementEndpointSupport.BadRequest(httpContext, "INVALID_INPUT", "Items are required.");
        }

        List<(long StudentId, string Status)> pairs = request.Items
            .Select(item => (item.StudentId, item.Status))
            .ToList();

        long[] targetIds = pairs
            .Select(p => p.StudentId)
            .Where(id => id > 0 && id <= int.MaxValue)
            .Distinct()
            .ToArray();
        if (targetIds.Length > 0)
        {
            IReadOnlyList<StudentRecordYear> recordYears = await repository
                .ListRecordYearsByIdsAsync(targetIds, activeCycle, ct)
                .ConfigureAwait(false);
            foreach (StudentRecordYear row in recordYears)
            {
                StudentManagementEndpointSupport.RequireRecordInSessionYear(
                    row.SchoolYear,
                    validYear,
                    "لا يمكن تحديث وضعية تلاميذ خارج سنة الجلسة المحددة.");
            }
        }

        StudentCommandService commands = StudentManagementEndpoints.ResolveCommandService(httpContext.RequestServices);
        long configVersion = StudentManagementEndpointSupport.CurrentConfigVersion(httpContext.RequestServices);
        Func<IResult, CancellationToken, Task> writeOutcome = StudentManagementEndpointSupport.RequireIdempotencyClaim(
            context,
            "Student status bulk update requires an idempotency claim.");

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            int updated = await commands.UpdateStatusBulkAsync(pairs, writeCt).ConfigureAwait(false);
            IResult response = Results.Ok(new StudentStatusBulkUpdateResponse(updated, configVersion));
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }
}
