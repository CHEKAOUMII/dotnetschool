using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Server.Reliability;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Server endpoints for the 4 student management pages:
/// <c>students-register</c>, <c>students-movement</c>, <c>students-status</c>, and <c>students-files</c>.
/// HTTP paths, methods, idempotency operations, and write capabilities stay registered here.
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
        group.MapGet("/register/detail", StudentRegisterEndpoints.GetRegisterDetailAsync);
        group.MapGet("/register/code-index", StudentRegisterEndpoints.GetCodeIndexAsync);
        group.MapPost("/register/code-cycle-lookup", StudentRegisterEndpoints.GetCodeCycleLookupAsync);
        group.MapPost("/register/save", StudentRegisterEndpoints.SaveStudentAsync)
            .WithMetadata(new IdempotencyMetadata("students.register.save", Capability.StudentsWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/register/delete", StudentRegisterEndpoints.DeleteStudentAsync)
            .WithMetadata(new IdempotencyMetadata("students.register.delete", Capability.StudentsWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        // students-movement
        group.MapGet("/movements", StudentMovementEndpoints.GetMovementsAsync);
        group.MapGet("/movements/sections", StudentMovementEndpoints.GetMovementSectionsAsync);
        group.MapPost("/movements/record", StudentMovementEndpoints.RecordMovementAsync)
            .WithMetadata(new IdempotencyMetadata("students.movements.record", Capability.StudentsWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapGet("/movements/{movementId:long}/correction-snapshot", StudentMovementEndpoints.GetMovementCorrectionSnapshotAsync);
        group.MapPost("/movements/correct", StudentMovementEndpoints.CorrectMovementAsync)
            .WithMetadata(new IdempotencyMetadata("students.movements.correct", Capability.StudentsWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        // students-status
        group.MapPost("/status/query", StudentStatusEndpoints.QueryStatusAsync);
        group.MapPost("/status/bulk-update", StudentStatusEndpoints.BulkUpdateStatusAsync)
            .WithMetadata(new IdempotencyMetadata("students.status.bulk-update", Capability.StudentsWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        // students-files
        group.MapGet("/files", StudentFileEndpoints.GetFilesAsync);
        group.MapPost("/files/toggle", StudentFileEndpoints.ToggleFileAsync)
            .WithMetadata(new IdempotencyMetadata("students.files.toggle", Capability.StudentFilesWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/files/bulk", StudentFileEndpoints.BulkUpsertFilesAsync)
            .WithMetadata(new IdempotencyMetadata("students.files.bulk", Capability.StudentFilesWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapGet("/files/correction-snapshot", StudentFileEndpoints.GetFileCorrectionSnapshotAsync);
        group.MapPost("/files/correct", StudentFileEndpoints.CorrectFileAsync)
            .WithMetadata(new IdempotencyMetadata("students.files.correct", Capability.StudentFilesWrite, IdempotencyTransactionMode.Handler))
            .AddEndpointFilter<IdempotencyEndpointFilter>();

        return group;
    }

    internal static StudentQueryService ResolveQueryService(IServiceProvider services) =>
        services.GetService<StudentQueryService>()
        ?? new StudentQueryService(
            services.GetRequiredService<IStudentRepository>(),
            services.GetRequiredService<IActorProvider>());

    internal static StudentCommandService ResolveCommandService(IServiceProvider services) =>
        services.GetService<StudentCommandService>()
        ?? new StudentCommandService(
            services.GetRequiredService<IStudentRepository>(),
            services.GetRequiredService<IActorProvider>(),
            services.GetRequiredService<IUnitOfWork>(),
            services.GetService<IAcademicWriteGuard>(),
            services.GetService<TimeProvider>(),
            services.GetService<IStudentFileCorrectionStore>());

    internal static StudentMovementCorrectionService ResolveMovementCorrectionService(IServiceProvider services) =>
        services.GetService<StudentMovementCorrectionService>()
        ?? new StudentMovementCorrectionService(
            services.GetRequiredService<IStudentMovementCorrectionStore>(),
            services.GetRequiredService<IAcademicWriteGuard>(),
            services.GetRequiredService<IActorProvider>(),
            services.GetService<TimeProvider>());
}
