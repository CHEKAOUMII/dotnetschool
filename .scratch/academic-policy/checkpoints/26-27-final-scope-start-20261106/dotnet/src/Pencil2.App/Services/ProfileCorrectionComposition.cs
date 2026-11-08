using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Profile;
using Pencil2.Infrastructure.Repositories;

namespace Pencil2.App.Services;

public static class ProfileCorrectionComposition
{
    public static IServiceCollection AddProfileCorrections(this IServiceCollection services)
    {
        services.AddTransient<IProfileCorrectionStore, EfProfileCorrectionStore>();
        return services;
    }
}
