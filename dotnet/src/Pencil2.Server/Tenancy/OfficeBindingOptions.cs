using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Server.Persistence;
using Pencil2.Server.Security;

namespace Pencil2.Server.Tenancy;

/// <summary>
/// Server policy options for office device bindings in multi-school mode.
/// <see cref="RequireOfficeBinding"/> defaults to <c>false</c> so single-school
/// mode and existing multi-school tests remain unaffected until explicitly enabled.
/// Regardless of <see cref="RequireOfficeBinding"/>, any presented
/// <c>X-Office-Binding</c> header and any session pinned to a binding are
/// always strictly validated.
/// </summary>
public sealed class OfficeBindingOptions
{
    public const string SectionName = "OfficeBindings";
    public const string TenancyRequireKey = "Tenancy:RequireOfficeBinding";

    /// <summary>
    /// When <c>true</c>, school routes and credential routes require a valid active
    /// <c>X-Office-Binding</c> (or an already-pinned active binding on an existing
    /// session). Default <c>false</c>.
    /// </summary>
    public bool RequireOfficeBinding { get; set; }

    /// <summary>Default lifetime in hours for one-time office enrollment tokens.</summary>
    public int DefaultEnrollmentLifetimeHours { get; set; } = 24;

    /// <summary>Maximum active office bindings permitted per school.</summary>
    public int MaxActiveBindingsPerSchool { get; set; } = 200;

    internal int EffectiveEnrollmentLifetimeHours(int? requestedHours)
    {
        int fallback = Math.Clamp(DefaultEnrollmentLifetimeHours, 1, 168);
        return requestedHours is { } hours
            ? Math.Clamp(hours, 1, 168)
            : fallback;
    }

    internal int EffectiveMaxActiveBindingsPerSchool =>
        Math.Clamp(MaxActiveBindingsPerSchool, 1, 2000);
}

internal static class OfficeBindingServiceCollectionExtensions
{
    internal static IServiceCollection AddOfficeBindingServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<OfficeBindingOptions>()
            .Configure<IConfiguration>((options, configuration) =>
            {
                configuration.GetSection(OfficeBindingOptions.SectionName).Bind(options);
                if (configuration.GetValue<bool?>(OfficeBindingOptions.TenancyRequireKey) is { } require)
                {
                    options.RequireOfficeBinding = require;
                }
            });

        services.TryAddSingleton<OfficeBindingStore>();

        // Decorate IOpaqueSessionStore if a store (e.g. DbOpaqueSessionStore) is
        // already registered by TenantHosting, so every HTTP and SignalR session
        // validation automatically checks office-binding status and pinning.
        ServiceDescriptor? existingSessionDescriptor = services.LastOrDefault(
            static d => d.ServiceType == typeof(IOpaqueSessionStore));
        if (existingSessionDescriptor is not null
            && existingSessionDescriptor.ImplementationType != typeof(OfficeBoundOpaqueSessionStore))
        {
            services.Replace(ServiceDescriptor.Describe(
                typeof(IOpaqueSessionStore),
                sp =>
                {
                    IOpaqueSessionStore inner = ResolveInnerSessionStore(sp, existingSessionDescriptor);
                    return new OfficeBoundOpaqueSessionStore(
                        inner,
                        sp.GetRequiredService<OfficeBindingStore>(),
                        sp.GetService<Infrastructure.Data.TenantOperationScope>(),
                        sp.GetService<IOptions<OfficeBindingOptions>>());
                },
                existingSessionDescriptor.Lifetime));
        }

        return services;
    }

    private static IOpaqueSessionStore ResolveInnerSessionStore(
        IServiceProvider sp, ServiceDescriptor descriptor)
    {
        if (descriptor.ImplementationInstance is IOpaqueSessionStore instance)
        {
            return instance;
        }

        if (descriptor.ImplementationFactory is not null)
        {
            return (IOpaqueSessionStore)descriptor.ImplementationFactory(sp);
        }

        if (descriptor.ImplementationType is not null)
        {
            return (IOpaqueSessionStore)ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType);
        }

        return sp.GetRequiredService<DbOpaqueSessionStore>();
    }
}
