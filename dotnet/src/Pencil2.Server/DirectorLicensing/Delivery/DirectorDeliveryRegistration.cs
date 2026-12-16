// Composition entry point for the delivery gateway. The parent host MUST
// call Register BEFORE the director-licensing modules:
//   DirectorDeliveryRegistration.Register(services, configuration);
//   ...then each module's Register(...) (Identity, Notifications, ...).
// Modules use TryAdd, so the implementations registered here win and are
// never replaced by the fail-closed defaults. When the gateway is not
// explicitly opted in (DirectorLicensing:Identity:Delivery=Gateway with an
// HTTPS DeliveryGatewayUrl and PENCIL2_DIRECTOR_DELIVERY_TOKEN set in the
// environment), Register adds nothing and the modules' fail-closed
// defaults apply unchanged -- the production default is OFF/unavailable.
//
// SMTP is the second opt-in mode (Delivery=Smtp): a valid SmtpHost/port/
// from address with PENCIL2_DIRECTOR_SMTP_USERNAME and
// PENCIL2_DIRECTOR_SMTP_PASSWORD set in the environment wires the SMTP
// deliveries in DirectorDeliverySmtp.cs (TLS always on). An incomplete
// SMTP configuration locks in the same fail-closed registrations as an
// incomplete gateway. Eligibility re-checks and the registry source
// provider are shared by both modes.
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Pre-module registration for the opt-in delivery modes (HTTPS gateway or SMTP).</summary>
internal static class DirectorDeliveryRegistration
{
    internal const string HttpClientName = "DirectorDeliveryGateway";

    /// <summary>
    /// Registers the configured delivery mode, if any.
    /// <paramref name="smtpClientFactory"/> is a test-only seam (loopback
    /// sink, TLS off): the production host calls this with two arguments
    /// and always gets the TLS-enforcing production factory. It is
    /// ignored unless the SMTP mode is selected.
    /// </summary>
    internal static void Register(
        IServiceCollection services, IConfiguration configuration, IDirectorSmtpClientFactory? smtpClientFactory = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        if (DirectorDeliveryGatewayOptions.IsGatewayMode(configuration))
        {
            RegisterGateway(services, configuration);
            return;
        }

        if (DirectorDeliverySmtpOptions.IsSmtpMode(configuration))
        {
            RegisterSmtp(services, configuration, smtpClientFactory);
        }

        // default off: modules register their fail-closed defaults
    }

    private static void RegisterGateway(IServiceCollection services, IConfiguration configuration)
    {
        DirectorDeliveryGatewayOptions options = DirectorDeliveryGatewayOptions.From(
            configuration, Environment.GetEnvironmentVariable(DirectorDeliveryGatewayOptions.TokenEnvironmentVariable));
        services.TryAddSingleton(options);

        if (!options.IsConfigured)
        {
            // Gateway requested but incomplete (URL/token/timeout): lock in
            // fail-closed behaviour explicitly instead of silently falling
            // back to anything that could pretend a message was sent.
            RegisterFailClosed(services);
            return;
        }

        // No redirects, ever; cookies off; our own linked timeout governs.
        services.AddHttpClient(HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
            });

