using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>Handlers for the students-files page.</summary>
internal static class StudentFileEndpoints
{
    internal static async Task<IResult> GetFilesAsync(
        HttpContext httpContext,
        string schoolYear,
        ServerRequestContextAccessor accessor,
        CancellationToken ct)
    {
        await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, schoolYear, StudentManagementEndpoints.FilesPageId, ct)
            .ConfigureAwait(false);
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);

        StudentQueryService queries = StudentManagementEndpoints.ResolveQueryService(httpContext.RequestServices);
        IReadOnlyList<StudentFileRow> rows = await queries.ListFilesByYearAsync(validYear, ct).ConfigureAwait(false);
        return Results.Ok(new StudentFilesResponse(rows));
    }

    internal static async Task<IResult> ToggleFileAsync(
        HttpContext httpContext,
        StudentFileToggleRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentFilesWrite);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, request.SchoolYear, StudentManagementEndpoints.FilesPageId, ct)
            .ConfigureAwait(false);

        StudentCommandService commands = StudentManagementEndpoints.ResolveCommandService(httpContext.RequestServices);
        long configVersion = StudentManagementEndpointSupport.CurrentConfigVersion(httpContext.RequestServices);
        Func<IResult, CancellationToken, Task> writeOutcome = StudentManagementEndpointSupport.RequireIdempotencyClaim(
            requestContext,
            "Student file toggle requires an idempotency claim.");

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            await commands
                .SetDocumentStatusAsync(request.StudentCode, request.SchoolYear, request.DocKey, request.IsPresent, writeCt)
                .ConfigureAwait(false);

            IResult response = Results.Ok(new StudentFileMutationResponse(true, configVersion));
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    internal static async Task<IResult> BulkUpsertFilesAsync(
        HttpContext httpContext,
        StudentFileBulkUpsertRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentFilesWrite);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, request.SchoolYear, StudentManagementEndpoints.FilesPageId, ct)
            .ConfigureAwait(false);
        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);

        if (request.Items is null)
        {
            return StudentManagementEndpointSupport.BadRequest(httpContext, "INVALID_INPUT", "Items are required.");
        }

        foreach (FileUpsertItem item in request.Items)
        {
            string itemYear = StudentValidation.RequireSchoolYear(item.SchoolYear);
            StudentManagementEndpointSupport.RequireRecordInSessionYear(
                itemYear,
                validYear,
                "لا يمكن حفظ وثائق لسنة تختلف عن سنة الجلسة المحددة.");
        }

        StudentCommandService commands = StudentManagementEndpoints.ResolveCommandService(httpContext.RequestServices);
        Func<IResult, CancellationToken, Task> writeOutcome = StudentManagementEndpointSupport.RequireIdempotencyClaim(
            requestContext,
            "Student file bulk upsert requires an idempotency claim.");

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            FilesBulkResult result = await commands.UpsertFilesBulkAsync(request.Items, writeCt).ConfigureAwait(false);
            IResult response = Results.Ok(result);
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    internal static async Task<IResult> GetFileCorrectionSnapshotAsync(
        HttpContext httpContext,
        string schoolYear,
        string studentCode,
        string docKey,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IStudentFileCorrectionStore fileCorrectionStore,
        CancellationToken ct)
    {
        AccessPolicy.Require(actorProvider.Current, Capability.StudentFilesWrite);
        AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);

        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, schoolYear, StudentManagementEndpoints.FilesPageId, ct)
            .ConfigureAwait(false);
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);

        if (string.IsNullOrWhiteSpace(studentCode) || string.IsNullOrWhiteSpace(docKey))
        {
            return StudentManagementEndpointSupport.BadRequest(httpContext, "INVALID_INPUT", "studentCode and docKey are required.");
        }

        StudentManagementEndpointSupport.PreventResponseCaching(httpContext.Response);
        StudentFileCorrectionSnapshot? snapshot = await fileCorrectionStore
            .ReadSnapshotAsync(studentCode.Trim(), validYear, context.ActiveCycleCode!.Trim(), docKey.Trim(), ct)
            .ConfigureAwait(false);

        if (snapshot is null)
        {
            return Results.NotFound(new ApiErrorResponse(
                "STUDENT_FILE_TARGET_NOT_FOUND",
                "تعذر العثور على سجل التلميذ في النطاق المحدد.",
                "NotFound",
                httpContext.TraceIdentifier));
        }

        return Results.Ok(snapshot);
    }

    internal static async Task<IResult> CorrectFileAsync(
        HttpContext httpContext,
        StudentFileCorrectHttpRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IServerCorrectionTokenService correctionTokenService,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentFilesWrite);
        AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, request.SchoolYear, StudentManagementEndpoints.FilesPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = requestContext.ActiveCycleCode!.Trim();

        StudentManagementEndpointSupport.RequireRequestedCycle(request.CycleCode, activeCycle);

        if (StudentManagementEndpointSupport.MissingConfirmedCorrection(httpContext, request.ConfirmedCorrection) is IResult missingCorrection)
        {
            return missingCorrection;
        }

        StudentFileCorrectionRequest correctionRequest = BuildCorrectionRequest(request, activeCycle);
        StudentFileCorrection.Validate(correctionRequest);
        CorrectionOperation expectedOperation = StudentFileCorrection.For(correctionRequest, activeCycle);

        Func<IResult, CancellationToken, Task> writeOutcome = StudentManagementEndpointSupport.RequireIdempotencyClaim(
            requestContext,
            "Historical student file corrections require an idempotency claim.");

        StudentCommandService commands = StudentManagementEndpoints.ResolveCommandService(httpContext.RequestServices);
        long configVersion = StudentManagementEndpointSupport.CurrentConfigVersion(httpContext.RequestServices);

        return await correctionTokenService.ExecuteWithConfirmedCorrectionAsync(
            request.ConfirmedCorrection!,
            expectedOperation,
            correctionCt => StudentManagementEndpointSupport.InCorrectionTransactionAsync(
                unitOfWork,
                requestContext,
                async writeCt =>
                {
                    await commands
                        .CorrectHistoricalStudentFileAsync(correctionRequest, writeCt)
                        .ConfigureAwait(false);
                    IResult response = Results.Ok(new StudentFileMutationResponse(true, configVersion));
                    await writeOutcome(response, writeCt).ConfigureAwait(false);
                    return response;
                },
                correctionCt),
            ct).ConfigureAwait(false);
    }

    private static StudentFileCorrectionRequest BuildCorrectionRequest(
        StudentFileCorrectHttpRequest request,
        string activeCycle)
    {
        return new StudentFileCorrectionRequest(
            StudentId: request.StudentId,
            StudentCode: request.StudentCode?.Trim() ?? string.Empty,
            SchoolYear: request.SchoolYear.Trim(),
            CycleCode: activeCycle,
            DocKey: request.DocKey?.Trim() ?? string.Empty,
            ProposedIsPresent: request.ProposedIsPresent,
            ExpectedUpdatedAt: request.ExpectedUpdatedAt,
            ExpectedStateHash: request.ExpectedStateHash?.Trim() ?? string.Empty,
            Reason: request.ConfirmedCorrection.Reason.Trim());
    }
}
