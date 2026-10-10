// Creates page view-models from the container. Some module VMs take the active
// cycle as a plain `string cycleCode` constructor argument (not a service); the
// factory supplies it from the session and passes it only where it is declared.
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;

namespace Pencil2.App.Navigation;

public static class PageViewModelFactory
{
    public static object Create(IServiceProvider services, Type viewModelType)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(viewModelType);

        if (RequiresCycleCode(viewModelType))
        {
            string cycle = services.GetRequiredService<AppSession>().ActiveCycle ?? string.Empty;
            return ActivatorUtilities.CreateInstance(services, viewModelType, cycle);
        }

        return ActivatorUtilities.CreateInstance(services, viewModelType);
    }

    public static bool RequiresCycleCode(Type viewModelType) =>
        viewModelType.GetConstructors().Any(c => c.GetParameters()
            .Any(p => p.ParameterType == typeof(string) && p.Name == "cycleCode"));
}
