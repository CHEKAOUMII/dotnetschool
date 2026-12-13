using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>Handlers for the students-register page.</summary>
internal static class StudentRegisterEndpoints
{
    internal static async Task<IResult> GetRegisterDetailAsync(
        HttpContext httpContext,
        string schoolYear,
        long? studentId,
        string? code,
        ServerRequestContextAccessor accessor,
        IStudentRepository repository,
        CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, schoolYear, StudentManagementEndpoints.RegisterPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = context.ActiveCycleCode!.Trim();
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);

        Student? student = null;
        if (studentId is > 0)
        {
            Student? candidate = await repository.GetByIdAsync(studentId.Value, activeCycle, ct).ConfigureAwait(false);
            if (candidate is not null && string.Equals(candidate.SchoolYear, validYear, StringComparison.Ordinal))
            {
                student = candidate;
            }
        }
        else if (!string.IsNullOrWhiteSpace(code))
        {
            student = await repository.GetByCodeAsync(code.Trim(), validYear, activeCycle, ct).ConfigureAwait(false);
        }

        IReadOnlyList<(string Section, string? Level)> pairs = await repository
            .ListSectionLevelsAsync(validYear, activeCycle, ct)
            .ConfigureAwait(false);
        StudentSectionLevelDto[] sectionLevels = pairs
            .Select(pair => new StudentSectionLevelDto(pair.Section, pair.Level ?? string.Empty))
            .ToArray();

        bool existsInAnyCycle = student is not null;
        if (!existsInAnyCycle && !string.IsNullOrWhiteSpace(code))
        {
            existsInAnyCycle = await repository.ExistsInAnyCycleAsync(code.Trim(), validYear, ct).ConfigureAwait(false);
        }

