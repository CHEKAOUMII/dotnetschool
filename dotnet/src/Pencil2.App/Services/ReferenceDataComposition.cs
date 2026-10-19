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
            sp.GetRequiredService<IRuleEditAuthorizer>(),
            sp.GetRequiredService<ICurrentUser>()));
        return services;
    }
}

/// <summary>
/// Reference-data writes are limited to admin, principal and developer (Task 7).
/// The role is read from the in-memory session; before login nobody may write.
/// </summary>
public sealed class SessionRuleEditAuthorizer : IRuleEditAuthorizer
{
    private static readonly string[] EditorRoles = [Roles.Admin, Roles.Principal, Roles.Developer];

    private readonly SessionContext _session;

    public SessionRuleEditAuthorizer(SessionContext session)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
    }

    public bool CanEditRules
    {
        get
        {
            string role = Roles.ResolveRole(_session.Current?.Role);
            return EditorRoles.Contains(role, StringComparer.Ordinal);
        }
    }
}
