// D-RF1: "never advertise what you can't do". A page whose required port is
// still an UnavailablePort is hidden from the sidebar and refused by navigation.
using Microsoft.Extensions.DependencyInjection;

namespace Pencil2.App.Services;

/// <summary>Answers whether a module port has a real adapter in this composition.</summary>
public interface IModuleAvailability
{
    bool IsAvailable(Type port);

    bool IsPageAvailable(string pageId) => true;
}

/// <summary>Resolves the port from DI and treats a missing or proxy service as unavailable.</summary>
public sealed class ModuleAvailability(IServiceProvider services) : IModuleAvailability
{
    public bool IsAvailable(Type port)
    {
        ArgumentNullException.ThrowIfNull(port);
        object? service = services.GetService(port);
        return service is not null and not UnavailablePort;
    }
}
