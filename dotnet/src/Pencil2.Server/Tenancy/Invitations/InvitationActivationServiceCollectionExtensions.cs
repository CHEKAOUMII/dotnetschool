using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Infrastructure.Auth;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tenancy.Invitations;

/// <summary>
/// Wave-8 composition helper for the live invitation port. Registers the
/// limited destination resolver and <see cref="InvitationActivationPortAdapter"/>
/// against a registry data source owned by this helper (the coordinator
/// supplies the least-privilege activation-role connection string; see the
/// wave-8 agent-3 report for the exact grants and the <c>Program.cs</c>
/// patch). Registration alone changes nothing: the HTTP routes exist only
/// when <c>Invitations:Enabled</c> is explicitly <c>true</c> (default
/// <c>false</c>), and the endpoints still fail safe with 503 when no port
/// is registered.
/// </summary>
public static class InvitationActivationServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IInvitationTenantDestinationResolver"/> and
    /// <see cref="IInvitationActivationPort"/> as singletons backed by one
    /// registry data source created from
    /// <paramref name="registryActivationConnectionString"/> (activation
    /// role: routing read + invitation reserve/consume + audit append).
    /// Requires an <see cref="ITenantCredentialResolver"/> in the host
    /// composition (the trusted credential path) and registers a
    /// <see cref="PasswordHasher"/> when the host has not supplied one.
    /// <paramref name="schoolDatabaseVerifiedEmptyProvider"/> is the
    /// operator attestation hook; when omitted it fails safe to
    /// <c>false</c> (only same-operation resume can succeed).
    /// </summary>
    public static IServiceCollection AddLiveInvitationActivationPort(
        this IServiceCollection services,
        string registryActivationConnectionString,
        Func<Guid, CancellationToken, Task<bool>>? schoolDatabaseVerifiedEmptyProvider = null,
        string? actor = null,
        string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(registryActivationConnectionString);

        services.TryAddSingleton<IPasswordHasher, PasswordHasher>();
        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);
        services.AddSingleton(sp => NpgsqlDataSource.Create(registryActivationConnectionString));
        services.AddSingleton<IInvitationTenantDestinationResolver>(sp =>
            new LimitedInvitationDestinationResolver(
                sp.GetRequiredService<NpgsqlDataSource>(),
                sp.GetRequiredService<ITenantCredentialResolver>(),
                schoolDatabaseVerifiedEmptyProvider));
        services.AddSingleton<IInvitationActivationPort>(sp =>
            new InvitationActivationPortAdapter(
                sp.GetRequiredService<IInvitationTenantDestinationResolver>(),
                sp.GetRequiredService<NpgsqlDataSource>(),
                sp.GetRequiredService<IPasswordHasher>(),
                sp.GetRequiredService<TimeProvider>(),
                actor,
                reason));
        return services;
    }
}
