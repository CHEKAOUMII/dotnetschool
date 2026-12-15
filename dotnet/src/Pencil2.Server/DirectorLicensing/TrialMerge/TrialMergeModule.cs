using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>
/// Stage 12B endpoints. The parent host session filter supplies the
/// verified director id; request JSON never carries identity. Without a
/// parent-registered <see cref="ITrialDatasetLocationResolver"/> the
/// service fails closed with 503 before any dataset is touched.
/// </summary>
internal sealed class TrialMergeModule : IDirectorModule
{
    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        _ = configuration;
        services.AddSingleton<ITrialMergeStore>(
            provider => new NpgsqlTrialMergeStore(provider.GetRequiredService<DirectorDatabase>()));
        services.AddSingleton<ITrialDatasetAdapter, NpgsqlTrialDatasetAdapter>();
        services.AddSingleton<TrialMergeService>(provider => new TrialMergeService(
            provider.GetRequiredService<ITrialMergeStore>(),
            provider.GetRequiredService<ITrialDatasetAdapter>(),
            provider.GetService<ITrialDatasetLocationResolver>(),
            provider.GetService<TimeProvider>() ?? TimeProvider.System));
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/v1/director/trial-workspace", WorkspaceAsync);
        routes.MapPost(
            "/api/v1/director/trial-workspaces/{workspaceId:guid}/merge-preview",
            PreviewAsync);
        routes.MapPost(
            "/api/v1/director/trial-workspaces/{workspaceId:guid}/merge-commit",
            CommitAsync);
    }

    private static async Task<IResult> WorkspaceAsync(HttpContext http, CancellationToken ct)
    {
        var database = http.RequestServices.GetRequiredService<DirectorDatabase>();
        await using var command = database.Identity.CreateCommand("""
            SELECT t.workspace_id,t.tenant_id,t.status,t.revision
            FROM director.trials t JOIN director.trial_workspaces w
                ON w.workspace_id=t.workspace_id AND w.director_id=t.director_id AND w.tenant_id=t.tenant_id
            WHERE t.director_id=@actor AND w.status='Allocated' AND t.workspace_id<>t.tenant_id
            """);
        command.Parameters.AddWithValue("actor", DirectorActor.Id(http));
        await using var row = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await row.ReadAsync(ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        return Results.Ok(new
        {
            workspaceId = row.GetGuid(0), tenantId = row.GetGuid(1),
            status = row.GetString(2), revision = row.GetInt64(3),
        });
    }

    private static async Task<IResult> PreviewAsync(
        HttpContext http, Guid workspaceId, CancellationToken ct)
    {
        TrialMergePreviewRequest request;
        if (http.Request.ContentLength == 0)
        {
            request = new TrialMergePreviewRequest(null);
        }
        else
        {
            TrialMergePreviewRequest? body = await ReadBodyAsync<TrialMergePreviewRequest>(http, ct)
                .ConfigureAwait(false);
            if (body is null)
            {
                return Error(TrialMergeCodes.InvalidRequest, 422);
            }

            request = body;
        }

        try
        {
            Guid directorId = DirectorActor.Id(http);
            TrialMergeService service = http.RequestServices.GetRequiredService<TrialMergeService>();
            TrialMergePreviewResponse response = await service
                .PreviewAsync(directorId, workspaceId, request, ct)
                .ConfigureAwait(false);
            return Results.Json(response);
        }
        catch (TrialMergeException ex)
        {
            return Error(ex.Code, ex.HttpStatus);
        }
    }

    private static async Task<IResult> CommitAsync(
        HttpContext http, Guid workspaceId, CancellationToken ct)
    {
        TrialMergeCommitRequest? request =
            await ReadBodyAsync<TrialMergeCommitRequest>(http, ct).ConfigureAwait(false);
        if (request is null)
        {
            return Error(TrialMergeCodes.InvalidRequest, 422);
        }

        try
        {
            Guid directorId = DirectorActor.Id(http);
            TrialMergeService service = http.RequestServices.GetRequiredService<TrialMergeService>();
            TrialMergeCommitResponse response = await service
                .CommitAsync(directorId, workspaceId, request, ct)
                .ConfigureAwait(false);
            return Results.Json(response);
        }
        catch (TrialMergeException ex)
        {
            return Error(ex.Code, ex.HttpStatus);
        }
    }

    private static async Task<T?> ReadBodyAsync<T>(HttpContext http, CancellationToken ct)
        where T : class
    {
        try
        {
            return await http.Request.ReadFromJsonAsync<T>(ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (BadHttpRequestException)
        {
            return null;
        }
    }

    private static IResult Error(string code, int httpStatus) =>
        Results.Json(new TrialMergeErrorResponse(code), statusCode: httpStatus);
}
