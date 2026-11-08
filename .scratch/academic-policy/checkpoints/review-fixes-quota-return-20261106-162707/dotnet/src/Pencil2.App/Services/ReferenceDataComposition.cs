// Task 6/7 composition: reference-data service + its edit-role gate. Kept in its
// own file so the composition root only needs one AddReferenceDataServices() call.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;
using Pencil2.App.StageRules;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;

namespace Pencil2.App.Services;

public static class ReferenceDataComposition
{
    /// <summary>Registers the reference-data reads/writes and the write-role gate.</summary>
    public static IServiceCollection AddReferenceDataServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IRuleEditAuthorizer, SessionRuleEditAuthorizer>();
        services.AddSingleton<EfReferenceDataService>(sp => new EfReferenceDataService(
            sp.GetRequiredService<IDbContextFactory<Pencil2DbContext>>(),
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<ICurrentUser>(),
            sp.GetRequiredService<AmbientDbScope>(),
            sp.GetRequiredService<IAcademicWriteGuard>()));
        services.AddSingleton<IReferenceDataService>(sp => sp.GetRequiredService<EfReferenceDataService>());
        services.AddSingleton<IRuleCorrectionService>(sp => sp.GetRequiredService<EfReferenceDataService>());
        services.AddSingleton<IRulePackageService>(sp => new EfRulePackageService(
            sp.GetRequiredService<IDbContextFactory<Pencil2DbContext>>(),
            sp.GetRequiredService<ICorrectionSession>(),
            sp.GetRequiredService<IAcademicWriteGuard>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddTransient(sp => new HistoricalRuleEditor(
            sp.GetRequiredService<CorrectionExecution>(),
            sp.GetRequiredService<IStageRuleSetStore>(),
            sp.GetRequiredService<IRuleCorrectionService>(),
            sp.GetRequiredService<IMessageService>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton<IRulePackageFiles, RulePackageFiles>();
        services.AddTransient(sp => new RulePackagePanelViewModel(
            sp.GetRequiredService<IRulePackageService>(),
            sp.GetRequiredService<IRulePackageFiles>(),
            sp.GetRequiredService<IMessageService>(),
            sp.GetRequiredService<CorrectionExecution>(),
            sp.GetRequiredService<AppSession>(),
            sp.GetRequiredService<IRuleEditAuthorizer>(),
            sp.GetRequiredService<Pencil2.App.Common.Mvvm.ICommandErrorSink>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        return services;
    }
}

/// <summary>
/// Reference-data writes are limited to admin, principal and developer (Task 7/12).
/// The single rule lives in <see cref="AccessPolicy"/>; before login nobody may write.
/// </summary>
public sealed class SessionRuleEditAuthorizer : IRuleEditAuthorizer
{
    private readonly IActorProvider _actor;

    public SessionRuleEditAuthorizer(IActorProvider actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        _actor = actor;
    }

    public bool CanEditRules
    {
        get
        {
            try
            {
                return AccessPolicy.IsAllowed(_actor.Current, Capability.RuleEdit);
            }
            catch (AuthorizationException)
            {
                // Pre-login the page stays read-only instead of crashing on a getter.
                return false;
            }
        }
    }
}
