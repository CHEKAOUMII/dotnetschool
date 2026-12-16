using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Stage 16 beneficiaries dashboard module (P16, V20). Maps the
/// owner-authenticated absolute contract paths only; the parent host owns
/// the owner session filter, the version gate and the serving of the
/// embedded Web pages at <c>/platform/beneficiaries*</c>. Reads always run
/// on the reports connection (<see cref="DirectorDatabase.Reports"/>).
/// The summary route returns aggregates only. The list and details routes
/// are owner-only by parent metadata: a read-only delegated operator must
/// never be routed to them, because this module receives only the verified
/// actor id from the parent filter and cannot tell the two roles apart.
/// </summary>
internal sealed class BeneficiariesDirectorModule : IDirectorModule
{
    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<BeneficiariesQueryService>(provider =>
        {
            DirectorDatabase database = provider.GetRequiredService<DirectorDatabase>();
            TimeProvider clock = provider.GetService<TimeProvider>() ?? TimeProvider.System;
            return new BeneficiariesQueryService(database.Reports, clock);
        });
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        routes.MapGet("/api/v1/platform/beneficiaries/summary", async (
            HttpContext http, CancellationToken ct) =>
        {
            if (!HasVerifiedActor(http))
            {
                return Results.Unauthorized();
            }

            BeneficiariesQueryService service = http.RequestServices.GetRequiredService<BeneficiariesQueryService>();
            try
            {
                BeneficiariesFilter filter = ParseFilter(http);
                BeneficiariesSummaryResponse summary = await service.SummaryAsync(filter, ct).ConfigureAwait(false);
                return Results.Ok(summary);
            }
            catch (BeneficiariesFilterException ex)
            {
                return Results.Json(
                    new BeneficiariesErrorResponse(ex.Field, ex.Message), statusCode: StatusCodes.Status422UnprocessableEntity);
            }
        });

        routes.MapGet("/api/v1/platform/beneficiaries", async (
            HttpContext http, CancellationToken ct) =>
        {
            if (!HasVerifiedActor(http))
            {
                return Results.Unauthorized();
            }

            BeneficiariesQueryService service = http.RequestServices.GetRequiredService<BeneficiariesQueryService>();
            try
            {
                BeneficiariesFilter filter = ParseFilter(http);
                BeneficiariesListResponse list = await service.ListAsync(filter, ct).ConfigureAwait(false);
                return Results.Ok(list);
            }
            catch (BeneficiariesFilterException ex)
            {
                return Results.Json(
                    new BeneficiariesErrorResponse(ex.Field, ex.Message), statusCode: StatusCodes.Status422UnprocessableEntity);
            }
        });

        routes.MapGet("/api/v1/platform/beneficiaries/{tenantId:guid}", async (
            Guid tenantId, HttpContext http, CancellationToken ct) =>
        {
            if (!HasVerifiedActor(http))
            {
                return Results.Unauthorized();
            }

            BeneficiariesQueryService service = http.RequestServices.GetRequiredService<BeneficiariesQueryService>();
            BeneficiaryDetailResponse? detail = await service.GetAsync(tenantId, ct).ConfigureAwait(false);
            return detail is null ? Results.NotFound() : Results.Ok(detail);
        });
    }

    private static bool HasVerifiedActor(HttpContext http)
    {
        try
        {
            _ = DirectorActor.Id(http);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static BeneficiariesFilter ParseFilter(HttpContext http)
    {
        IQueryCollection query = http.Request.Query;
        string? Value(string name) => query.TryGetValue(name, out StringValues values) ? values.FirstOrDefault() : null;

        return BeneficiariesFilter.Parse(
            Value("q"),
            Value("academy"),
            Value("directorate"),
            Value("commune"),
            Value("cycle"),
            Value("activity"),
            Value("archiveStatus"),
            Value("licenseKind"),
            Value("page"),
            Value("pageSize"));
    }
}
