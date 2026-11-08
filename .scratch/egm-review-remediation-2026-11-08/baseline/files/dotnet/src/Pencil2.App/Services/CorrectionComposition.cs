using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;

namespace Pencil2.App.Services;

public static class CorrectionComposition
{
    public static IServiceCollection AddCorrectionExecution(this IServiceCollection services)
    {
        services.AddTransient(sp => new CorrectionExecution(
            sp.GetRequiredService<ICorrectionSession>(), sp.GetService<TimeProvider>() ?? TimeProvider.System));
        return services;
    }
}