        services.AddSingleton<IDirectorContactDelivery>(sp => new DirectorContactGatewayDelivery(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName),
            sp.GetRequiredService<DirectorDeliveryGatewayOptions>()));

        services.AddSingleton<IDirectorNotificationSender>(sp =>
        {
            DirectorDatabase? database = sp.GetService<DirectorDatabase>();
            var store = new DirectorDeliveryNpgsqlEligibilityStore(database?.Identity, database?.Owner);
            return new DirectorNotificationGatewaySender(
                sp.GetRequiredService<IHttpClientFactory>().CreateClient(HttpClientName),
                sp.GetRequiredService<DirectorDeliveryGatewayOptions>(),
                (recipientId, ct) => ResolveContactAsync(store, recipientId, ct));
        });

        RegisterEligibilityAndSourceProvider(services);
    }

    private static void RegisterSmtp(
        IServiceCollection services, IConfiguration configuration, IDirectorSmtpClientFactory? smtpClientFactory)
    {
        DirectorDeliverySmtpOptions options = DirectorDeliverySmtpOptions.From(
            configuration,
            Environment.GetEnvironmentVariable(DirectorDeliverySmtpOptions.UsernameEnvironmentVariable),
            Environment.GetEnvironmentVariable(DirectorDeliverySmtpOptions.PasswordEnvironmentVariable));
        services.TryAddSingleton(options);

        if (!options.IsConfigured)
        {
            // SMTP requested but incomplete (host/port/from, environment
            // credentials, TLS disabled, timeout): fail closed exactly
            // like an incomplete gateway -- never fall back to plaintext
            // or to anything that could pretend a message was sent.
            RegisterFailClosed(services);
            return;
        }

        services.TryAddSingleton<IDirectorSmtpClientFactory>(smtpClientFactory ?? new DirectorSmtpClientFactory());

        services.AddSingleton<IDirectorContactDelivery>(sp => new DirectorContactSmtpDelivery(
            sp.GetRequiredService<IDirectorSmtpClientFactory>(),
            sp.GetRequiredService<DirectorDeliverySmtpOptions>()));

        services.AddSingleton<IDirectorNotificationSender>(sp =>
        {
            DirectorDatabase? database = sp.GetService<DirectorDatabase>();
            var store = new DirectorDeliveryNpgsqlEligibilityStore(database?.Identity, database?.Owner);
            return new DirectorNotificationSmtpSender(
                sp.GetRequiredService<IDirectorSmtpClientFactory>(),
                sp.GetRequiredService<DirectorDeliverySmtpOptions>(),
                (recipientId, ct) => ResolveContactAsync(store, recipientId, ct));
        });

        RegisterEligibilityAndSourceProvider(services);
    }

    private static void RegisterFailClosed(IServiceCollection services)
    {
        services.AddSingleton<IDirectorContactDelivery, DirectorIdentityFailClosedDelivery>();
        services.AddSingleton<IDirectorNotificationSender, DirectorNotificationFailClosedSender>();
        services.AddSingleton<IDirectorNotificationEligibility, DirectorDeliveryFailClosedEligibility>();
        services.AddSingleton<IDirectorNotificationSourceProvider, DirectorDeliveryUnavailableSourceProvider>();
    }

    /// <summary>Shared by both delivery modes: authoritative eligibility + registry source provider.</summary>
    private static void RegisterEligibilityAndSourceProvider(IServiceCollection services)
    {
        services.AddSingleton<IDirectorNotificationEligibility>(sp =>
        {
            DirectorDatabase? database = sp.GetService<DirectorDatabase>();
            return new DirectorDeliveryEligibility(
                new DirectorDeliveryNpgsqlEligibilityStore(database?.Identity, database?.Owner),
                sp.GetService<TimeProvider>());
        });

        services.AddSingleton<IDirectorNotificationSourceProvider>(sp =>
        {
            DirectorDatabase? database = sp.GetService<DirectorDatabase>();
            if (database is null)
            {
                // No registry data source composed: plan nothing (fail closed).
                return new DirectorDeliveryUnavailableSourceProvider();
            }

            var resolver = new DirectorDeliveryArchiveRecipientResolver(
                database.Identity, database.Owner, sp.GetService<TimeProvider>());
            return new DirectorNotificationRegistrySourceProvider(
                database.Identity, resolver.ResolveAllAsync, database.Owner);
        });
    }

    private static async Task<string?> ResolveContactAsync(
        DirectorDeliveryNpgsqlEligibilityStore store, Guid recipientId, CancellationToken ct)
    {
        string? directorContact = await store.LoadDirectorContactAsync(recipientId, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(directorContact))
        {
            return directorContact;
        }

        return await store.LoadOwnerContactAsync(recipientId, ct).ConfigureAwait(false);
    }
}

/// <summary>Source provider used until a registry data source exists: plans nothing, touches nothing.</summary>
internal sealed class DirectorDeliveryUnavailableSourceProvider : IDirectorNotificationSourceProvider
{
    public Task<IReadOnlyList<DirectorNotificationSource>> LoadAsync(DateTimeOffset nowUtc, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<DirectorNotificationSource>>([]);
    }
}
