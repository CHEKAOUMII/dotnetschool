using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Endpoints;

/// <summary>
/// Liveness and readiness endpoints for container orchestration and load-balancer probes.
/// </summary>
public static class HealthEndpoints
{
    /// <summary>Maps <c>/healthz</c> and <c>/readyz</c> health check endpoints.</summary>
    public static RouteGroupBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RouteGroupBuilder group = app.MapGroup(string.Empty);
        group.MapGet("/healthz", GetLivenessAsync);
        group.MapGet("/readyz", GetReadinessAsync);
        return group;
    }

    private static async Task<IResult> GetLivenessAsync(
        HttpContext httpContext,
        TimeProvider clock,
        IConfigVersionService configVersion,
        CancellationToken ct)
    {
        string providerName = await ResolveProviderNameAsync(httpContext.RequestServices, ct)
            .ConfigureAwait(false);

        HealthStatusResponse response = new(
            "ok",
            providerName,
            clock.GetUtcNow(),
            configVersion.CurrentVersion);

        return Results.Ok(response);
    }

    private static async Task<IResult> GetReadinessAsync(
        HttpContext httpContext,
        IDbContextFactory<Pencil2DbContext> dbFactory,
        TimeProvider clock,
        IConfigVersionService configVersion,
        CancellationToken ct)
    {
        bool canConnect = false;
        string providerName = ResolveFallbackProviderName(httpContext.RequestServices);

        try
        {
            await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct)
                .ConfigureAwait(false);
            providerName = ResolveProviderName(db);
            canConnect = await db.Database.CanConnectAsync(ct).ConfigureAwait(false);
            if (canConnect)
            {
                // Verify core schema is actually migrated/present (not an empty database).
                _ = await db.SchoolYears.AsNoTracking().AnyAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (DbException)
        {
            canConnect = false;
        }
        catch (InvalidOperationException)
        {
            canConnect = false;
        }

        HealthStatusResponse response = new(
            canConnect ? "ok" : "unavailable",
            providerName,
            clock.GetUtcNow(),
            configVersion.CurrentVersion);

        return canConnect
            ? Results.Ok(response)
            : Results.Json(response, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<string> ResolveProviderNameAsync(
        IServiceProvider services,
        CancellationToken ct)
    {
        IDbContextFactory<Pencil2DbContext>? dbFactory =
            services.GetService<IDbContextFactory<Pencil2DbContext>>();
        if (dbFactory is not null)
        {
            try
            {
                await using Pencil2DbContext db = await dbFactory.CreateDbContextAsync(ct)
                    .ConfigureAwait(false);
                return ResolveProviderName(db);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (InvalidOperationException)
            {
                // Fall back to configured options when the DbContext cannot be constructed.
            }
        }

        return ResolveFallbackProviderName(services);
    }

    private static string ResolveProviderName(Pencil2DbContext db)
    {
        if (db.Database.IsNpgsql())
        {
            return nameof(DatabaseProvider.PostgreSql);
        }

        if (db.Database.IsSqlite())
        {
            return nameof(DatabaseProvider.Sqlite);
        }

        return db.Database.ProviderName ?? "Unknown";
    }

    private static string ResolveFallbackProviderName(IServiceProvider services)
    {
        IOptions<StructuredDatabaseOptions>? structured =
            services.GetService<IOptions<StructuredDatabaseOptions>>();
        if (structured is not null)
        {
            return structured.Value.Provider.ToString();
        }

        IOptions<DatabaseOptions>? dbOptions =
            services.GetService<IOptions<DatabaseOptions>>();
        if (dbOptions is not null)
        {
            return dbOptions.Value.Provider.ToString();
        }

        return "Unknown";
    }
}
