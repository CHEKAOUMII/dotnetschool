using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Contracts;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

internal static class InspectorEndpoints
{
    public const string PageId = "inspectors";

    public static void MapInspectorEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/staff/inspectors");
        group.MapPost("/query", QueryAsync);
        group.MapGet("/stats", StatsAsync);
        group.MapGet("/specialties", SpecialtiesAsync);
        group.MapPost("/save", SaveAsync)
            .WithMetadata(new IdempotencyMetadata("inspectors.save", Capability.InspectorsWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPost("/remove", RemoveAsync)
            .WithMetadata(new IdempotencyMetadata("inspectors.remove", Capability.InspectorsWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
    }

    private static async Task<IResult> QueryAsync(InspectorFilter filter, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> factory, IInspectorService service, CancellationToken ct)
    {
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, factory, filter.SchoolYear, PageId, ct).ConfigureAwait(false);
        return Results.Ok(await service.QueryAsync(filter with { SchoolYear = scope.SelectedSchoolYear!, PageSize = Math.Clamp(filter.PageSize, 1, 200) }, ct)
            .ConfigureAwait(false));
    }

    private static async Task<IResult> StatsAsync(string schoolYear, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> factory, IInspectorService service, CancellationToken ct)
    {
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, factory, schoolYear, PageId, ct).ConfigureAwait(false);
        return Results.Ok(await service.GetStatsAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> SpecialtiesAsync(string schoolYear, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> factory, IInspectorService service, CancellationToken ct)
    {
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, factory, schoolYear, PageId, ct).ConfigureAwait(false);
        return Results.Ok(await service.GetFilterSpecialtiesAsync(ct).ConfigureAwait(false));
    }

    private static async Task<IResult> SaveAsync(Inspector inspector, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> factory, IInspectorService service, IAcademicWriteGuard guard,
        AmbientDbScope dbScope, CancellationToken ct)
    {
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, factory, inspector.SchoolYear, PageId, ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        guard.Require(AcademicWriteIntent.ForYear(Capability.InspectorsWrite, year));
        if (inspector.Id == 0)
        {
            return Results.Ok(await service.AddAsync(inspector, ct).ConfigureAwait(false));
        }

        await RequireInspectorInYearAsync(dbScope, inspector.Id, year, ct).ConfigureAwait(false);
        return Results.Ok(await service.UpdateAsync(inspector, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> RemoveAsync(InspectorRemoveRequest request, ServerRequestContextAccessor accessor,
        IDbContextFactory<Pencil2DbContext> factory, IInspectorService service, IAcademicWriteGuard guard,
        AmbientDbScope dbScope, CancellationToken ct)
    {
        ServerRequestContext scope = await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, factory, request.SchoolYear, PageId, ct).ConfigureAwait(false);
        string year = scope.SelectedSchoolYear!;
        guard.Require(AcademicWriteIntent.ForYear(Capability.InspectorsWrite, year));
        await RequireInspectorInYearAsync(dbScope, request.Id, year, ct).ConfigureAwait(false);
        await service.DeleteAsync(request.Id, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    private static async Task RequireInspectorInYearAsync(AmbientDbScope dbScope, int id, string year, CancellationToken ct)
    {
        await using DbContextLease lease = dbScope.Lease();
        if (!await lease.Context.Inspectors.AnyAsync(inspector => inspector.Id == id && inspector.SchoolYear == year, ct).ConfigureAwait(false))
        {
            throw new StudentValidationException("المفتش غير موجود في السنة المحددة.");
        }
    }

    internal sealed class SelectedSchoolYearProvider(ServerRequestContextAccessor accessor) : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(accessor.Current?.SelectedSchoolYear);
    }
}
