using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Teachers;
using Pencil2.Server.Endpoints;

namespace Pencil2.Server.ImportCenter;

/// <summary>Registers server-side Import Center services and endpoint dependencies.</summary>
public static class ImportCenterServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="ServerImportCenterService"/> and any missing application services it depends on
    /// (<see cref="ImportStageStore"/>, <see cref="GradeService"/>, <see cref="AffiliationService"/>,
    /// <see cref="IGradeImportUndo"/>, and <see cref="ImportBatchHistoryService"/>).
    /// </summary>
    public static IServiceCollection AddImportCenterServerServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ImportStageStore>();
        services.TryAddTransient<GradeService>();
        services.TryAddTransient<AffiliationService>();
        services.TryAddTransient<GradeImportUndoService>();
        services.TryAddTransient<IGradeImportUndo>(static sp => sp.GetRequiredService<GradeImportUndoService>());
        services.TryAddTransient<ImportBatchHistoryService>();
        services.TryAddTransient<ServerImportCenterService>();

        return services;
    }

    /// <summary>Maps Import Center endpoints under <c>/api/v1/imports</c>.</summary>
    public static RouteGroupBuilder MapImportCenterServerEndpoints(this IEndpointRouteBuilder app) =>
        app.MapImportCenterEndpoints();
}
