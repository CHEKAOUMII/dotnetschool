// Creates page view-models from the container. Some module VMs take the active
// cycle as a plain `string cycleCode` constructor argument (not a service); the
// factory supplies it from the session and passes it only where it is declared.
// [CycleCode] marks the parameter so renaming it cannot silently disable injection.
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;

namespace Pencil2.App.Navigation;

[AttributeUsage(AttributeTargets.Parameter)]
public sealed class CycleCodeAttribute : Attribute;

public static class PageViewModelFactory
{
    public static object Create(IServiceProvider services, Type viewModelType)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(viewModelType);

        if (services is IKeyedServiceProvider keyed
            && keyed.GetKeyedService(typeof(Func<object>), viewModelType) is Func<object> create)
        {
            return create();
        }

        if (RequiresCycleCode(viewModelType))
        {
            string cycle = services.GetRequiredService<AppSession>().ActiveCycle ?? string.Empty;
            return ActivatorUtilities.CreateInstance(services, viewModelType, cycle);
        }

        return ActivatorUtilities.CreateInstance(services, viewModelType);
    }

    public static bool RequiresCycleCode(Type viewModelType) =>
        viewModelType.GetConstructors().Any(c => c.GetParameters()
            .Any(p => p.ParameterType == typeof(string)
                && (p.GetCustomAttribute<CycleCodeAttribute>() is not null || p.Name == "cycleCode")));
}
