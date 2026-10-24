// Task 6/7 composition: reference-data service + its edit-role gate. Kept in its
// own file so the composition root only needs one AddReferenceDataServices() call.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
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
        services.AddSingleton<IReferenceDataService>(sp => new EfReferenceDataService(
            sp.GetRequiredService<IDbContextFactory<Pencil2DbContext>>(),
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<ICurrentUser>(),
            sp.GetRequiredService<AmbientDbScope>()));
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
            catch (UnauthorizedAccessException)
            {
                // Pre-login the page stays read-only instead of crashing on a getter.
                return false;
            }
        }
    }
}