        return Results.Ok(new StudentRegisterDetailResponse(
            Found: student is not null,
            Student: student is null ? null : StudentMapper.ToDto(student),
            SectionLevels: sectionLevels,
            ExistsInAnyCycle: existsInAnyCycle));
    }

    internal static async Task<IResult> GetCodeIndexAsync(
        HttpContext httpContext,
        string schoolYear,
        string? studentCode,
        ServerRequestContextAccessor accessor,
        IStudentRepository repository,
        CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, schoolYear, StudentManagementEndpoints.RegisterPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = context.ActiveCycleCode!.Trim();
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);

        IReadOnlyList<CodeIndexEntry> entries = await repository
            .ListCodeIndexAsync(validYear, activeCycle, ct)
            .ConfigureAwait(false);
        bool existsInAnyCycle = false;
        if (!string.IsNullOrWhiteSpace(studentCode))
        {
            existsInAnyCycle = await repository
                .ExistsInAnyCycleAsync(studentCode.Trim(), validYear, ct)
                .ConfigureAwait(false);
        }

        return Results.Ok(new StudentCodeIndexResponse(entries, existsInAnyCycle));
    }

    internal static async Task<IResult> GetCodeCycleLookupAsync(
        HttpContext httpContext,
        StudentCodeCycleLookupRequest request,
        ServerRequestContextAccessor accessor,
        IStudentRepository repository,
        CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, request.SchoolYear, StudentManagementEndpoints.RegisterPageId, ct)
            .ConfigureAwait(false);

        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);
        if (request.StudentCodes is null)
        {
            return StudentManagementEndpointSupport.BadRequest(httpContext, "INVALID_INPUT", "StudentCodes is required.");
        }

        string[] studentCodes = request.StudentCodes
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (studentCodes.Length > StudentCodeCycleLookupRequest.MaxCodes)
        {
            return StudentManagementEndpointSupport.BadRequest(
                httpContext,
                "TOO_MANY_CODE_LOOKUPS",
                $"At most {StudentCodeCycleLookupRequest.MaxCodes.ToString(System.Globalization.CultureInfo.InvariantCulture)} student codes may be requested.");
        }

        IReadOnlySet<string> foreignCodes = await repository
            .FindCodesInOtherCyclesAsync(validYear, context.ActiveCycleCode!, studentCodes, ct)
            .ConfigureAwait(false);
        return Results.Ok(new StudentCodeCycleLookupResponse(foreignCodes.ToArray()));
    }

    internal static async Task<IResult> SaveStudentAsync(
        HttpContext httpContext,
        StudentRegisterSaveRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IStudentRepository repository,
        IServerCorrectionTokenService correctionTokenService,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, request.SchoolYear, StudentManagementEndpoints.RegisterPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = requestContext.ActiveCycleCode!.Trim();
        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);

        if (request.Fields is null)
        {
            return StudentManagementEndpointSupport.BadRequest(httpContext, "INVALID_INPUT", "Student fields are required.");
        }

        StudentCommandService commands = StudentManagementEndpoints.ResolveCommandService(httpContext.RequestServices);
        long currentConfigVersion = StudentManagementEndpointSupport.CurrentConfigVersion(httpContext.RequestServices);
        Func<IResult, CancellationToken, Task> writeOutcome = StudentManagementEndpointSupport.RequireIdempotencyClaim(
            requestContext,
            "Student register save requires an idempotency claim.");

        if (request.ConfirmedCorrection is not null)
        {
            AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);

            if (StudentManagementEndpointSupport.MissingCorrectionReason(httpContext, request.ConfirmedCorrection.Reason) is IResult missingReason)
            {
                return missingReason;
            }

            if (request.StudentId is not > 0)
            {
                throw new StudentValidationException("معرف التلميذ غير صالح.");
            }

            long targetId = request.StudentId.Value;
            Dictionary<string, object?> correctionFields = ToObjectDictionary(request.Fields);
            StudentCorrectionRequest correctionRequest = new(
                targetId,
                validYear,
                correctionFields,
                request.ExpectedUpdatedAt,
                request.ConfirmedCorrection.Reason.Trim());
            CorrectionOperation expectedOperation = StudentCommandService.CorrectionFor(correctionRequest, activeCycle);

            return await correctionTokenService.ExecuteWithConfirmedCorrectionAsync(
                request.ConfirmedCorrection,
                expectedOperation,
                correctionCt => StudentManagementEndpointSupport.InCorrectionTransactionAsync(
                    unitOfWork,
                    requestContext,
                    async writeCt =>
                    {
                        var (success, error, updated) = await commands
                            .CorrectHistoricalStudentAsync(correctionRequest, writeCt)
                            .ConfigureAwait(false);
                        if (!success)
                        {
                            throw new StudentValidationException(error ?? "تعذر تصحيح سجل التلميذ.");
                        }

                        Student? updatedStudent = await repository
                            .GetByIdAsync(targetId, activeCycle, writeCt)
                            .ConfigureAwait(false);
                        IResult response = Results.Ok(new StudentRegisterSaveResponse(
                            true,
                            null,
                            targetId,
                            updated,
                            updatedStudent?.UpdatedAt,
                            currentConfigVersion));
                        await writeOutcome(response, writeCt).ConfigureAwait(false);
                        return response;
                    },
                    correctionCt),
                ct).ConfigureAwait(false);
        }

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            try
            {
                if (request.StudentId is null)
                {
                    CreateStudentRequest createRequest = BuildCreateRequest(validYear, request.Fields);
                    long createdId = await commands.CreateAsync(createRequest, writeCt).ConfigureAwait(false);
                    Student? created = await repository.GetByIdAsync(createdId, activeCycle, writeCt).ConfigureAwait(false);
                    IResult response = Results.Ok(new StudentRegisterSaveResponse(
                        true,
                        null,
                        createdId,
                        1,
                        created?.UpdatedAt,
                        currentConfigVersion));
                    await writeOutcome(response, writeCt).ConfigureAwait(false);
                    return response;
                }

                if (request.StudentId.Value <= 0)
                {
                    throw new StudentValidationException("معرف التلميذ غير صالح.");
                }

                long editId = request.StudentId.Value;
                Student? existing = await repository.GetByIdAsync(editId, activeCycle, writeCt).ConfigureAwait(false);
                if (existing is null)
                {
                    return Results.NotFound(new ApiErrorResponse(
                        "STUDENT_NOT_FOUND",
                        "التلميذ غير موجود.",
                        "NotFound",
                        httpContext.TraceIdentifier));
                }

                StudentManagementEndpointSupport.RequireRecordInSessionYear(
                    existing.SchoolYear,
                    validYear,
                    "لا يمكن تعديل سجل تلميذ خارج سنة الجلسة المحددة.");

                Dictionary<string, object?> updateFields = ToObjectDictionary(request.Fields);
                var (success, error, updated) = await commands
                    .UpdateAsync(editId, updateFields, request.ExpectedUpdatedAt, writeCt)
                    .ConfigureAwait(false);
                if (!success)
                {
                    throw new StudentValidationException(error ?? "تعذر الحفظ");
                }

                Student? refreshed = await repository.GetByIdAsync(editId, activeCycle, writeCt).ConfigureAwait(false);
                IResult editResponse = Results.Ok(new StudentRegisterSaveResponse(
                    true,
                    null,
                    editId,
                    updated,
                    refreshed?.UpdatedAt,
                    currentConfigVersion));
                await writeOutcome(editResponse, writeCt).ConfigureAwait(false);
                return editResponse;
            }
            catch (RosterArchiveException archiveEx)
            {
                return Results.UnprocessableEntity(new StudentArchiveConflictError(
                    archiveEx.Code ?? RosterArchiveCodes.IdentityConflict,
                    archiveEx.Message,
                    "BusinessRule",
                    httpContext.TraceIdentifier,
                    archiveEx.MatchId,
                    archiveEx.ArchivedAt));
            }
        }, ct).ConfigureAwait(false);
    }

    internal static async Task<IResult> DeleteStudentAsync(
        HttpContext httpContext,
        StudentRegisterDeleteRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IStudentRepository repository,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, request.SchoolYear, StudentManagementEndpoints.RegisterPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = requestContext.ActiveCycleCode!.Trim();
        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);

        if (request.StudentId <= 0)
        {
            throw new StudentValidationException("معرف التلميذ غير صالح.");
        }

        Student? existing = await repository.GetByIdAsync(request.StudentId, activeCycle, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            StudentManagementEndpointSupport.RequireRecordInSessionYear(
                existing.SchoolYear,
                validYear,
                "لا يمكن حذف تلميذ خارج سنة الجلسة المحددة.");
        }

        StudentCommandService commands = StudentManagementEndpoints.ResolveCommandService(httpContext.RequestServices);
        long configVersion = StudentManagementEndpointSupport.CurrentConfigVersion(httpContext.RequestServices);
        Func<IResult, CancellationToken, Task> writeOutcome = StudentManagementEndpointSupport.RequireIdempotencyClaim(
            requestContext,
            "Student register delete requires an idempotency claim.");

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            var (success, error, deleted) = await commands.DeleteAsync(request.StudentId, writeCt).ConfigureAwait(false);
            IResult response = Results.Ok(new StudentRegisterDeleteResponse(success, error, deleted, configVersion));
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static CreateStudentRequest BuildCreateRequest(
        string schoolYear,
        IReadOnlyDictionary<string, string?> rawFields)
    {
        Dictionary<string, object?> normalized = StudentValidation.NormalizeAliases(ToObjectDictionary(rawFields));
        string? Get(string key) => normalized.TryGetValue(key, out object? val) ? val as string : null;

        return new CreateStudentRequest(
            Code: Get("code") ?? string.Empty,
            FullName: Get("full_name") ?? string.Empty,
            FamilyName: Get("family_name"),
            BirthDate: Get("birth_date"),
            BirthPlace: Get("birth_place"),
            Gender: Get("gender"),
            Section: Get("section"),
            Level: Get("level"),
            SchoolName: Get("school_name"),
            SchoolYear: schoolYear,
            Status: Get("status"),
            RegistrationType: Get("registration_type"));
    }

    private static Dictionary<string, object?> ToObjectDictionary(IReadOnlyDictionary<string, string?> fields)
    {
        Dictionary<string, object?> copy = new(fields.Count, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string?> kv in fields)
        {
            copy[kv.Key] = kv.Value;
        }

        return copy;
    }
}
