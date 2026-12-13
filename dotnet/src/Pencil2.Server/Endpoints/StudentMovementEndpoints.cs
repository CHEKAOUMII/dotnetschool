using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>Handlers for the students-movement page.</summary>
internal static class StudentMovementEndpoints
{
    internal static async Task<IResult> GetMovementsAsync(
        HttpContext httpContext,
        string schoolYear,
        ServerRequestContextAccessor accessor,
        CancellationToken ct)
    {
        await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, schoolYear, StudentManagementEndpoints.MovementPageId, ct)
            .ConfigureAwait(false);
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);

        StudentQueryService queries = StudentManagementEndpoints.ResolveQueryService(httpContext.RequestServices);
        IReadOnlyList<StudentMovementRow> rows = await queries.ListMovementsAsync(validYear, ct).ConfigureAwait(false);
        MovementStats stats = await queries.GetMovementStatsAsync(validYear, ct).ConfigureAwait(false);

        return Results.Ok(new StudentMovementsResponse(rows, stats));
    }

    internal static async Task<IResult> GetMovementSectionsAsync(
        HttpContext httpContext,
        string schoolYear,
        ServerRequestContextAccessor accessor,
        CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, schoolYear, StudentManagementEndpoints.MovementPageId, ct)
            .ConfigureAwait(false);
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);

        StudentMovementCorrectionService correctionService = StudentManagementEndpoints.ResolveMovementCorrectionService(httpContext.RequestServices);
        IReadOnlyList<string> sections = await correctionService
            .ListCanonicalSectionsAsync(validYear, context.ActiveCycleCode!.Trim(), ct)
            .ConfigureAwait(false);

        return Results.Ok(sections);
    }

    internal static async Task<IResult> RecordMovementAsync(
        HttpContext httpContext,
        StudentMovementRecordRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, request.SchoolYear, StudentManagementEndpoints.MovementPageId, ct)
            .ConfigureAwait(false);

        StudentCommandService commands = StudentManagementEndpoints.ResolveCommandService(httpContext.RequestServices);
        long configVersion = StudentManagementEndpointSupport.CurrentConfigVersion(httpContext.RequestServices);
        Func<IResult, CancellationToken, Task> writeOutcome = StudentManagementEndpointSupport.RequireIdempotencyClaim(
            requestContext,
            "Student movement record requires an idempotency claim.");

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            await commands.AddMovementAsync(
                new AddMovementRequest(
                    request.StudentCode,
                    request.MovementType,
                    request.FromSection,
                    request.ToSection,
                    request.MovementDate,
                    request.Notes,
                    request.SchoolYear),
                writeCt).ConfigureAwait(false);

            IResult response = Results.Ok(new StudentMovementRecordResponse(true, configVersion));
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    internal static async Task<IResult> GetMovementCorrectionSnapshotAsync(
        HttpContext httpContext,
        long movementId,
        string schoolYear,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        CancellationToken ct)
    {
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);
        AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);

        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, schoolYear, StudentManagementEndpoints.MovementPageId, ct)
            .ConfigureAwait(false);
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);
        string activeCycle = context.ActiveCycleCode!.Trim();

        if (movementId <= 0 || movementId > int.MaxValue)
        {
            return StudentManagementEndpointSupport.BadRequest(httpContext, "INVALID_MOVEMENT_ID", "Movement ID must be positive.");
        }

        StudentManagementEndpointSupport.PreventResponseCaching(httpContext.Response);
        StudentMovementCorrectionService correctionService = StudentManagementEndpoints.ResolveMovementCorrectionService(httpContext.RequestServices);
        StudentMovementCorrectionSnapshot? snapshot = await correctionService
            .ReadSnapshotAsync((int)movementId, ct)
            .ConfigureAwait(false);

        if (snapshot is null
            || !string.Equals(snapshot.SchoolYear, validYear, StringComparison.Ordinal)
            || !string.Equals(snapshot.CycleCode, activeCycle, StringComparison.Ordinal))
        {
            return Results.NotFound(new ApiErrorResponse(
                "MOVEMENT_NOT_FOUND",
                "تعذر العثور على حركة التلميذ في النطاق المحدد.",
                "NotFound",
                httpContext.TraceIdentifier));
        }

        IReadOnlyList<string> canonicalSections = await correctionService
            .ListCanonicalSectionsAsync(snapshot.SchoolYear, snapshot.CycleCode, ct)
            .ConfigureAwait(false);

        return Results.Ok(new StudentMovementCorrectionSnapshotResponse(snapshot, canonicalSections));
    }

    internal static async Task<IResult> CorrectMovementAsync(
        HttpContext httpContext,
        StudentMovementCorrectHttpRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IServerCorrectionTokenService correctionTokenService,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);
        AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, request.SchoolYear, StudentManagementEndpoints.MovementPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = requestContext.ActiveCycleCode!.Trim();

        StudentManagementEndpointSupport.RequireRequestedCycle(request.CycleCode, activeCycle);

        if (StudentManagementEndpointSupport.MissingConfirmedCorrection(httpContext, request.ConfirmedCorrection) is IResult missingCorrection)
        {
            return missingCorrection;
        }

        StudentMovementCorrectionRequest correctionRequest = BuildCorrectionRequest(request, activeCycle);
        StudentMovementCorrection.Validate(correctionRequest);
        CorrectionOperation expectedOperation = StudentMovementCorrection.For(correctionRequest, activeCycle);

        Func<IResult, CancellationToken, Task> writeOutcome = StudentManagementEndpointSupport.RequireIdempotencyClaim(
            requestContext,
            "Historical movement corrections require an idempotency claim.");

        StudentMovementCorrectionService correctionService = StudentManagementEndpoints.ResolveMovementCorrectionService(httpContext.RequestServices);
        long configVersion = StudentManagementEndpointSupport.CurrentConfigVersion(httpContext.RequestServices);

        return await correctionTokenService.ExecuteWithConfirmedCorrectionAsync(
            request.ConfirmedCorrection!,
            expectedOperation,
            correctionCt => StudentManagementEndpointSupport.InCorrectionTransactionAsync(
                unitOfWork,
                requestContext,
                async writeCt =>
                {
                    await correctionService
                        .CorrectHistoricalMovementAsync(correctionRequest, writeCt)
                        .ConfigureAwait(false);
                    IResult response = Results.Ok(new StudentMovementCorrectResponse(true, configVersion));
                    await writeOutcome(response, writeCt).ConfigureAwait(false);
                    return response;
                },
                correctionCt),
            ct).ConfigureAwait(false);
    }

    private static StudentMovementCorrectionRequest BuildCorrectionRequest(
        StudentMovementCorrectHttpRequest request,
        string activeCycle)
    {
        return new StudentMovementCorrectionRequest(
            MovementId: request.MovementId,
            StudentId: request.StudentId,
            StudentCode: request.StudentCode?.Trim() ?? string.Empty,
            SchoolYear: request.SchoolYear.Trim(),
            CycleCode: activeCycle,
            ExpectedMovementType: request.ExpectedMovementType,
            ExpectedFromSection: request.ExpectedFromSection,
            ExpectedToSection: request.ExpectedToSection,
            ExpectedMovementDate: request.ExpectedMovementDate,
            ExpectedNotes: request.ExpectedNotes,
            ExpectedMovementUpdatedAt: request.ExpectedMovementUpdatedAt,
            ProposedMovementType: request.ProposedMovementType,
            ProposedFromSection: request.ProposedFromSection,
            ProposedToSection: request.ProposedToSection,
            ProposedMovementDate: request.ProposedMovementDate,
            ProposedNotes: request.ProposedNotes,
            ExpectedStudentSection: request.ExpectedStudentSection,
            ExpectedStudentStatus: request.ExpectedStudentStatus,
            ExpectedStudentUpdatedAt: request.ExpectedStudentUpdatedAt,
            ProposedStudentSection: request.ProposedStudentSection,
            ProposedStudentStatus: request.ProposedStudentStatus,
            EnrollmentExplicitlyReviewed: request.EnrollmentExplicitlyReviewed,
            ExpectedTimelineHash: request.ExpectedTimelineHash?.Trim() ?? string.Empty,
            ExpectedMovementHash: request.ExpectedMovementHash?.Trim() ?? string.Empty,
            ExpectedStudentHash: request.ExpectedStudentHash?.Trim() ?? string.Empty,
            Reason: request.ConfirmedCorrection!.Reason.Trim());
    }
}
