using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Server endpoints for the 4 student management pages:
/// <c>students-register</c>, <c>students-movement</c>, <c>students-status</c>, and <c>students-files</c>.
/// </summary>
public static class StudentManagementEndpoints
{
    public const string RegisterPageId = "students-register";
    public const string MovementPageId = "students-movement";
    public const string StatusPageId = "students-status";
    public const string FilesPageId = "students-files";

    /// <summary>
    /// Registers server-side student management application services when not already registered.
    /// </summary>
    public static IServiceCollection AddStudentManagementServerServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddTransient<StudentQueryService>();
        services.TryAddTransient<StudentCommandService>(static sp => new StudentCommandService(
            sp.GetRequiredService<IStudentRepository>(),
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<IUnitOfWork>(),
            sp.GetService<IAcademicWriteGuard>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<IStudentFileCorrectionStore>()));
        services.TryAddTransient<StudentMovementCorrectionService>(static sp => new StudentMovementCorrectionService(
            sp.GetRequiredService<IStudentMovementCorrectionStore>(),
            sp.GetRequiredService<IAcademicWriteGuard>(),
            sp.GetRequiredService<IActorProvider>(),
            sp.GetService<TimeProvider>()));

        return services;
    }

    /// <summary>
    /// Maps student management endpoints under <c>/api/v1/students</c>.
    /// </summary>
    public static RouteGroupBuilder MapStudentManagementEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup("/api/v1/students");

        // students-register
        group.MapGet("/register/detail", GetRegisterDetailAsync);
        group.MapGet("/register/code-index", GetCodeIndexAsync);
        group.MapPost("/register/code-cycle-lookup", GetCodeCycleLookupAsync);
        group.MapPost("/register/save", SaveStudentAsync)
            .WithMetadata(new IdempotencyMetadata("students.register.save", Capability.StudentsWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/register/delete", DeleteStudentAsync)
            .WithMetadata(new IdempotencyMetadata("students.register.delete", Capability.StudentsWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        // students-movement
        group.MapGet("/movements", GetMovementsAsync);
        group.MapGet("/movements/sections", GetMovementSectionsAsync);
        group.MapPost("/movements/record", RecordMovementAsync)
            .WithMetadata(new IdempotencyMetadata("students.movements.record", Capability.StudentsWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapGet("/movements/{movementId:long}/correction-snapshot", GetMovementCorrectionSnapshotAsync);
        group.MapPost("/movements/correct", CorrectMovementAsync)
            .WithMetadata(new IdempotencyMetadata("students.movements.correct", Capability.StudentsWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        // students-status
        group.MapPost("/status/query", QueryStatusAsync);
        group.MapPost("/status/bulk-update", BulkUpdateStatusAsync)
            .WithMetadata(new IdempotencyMetadata("students.status.bulk-update", Capability.StudentsWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        // students-files
        group.MapGet("/files", GetFilesAsync);
        group.MapPost("/files/toggle", ToggleFileAsync)
            .WithMetadata(new IdempotencyMetadata("students.files.toggle", Capability.StudentFilesWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/files/bulk", BulkUpsertFilesAsync)
            .WithMetadata(new IdempotencyMetadata("students.files.bulk", Capability.StudentFilesWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapGet("/files/correction-snapshot", GetFileCorrectionSnapshotAsync);
        group.MapPost("/files/correct", CorrectFileAsync)
            .WithMetadata(new IdempotencyMetadata("students.files.correct", Capability.StudentFilesWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        return group;
    }

    // ---- students-register ----

    private static async Task<IResult> GetRegisterDetailAsync(
        HttpContext httpContext,
        string schoolYear,
        long? studentId,
        string? code,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentRepository repository,
        CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, schoolYear, RegisterPageId, ct)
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

    private static async Task<IResult> GetCodeIndexAsync(
        HttpContext httpContext,
        string schoolYear,
        string? studentCode,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentRepository repository,
        CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, schoolYear, RegisterPageId, ct)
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

    private static async Task<IResult> GetCodeCycleLookupAsync(
        HttpContext httpContext,
        StudentCodeCycleLookupRequest request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentRepository repository,
        CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, RegisterPageId, ct)
            .ConfigureAwait(false);

        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);
        if (request.StudentCodes is null)
        {
            return Results.BadRequest(new ApiErrorResponse(
                "INVALID_INPUT",
                "StudentCodes is required.",
                "Validation",
                httpContext.TraceIdentifier));
        }

        string[] studentCodes = request.StudentCodes
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (studentCodes.Length > StudentCodeCycleLookupRequest.MaxCodes)
        {
            return Results.BadRequest(new ApiErrorResponse(
                "TOO_MANY_CODE_LOOKUPS",
                $"At most {StudentCodeCycleLookupRequest.MaxCodes.ToString(System.Globalization.CultureInfo.InvariantCulture)} student codes may be requested.",
                "Validation",
                httpContext.TraceIdentifier));
        }

        IReadOnlySet<string> foreignCodes = await repository
            .FindCodesInOtherCyclesAsync(validYear, context.ActiveCycleCode!, studentCodes, ct)
            .ConfigureAwait(false);
        return Results.Ok(new StudentCodeCycleLookupResponse(foreignCodes.ToArray()));
    }

    private static async Task<IResult> SaveStudentAsync(
        HttpContext httpContext,
        StudentRegisterSaveRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentRepository repository,
        IServerCorrectionTokenService correctionTokenService,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, RegisterPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = requestContext.ActiveCycleCode!.Trim();
        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);

        if (request.Fields is null)
        {
            return BadRequest(httpContext, "INVALID_INPUT", "Student fields are required.");
        }

        StudentCommandService commands = ResolveCommandService(httpContext.RequestServices);
        long currentConfigVersion = httpContext.RequestServices.GetService<IConfigVersionService>()?.CurrentVersion ?? 0;
        var writeOutcome = requestContext.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Student register save requires an idempotency claim.");

        if (request.ConfirmedCorrection is not null)
        {
            AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);

            if (string.IsNullOrWhiteSpace(request.ConfirmedCorrection.Reason))
            {
                return BadRequest(httpContext, "CORRECTION_REASON_REQUIRED", "A non-empty correction reason is required.");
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
                async correctionCt =>
                {
                    try
                    {
                        return await unitOfWork.ExecuteAsync(async writeCt =>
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

                if (!string.Equals(existing.SchoolYear, validYear, StringComparison.Ordinal))
                {
                    throw new BusinessRuleException(
                        "لا يمكن تعديل سجل تلميذ خارج سنة الجلسة المحددة.",
                        "SESSION_SCHOOL_YEAR_MISMATCH");
                }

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

    private static async Task<IResult> DeleteStudentAsync(
        HttpContext httpContext,
        StudentRegisterDeleteRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentRepository repository,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, RegisterPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = requestContext.ActiveCycleCode!.Trim();
        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);

        if (request.StudentId <= 0)
        {
            throw new StudentValidationException("معرف التلميذ غير صالح.");
        }

        Student? existing = await repository.GetByIdAsync(request.StudentId, activeCycle, ct).ConfigureAwait(false);
        if (existing is not null && !string.Equals(existing.SchoolYear, validYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "لا يمكن حذف تلميذ خارج سنة الجلسة المحددة.",
                "SESSION_SCHOOL_YEAR_MISMATCH");
        }

        StudentCommandService commands = ResolveCommandService(httpContext.RequestServices);
        long configVersion = httpContext.RequestServices.GetService<IConfigVersionService>()?.CurrentVersion ?? 0;
        var writeOutcome = requestContext.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Student register delete requires an idempotency claim.");

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            var (success, error, deleted) = await commands.DeleteAsync(request.StudentId, writeCt).ConfigureAwait(false);
            IResult response = Results.Ok(new StudentRegisterDeleteResponse(success, error, deleted, configVersion));
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    // ---- students-movement ----

    private static async Task<IResult> GetMovementsAsync(
        HttpContext httpContext,
        string schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, schoolYear, MovementPageId, ct)
            .ConfigureAwait(false);
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);

        StudentQueryService queries = ResolveQueryService(httpContext.RequestServices);
        IReadOnlyList<StudentMovementRow> rows = await queries.ListMovementsAsync(validYear, ct).ConfigureAwait(false);
        MovementStats stats = await queries.GetMovementStatsAsync(validYear, ct).ConfigureAwait(false);

        return Results.Ok(new StudentMovementsResponse(rows, stats));
    }

    private static async Task<IResult> GetMovementSectionsAsync(
        HttpContext httpContext,
        string schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, schoolYear, MovementPageId, ct)
            .ConfigureAwait(false);
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);

        StudentMovementCorrectionService correctionService = ResolveMovementCorrectionService(httpContext.RequestServices);
        IReadOnlyList<string> sections = await correctionService
            .ListCanonicalSectionsAsync(validYear, context.ActiveCycleCode!.Trim(), ct)
            .ConfigureAwait(false);

        return Results.Ok(sections);
    }

    private static async Task<IResult> RecordMovementAsync(
        HttpContext httpContext,
        StudentMovementRecordRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, MovementPageId, ct)
            .ConfigureAwait(false);

        StudentCommandService commands = ResolveCommandService(httpContext.RequestServices);
        long configVersion = httpContext.RequestServices.GetService<IConfigVersionService>()?.CurrentVersion ?? 0;
        var writeOutcome = requestContext.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Student movement record requires an idempotency claim.");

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

    private static async Task<IResult> GetMovementCorrectionSnapshotAsync(
        HttpContext httpContext,
        long movementId,
        string schoolYear,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);
        AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);

        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, schoolYear, MovementPageId, ct)
            .ConfigureAwait(false);
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);
        string activeCycle = context.ActiveCycleCode!.Trim();

        if (movementId <= 0 || movementId > int.MaxValue)
        {
            return BadRequest(httpContext, "INVALID_MOVEMENT_ID", "Movement ID must be positive.");
        }

        httpContext.Response.Headers.CacheControl = "no-store";
        StudentMovementCorrectionService correctionService = ResolveMovementCorrectionService(httpContext.RequestServices);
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

    private static async Task<IResult> CorrectMovementAsync(
        HttpContext httpContext,
        StudentMovementCorrectHttpRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IServerCorrectionTokenService correctionTokenService,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);
        AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, MovementPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = requestContext.ActiveCycleCode!.Trim();

        if (!string.Equals(request.CycleCode?.Trim(), activeCycle, StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "The requested cycle differs from the active session cycle.");
        }

        if (request.ConfirmedCorrection is null)
        {
            return BadRequest(httpContext, "CORRECTION_CONFIRMATION_REQUIRED", "A confirmed correction envelope is required.");
        }

        if (string.IsNullOrWhiteSpace(request.ConfirmedCorrection.Reason))
        {
            return BadRequest(httpContext, "CORRECTION_REASON_REQUIRED", "A non-empty correction reason is required.");
        }

        StudentMovementCorrectionRequest correctionRequest = new(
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
            Reason: request.ConfirmedCorrection.Reason.Trim());

        StudentMovementCorrection.Validate(correctionRequest);
        CorrectionOperation expectedOperation = StudentMovementCorrection.For(correctionRequest, activeCycle);

        var writeOutcome = requestContext.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Historical movement corrections require an idempotency claim.");

        StudentMovementCorrectionService correctionService = ResolveMovementCorrectionService(httpContext.RequestServices);
        long configVersion = httpContext.RequestServices.GetService<IConfigVersionService>()?.CurrentVersion ?? 0;

        return await correctionTokenService.ExecuteWithConfirmedCorrectionAsync(
            request.ConfirmedCorrection,
            expectedOperation,
            async correctionCt =>
            {
                try
                {
                    return await unitOfWork.ExecuteAsync(async writeCt =>
                    {
                        await correctionService
                            .CorrectHistoricalMovementAsync(correctionRequest, writeCt)
                            .ConfigureAwait(false);
                        IResult response = Results.Ok(new StudentMovementCorrectResponse(true, configVersion));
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
            ct).ConfigureAwait(false);
    }

    // ---- students-status ----

    private static async Task<IResult> QueryStatusAsync(
        HttpContext httpContext,
        StudentStatusQueryRequest request,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, StatusPageId, ct)
            .ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(request.CycleCode)
            && !string.Equals(request.CycleCode.Trim(), context.ActiveCycleCode!.Trim(), StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "The requested cycle differs from the active session cycle.");
        }

        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);
        StudentQueryService queries = ResolveQueryService(httpContext.RequestServices);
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

    private static async Task<IResult> BulkUpdateStatusAsync(
        HttpContext httpContext,
        StudentStatusBulkUpdateRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentRepository repository,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentsWrite);

        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, StatusPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = context.ActiveCycleCode!.Trim();
        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);

        if (request.Items is null)
        {
            return BadRequest(httpContext, "INVALID_INPUT", "Items are required.");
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
            if (recordYears.Any(row => !string.Equals(row.SchoolYear, validYear, StringComparison.Ordinal)))
            {
                throw new BusinessRuleException(
                    "لا يمكن تحديث وضعية تلاميذ خارج سنة الجلسة المحددة.",
                    "SESSION_SCHOOL_YEAR_MISMATCH");
            }
        }

        StudentCommandService commands = ResolveCommandService(httpContext.RequestServices);
        long configVersion = httpContext.RequestServices.GetService<IConfigVersionService>()?.CurrentVersion ?? 0;
        var writeOutcome = context.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Student status bulk update requires an idempotency claim.");

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            int updated = await commands.UpdateStatusBulkAsync(pairs, writeCt).ConfigureAwait(false);
            IResult response = Results.Ok(new StudentStatusBulkUpdateResponse(updated, configVersion));
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    // ---- students-files ----

    private static async Task<IResult> GetFilesAsync(
        HttpContext httpContext,
        string schoolYear,
        ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        CancellationToken ct)
    {
        await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, schoolYear, FilesPageId, ct)
            .ConfigureAwait(false);
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);

        StudentQueryService queries = ResolveQueryService(httpContext.RequestServices);
        IReadOnlyList<StudentFileRow> rows = await queries.ListFilesByYearAsync(validYear, ct).ConfigureAwait(false);
        return Results.Ok(new StudentFilesResponse(rows));
    }

    private static async Task<IResult> ToggleFileAsync(
        HttpContext httpContext,
        StudentFileToggleRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentFilesWrite);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, FilesPageId, ct)
            .ConfigureAwait(false);

        StudentCommandService commands = ResolveCommandService(httpContext.RequestServices);
        long configVersion = httpContext.RequestServices.GetService<IConfigVersionService>()?.CurrentVersion ?? 0;
        var writeOutcome = requestContext.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Student file toggle requires an idempotency claim.");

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

    private static async Task<IResult> BulkUpsertFilesAsync(
        HttpContext httpContext,
        StudentFileBulkUpsertRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentFilesWrite);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, FilesPageId, ct)
            .ConfigureAwait(false);
        string validYear = StudentValidation.RequireSchoolYear(request.SchoolYear);

        if (request.Items is null)
        {
            return BadRequest(httpContext, "INVALID_INPUT", "Items are required.");
        }

        foreach (FileUpsertItem item in request.Items)
        {
            string itemYear = StudentValidation.RequireSchoolYear(item.SchoolYear);
            if (!string.Equals(itemYear, validYear, StringComparison.Ordinal))
            {
                throw new BusinessRuleException(
                    "لا يمكن حفظ وثائق لسنة تختلف عن سنة الجلسة المحددة.",
                    "SESSION_SCHOOL_YEAR_MISMATCH");
            }
        }

        StudentCommandService commands = ResolveCommandService(httpContext.RequestServices);
        var writeOutcome = requestContext.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Student file bulk upsert requires an idempotency claim.");

        return await unitOfWork.ExecuteAsync(async writeCt =>
        {
            FilesBulkResult result = await commands.UpsertFilesBulkAsync(request.Items, writeCt).ConfigureAwait(false);
            IResult response = Results.Ok(result);
            await writeOutcome(response, writeCt).ConfigureAwait(false);
            return response;
        }, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> GetFileCorrectionSnapshotAsync(
        HttpContext httpContext,
        string schoolYear,
        string studentCode,
        string docKey,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IStudentFileCorrectionStore fileCorrectionStore,
        CancellationToken ct)
    {
        AccessPolicy.Require(actorProvider.Current, Capability.StudentFilesWrite);
        AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);

        ServerRequestContext context = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, schoolYear, FilesPageId, ct)
            .ConfigureAwait(false);
        string validYear = StudentValidation.RequireSchoolYear(schoolYear);

        if (string.IsNullOrWhiteSpace(studentCode) || string.IsNullOrWhiteSpace(docKey))
        {
            return BadRequest(httpContext, "INVALID_INPUT", "studentCode and docKey are required.");
        }

        httpContext.Response.Headers.CacheControl = "no-store";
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

    private static async Task<IResult> CorrectFileAsync(
        HttpContext httpContext,
        StudentFileCorrectHttpRequest request,
        ServerRequestContextAccessor accessor,
        IActorProvider actorProvider,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        IServerCorrectionTokenService correctionTokenService,
        IUnitOfWork unitOfWork,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        AccessPolicy.Require(actorProvider.Current, Capability.StudentFilesWrite);
        AccessPolicy.Require(actorProvider.Current, Capability.YearReopen);

        ServerRequestContext requestContext = await ServerPageAccessGuard
            .RequireAcademicPageAsync(accessor, dbFactory, request.SchoolYear, FilesPageId, ct)
            .ConfigureAwait(false);
        string activeCycle = requestContext.ActiveCycleCode!.Trim();

        if (!string.Equals(request.CycleCode?.Trim(), activeCycle, StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "The requested cycle differs from the active session cycle.");
        }

        if (request.ConfirmedCorrection is null)
        {
            return BadRequest(httpContext, "CORRECTION_CONFIRMATION_REQUIRED", "A confirmed correction envelope is required.");
        }

        if (string.IsNullOrWhiteSpace(request.ConfirmedCorrection.Reason))
        {
            return BadRequest(httpContext, "CORRECTION_REASON_REQUIRED", "A non-empty correction reason is required.");
        }

        StudentFileCorrectionRequest correctionRequest = new(
            StudentId: request.StudentId,
            StudentCode: request.StudentCode?.Trim() ?? string.Empty,
            SchoolYear: request.SchoolYear.Trim(),
            CycleCode: activeCycle,
            DocKey: request.DocKey?.Trim() ?? string.Empty,
            ProposedIsPresent: request.ProposedIsPresent,
            ExpectedUpdatedAt: request.ExpectedUpdatedAt,
            ExpectedStateHash: request.ExpectedStateHash?.Trim() ?? string.Empty,
            Reason: request.ConfirmedCorrection.Reason.Trim());

        StudentFileCorrection.Validate(correctionRequest);
        CorrectionOperation expectedOperation = StudentFileCorrection.For(correctionRequest, activeCycle);

        var writeOutcome = requestContext.WriteIdempotencyOutcome
            ?? throw new InvalidOperationException("Historical student file corrections require an idempotency claim.");

        StudentCommandService commands = ResolveCommandService(httpContext.RequestServices);
        long configVersion = httpContext.RequestServices.GetService<IConfigVersionService>()?.CurrentVersion ?? 0;

        return await correctionTokenService.ExecuteWithConfirmedCorrectionAsync(
            request.ConfirmedCorrection,
            expectedOperation,
            async correctionCt =>
            {
                try
                {
                    return await unitOfWork.ExecuteAsync(async writeCt =>
                    {
                        await commands
                            .CorrectHistoricalStudentFileAsync(correctionRequest, writeCt)
                            .ConfigureAwait(false);
                        IResult response = Results.Ok(new StudentFileMutationResponse(true, configVersion));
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
            ct).ConfigureAwait(false);
    }

    // ---- helpers ----

    private static StudentQueryService ResolveQueryService(IServiceProvider services) =>
        services.GetService<StudentQueryService>()
        ?? new StudentQueryService(
            services.GetRequiredService<IStudentRepository>(),
            services.GetRequiredService<IActorProvider>());

    private static StudentCommandService ResolveCommandService(IServiceProvider services) =>
        services.GetService<StudentCommandService>()
        ?? new StudentCommandService(
            services.GetRequiredService<IStudentRepository>(),
            services.GetRequiredService<IActorProvider>(),
            services.GetRequiredService<IUnitOfWork>(),
            services.GetService<IAcademicWriteGuard>(),
            services.GetService<TimeProvider>(),
            services.GetService<IStudentFileCorrectionStore>());

    private static StudentMovementCorrectionService ResolveMovementCorrectionService(IServiceProvider services) =>
        services.GetService<StudentMovementCorrectionService>()
        ?? new StudentMovementCorrectionService(
            services.GetRequiredService<IStudentMovementCorrectionStore>(),
            services.GetRequiredService<IAcademicWriteGuard>(),
            services.GetRequiredService<IActorProvider>(),
            services.GetService<TimeProvider>());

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

    private static IResult BadRequest(HttpContext httpContext, string code, string message) =>
        Results.BadRequest(new ApiErrorResponse(code, message, "Validation", httpContext.TraceIdentifier));
}
