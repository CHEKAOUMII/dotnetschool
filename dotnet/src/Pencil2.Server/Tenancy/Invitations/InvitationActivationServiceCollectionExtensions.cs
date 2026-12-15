using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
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
            // Wave-11 fail-closed (agent-2 G-11-2-04): without a composed
            // credential resolver the limited resolver cannot verify any
            // school destination. Resolve "nowhere" instead of throwing on
            // first use (which surfaced as HTTP 500); consumers already map
            // a null destination to 503.
            sp.GetService<ITenantCredentialResolver>() is { } credentials
                ? new LimitedInvitationDestinationResolver(
                    sp.GetRequiredService<NpgsqlDataSource>(),
                    credentials,
                    schoolDatabaseVerifiedEmptyProvider)
                : new FailingInvitationDestinationResolver());
        services.AddSingleton<IInvitationActivationPort>(sp =>
            // Same gate for the activation port: absent resolver => the
            // unavailable port (endpoints map it to documented 503), never a
            // DI construction failure leaking as 500.
            sp.GetService<ITenantCredentialResolver>() is null
                ? new UnavailableInvitationActivationPort()
                : (IInvitationActivationPort)new InvitationActivationPortAdapter(
                    sp.GetRequiredService<IInvitationTenantDestinationResolver>(),
                    sp.GetRequiredService<NpgsqlDataSource>(),
                    sp.GetRequiredService<IPasswordHasher>(),
                    sp.GetRequiredService<TimeProvider>(),
                    actor,
                    reason));
        return services;
    }

    /// <summary>
    /// Registers the live invitation port wired with a host-scoped
    /// <see cref="InvitationEmptinessProofAuthority"/> and
    /// <see cref="LiveSchoolDatabaseEmptinessProofProvider"/>. Used by the
    /// production multi-school host when <c>Invitations:Enabled</c> is
    /// explicitly true so first-director creation verifies emptiness inside
    /// the transaction with a tenant-bound cryptographic proof and refuses
    /// any non-empty or unattested destination.
    /// </summary>
    public static IServiceCollection AddLiveInvitationActivationPortWithVerifiedEmptiness(
        this IServiceCollection services,
        string registryActivationConnectionString,
        string? actor = null,
        string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(registryActivationConnectionString);

        services.TryAddSingleton<IPasswordHasher, PasswordHasher>();
        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);
        services.TryAddSingleton(sp => new InvitationEmptinessProofAuthority(
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddSingleton<ISchoolDatabaseEmptinessProofProvider>(sp =>
            new LiveSchoolDatabaseEmptinessProofProvider(
                sp.GetRequiredService<InvitationEmptinessProofAuthority>(),
                sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton(sp => NpgsqlDataSource.Create(registryActivationConnectionString));
        services.AddSingleton<IInvitationTenantDestinationResolver>(sp =>
            sp.GetService<ITenantCredentialResolver>() is { } credentials
                ? new LimitedInvitationDestinationResolver(
                    sp.GetRequiredService<NpgsqlDataSource>(),
                    credentials,
                    sp.GetRequiredService<ISchoolDatabaseEmptinessProofProvider>())
                : new FailingInvitationDestinationResolver());
        services.AddSingleton<IInvitationActivationPort>(sp =>
            sp.GetService<ITenantCredentialResolver>() is null
                ? new UnavailableInvitationActivationPort()
                : (IInvitationActivationPort)new InvitationActivationPortAdapter(
                    sp.GetRequiredService<IInvitationTenantDestinationResolver>(),
                    sp.GetRequiredService<NpgsqlDataSource>(),
                    sp.GetRequiredService<IPasswordHasher>(),
                    sp.GetRequiredService<TimeProvider>(),
                    actor,
                    reason,
                    sp.GetRequiredService<InvitationEmptinessProofAuthority>()));
        return services;
    }
}

/// <summary>Fail-closed marker: invitation activation was composed without a
/// tenant credential resolver, so no school destination can be proven.</summary>
internal sealed class InvitationActivationUnavailableException : InvalidOperationException
{
    public InvitationActivationUnavailableException()
        : base("Invitation activation is not composed (no tenant credential resolver).")
    {
    }
}

/// <summary>Destination resolver that proves nothing; callers fail closed.</summary>
internal sealed class FailingInvitationDestinationResolver : IInvitationTenantDestinationResolver
{
    public Task<InvitationTenantDestination?> ResolveAsync(
        string normalizedLoginCode, CancellationToken ct) =>
        Task.FromResult<InvitationTenantDestination?>(null);
}

/// <summary>Port placeholder used when no credential resolver is composed;
/// the HTTP endpoints translate the marker exception to 503.</summary>
internal sealed class UnavailableInvitationActivationPort : IInvitationActivationPort
{
    public Task<InvitationPreviewResponse?> PreviewAsync(
        string normalizedLoginCode, string invitationToken, CancellationToken ct) =>
        Task.FromException<InvitationPreviewResponse?>(new InvitationActivationUnavailableException());

    public Task<InvitationActivationResponse?> ActivateAsync(
        string normalizedLoginCode, InvitationActivationRequest request, CancellationToken ct) =>
        Task.FromException<InvitationActivationResponse?>(new InvitationActivationUnavailableException());
}
