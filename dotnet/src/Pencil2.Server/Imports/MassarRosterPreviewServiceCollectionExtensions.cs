using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Pencil2.Server.Tenancy.Resources;

namespace Pencil2.Server.ImportCenter;

/// <summary>Registers the Massar roster staged import preview without a commit path.</summary>
public static class MassarRosterPreviewServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="MassarRosterStagedPreviewService"/> and, when absent, the shared
    /// <see cref="ImportStageStore"/>. Readers are the existing Massar roster file readers only.
    /// </summary>
    public static IServiceCollection AddMassarRosterStagedPreview(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ImportStageStore>();
        services.AddSingleton(static serviceProvider =>
        {
            IActorProvider actor = serviceProvider.GetRequiredService<IActorProvider>();
            ImportStageStore stageStore = serviceProvider.GetRequiredService<ImportStageStore>();
            ImportPipeline pipeline = new(
                readers:
                [
                    new XlsxReader(),
                    new XlsReader(),
                    new CsvReader(),
                ],
                validators: [new StudentsValidator(serviceProvider.GetRequiredService<IStudentRepository>())],
                committers: [],
                actor: actor,
                guard: serviceProvider.GetRequiredService<IAcademicWriteGuard>(),
                stages: stageStore,
                clock: serviceProvider.GetService<TimeProvider>());
            return new MassarRosterStagedPreviewService(
                serviceProvider.GetRequiredService<IServerStagedUploadStore>(),
                pipeline,
                actor,
                tenantFiles: serviceProvider.GetService<TenantFileLayout>(),
                tenantScope: serviceProvider.GetService<TenantOperationScope>(),
                schoolIdentityStore: serviceProvider.GetService<ISchoolIdentityStore>(),
                stageStore: stageStore,
                tenantDestinationGuard: serviceProvider.GetService<TenantImportDestinationGuard>());
        });

        return services;
    }
}
