using Pencil2.App.Navigation;
using Pencil2.App.Services;

namespace Pencil2.App.Tests.TestSupport;

/// <summary>Test double for <see cref="IModuleAvailability"/>.</summary>
public sealed class FakeModuleAvailability(params Type[] unavailable) : IModuleAvailability
{
    private readonly HashSet<Type> _unavailable = [.. unavailable];

    public static FakeModuleAvailability AllAvailable() => new();

    /// <summary>Every port named by a shipped page, mirroring today's AppComposition.</summary>
    public static FakeModuleAvailability UnavailablePagePorts() =>
        new([.. PageRegistrations.All.SelectMany(entry => entry.RequiredPorts)]);

    public bool IsAvailable(Type port) => !_unavailable.Contains(port);
}
