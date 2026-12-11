using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

internal static class SchoolFileEndpoints
{
    public static void MapSchoolFileEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/correspondence/school-files");
        group.MapGet("/register", ListAsync);
        ConfigureMutation(group.MapPost("/prepare", PrepareAsync), "prepare");
        ConfigureMutation(group.MapPost("/adopt", AdoptAsync), "adopt");
        ConfigureMutation(group.MapPost("/correct", CorrectAsync), "correct");
        ConfigureMutation(group.MapPost("/dispatch", DispatchAsync), "dispatch");
        ConfigureMutation(group.MapPost("/receive", ReceiveAsync), "receive");
    }

    private static void ConfigureMutation(RouteHandlerBuilder route, string action) => route
        .WithMetadata(new IdempotencyMetadata($"school-files.{action}", Capability.CorrespondenceWrite, IdempotencyTransactionMode.Filter))
        .AddEndpointFilter<IdempotencyEndpointFilter>();

    private static async Task<IResult> ListAsync(string schoolYear, MovementType direction,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> factory,
        ISchoolFileCorrespondence service, CancellationToken ct)
    {
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, factory, schoolYear, PageId(direction), ct).ConfigureAwait(false);
        return Results.Ok(await service.ListAsync(schoolYear, direction, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> PrepareAsync(SchoolFileLetterRequest request,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope dbScope,
        ISchoolFileCorrespondence service, CancellationToken ct)
    {
        await RequireWriteScopeAsync(request.SchoolYear, request.Direction, accessor, factory, dbScope, ct).ConfigureAwait(false);
        return Results.Ok(await service.PrepareAsync(request, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> AdoptAsync(SchoolFileAdoptionRequest request,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope dbScope,
        ISchoolFileCorrespondence service, CancellationToken ct)
    {
        await RequireWriteScopeAsync(request.SchoolYear, request.Direction, accessor, factory, dbScope, ct).ConfigureAwait(false);
        return Results.Ok(await service.AdoptUnresolvedAsync(request.SchoolYear, request.Direction,
            request.LetterId, request.ExpectedUpdatedAt, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> CorrectAsync(SchoolFileCorrectionRequest request,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope dbScope,
        ISchoolFileCorrespondence service, CancellationToken ct)
    {
        await RequireWriteScopeAsync(request.SchoolYear, request.Direction, accessor, factory, dbScope, ct).ConfigureAwait(false);
        return Results.Ok(await service.CorrectAsync(request, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> DispatchAsync(SchoolFileDispatchRequest request,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope dbScope,
        ISchoolFileCorrespondence service, CancellationToken ct)
    {
        await RequireWriteScopeAsync(request.SchoolYear, request.Direction, accessor, factory, dbScope, ct).ConfigureAwait(false);
        await service.RecordDispatchAsync(request.SchoolYear, request.Direction, request.BatchId, request.Reference, request.Date, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    private static async Task<IResult> ReceiveAsync(SchoolFileReceiptRequest request,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope dbScope,
        ISchoolFileCorrespondence service, CancellationToken ct)
    {
        await RequireWriteScopeAsync(request.SchoolYear, MovementType.Arrival, accessor, factory, dbScope, ct).ConfigureAwait(false);
        await service.RecordReceiptAsync(request.SchoolYear, request.LetterId, request.Reference, request.Date, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    private static async Task RequireWriteScopeAsync(string year, MovementType direction,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope dbScope, CancellationToken ct)
    {
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, factory, year, PageId(direction), ct).ConfigureAwait(false);
        await using DbContextLease lease = dbScope.Lease();
        if (lease.Context.Database.IsNpgsql())
        {
            await lease.Context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(134546, 2)", ct).ConfigureAwait(false);
        }
    }

    private static string PageId(MovementType direction) => direction switch
    {
        MovementType.Arrival => "school-file-request",
        MovementType.Departure => "school-file-send",
        _ => throw new StudentValidationException("نوع التحويل غير صالح لهذه المراسلة."),
    };
}
