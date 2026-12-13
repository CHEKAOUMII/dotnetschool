using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

internal static class StudentTransferEndpoints
{
    public static void MapStudentTransferEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/v1/students/transfers");
        group.MapGet("/register", ListAsync);
        group.MapPost("/link", LinkAsync)
            .WithMetadata(new IdempotencyMetadata("students.transfers.link", Capability.StudentsWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
        group.MapPut("/documents", SaveDocumentsAsync)
            .WithMetadata(new IdempotencyMetadata("students.transfers.documents", Capability.StudentsWrite, IdempotencyTransactionMode.Filter))
            .AddEndpointFilter<IdempotencyEndpointFilter>();
    }

    private static async Task<IResult> ListAsync(string schoolYear, MovementType direction,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> factory,
        IStudentTransferOperations transfers, CancellationToken ct)
    {
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, schoolYear, PageId(direction), ct).ConfigureAwait(false);
        return Results.Ok(await transfers.ListAsync(schoolYear, direction, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> LinkAsync(StudentTransferLinkRequest request,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> factory,
        IStudentTransferOperations transfers, CancellationToken ct)
    {
        await ServerPageAccessGuard.RequireAcademicPageAsync(accessor, request.SchoolYear, PageId(request.Direction), ct).ConfigureAwait(false);
        return Results.Ok(await transfers.LinkPendingAsync(request.SchoolYear, request.Direction, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> SaveDocumentsAsync(StudentTransferDocumentsRequest request,
        ServerRequestContextAccessor accessor, IDbContextFactory<Pencil2DbContext> factory,
        IStudentTransferOperations transfers, CancellationToken ct)
    {
        ServerRequestContext context = await ServerPageAccessGuard.RequireAcademicPageAsync(
            accessor,
            request.SchoolYear,
            PageId(request.Direction),
            ct).ConfigureAwait(false);
        await using Pencil2DbContext db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        bool exists = await db.Set<StudentTransfer>().AnyAsync(transfer => transfer.Id == request.TransferId
            && transfer.Direction == request.Direction && transfer.SchoolYear == context.SelectedSchoolYear
            && transfer.CycleCode == context.ActiveCycleCode, ct).ConfigureAwait(false);
        if (!exists)
        {
            throw new StudentValidationException("تعذر العثور على سجل التحويل في النطاق المحدد.");
        }

        await transfers.SaveDocumentsAsync(request.TransferId, request.SchoolYear, request.Direction, request.Documents, ct).ConfigureAwait(false);
        return Results.Ok(true);
    }

    private static string PageId(MovementType direction) => direction switch
    {
        MovementType.Arrival => "students-arrivals",
        MovementType.Departure => "students-departures",
        _ => throw new StudentValidationException("نوع التحويل غير صالح."),
    };
}
