using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Grades;
using Pencil2.Infrastructure.Repositories;

namespace Pencil2.App.Services;

public static class GradeCorrectionComposition
{
    public static IServiceCollection AddGradeCorrections(this IServiceCollection services)
    {
        services.AddTransient<IGradeCorrectionStore, EfGradeCorrectionStore>();
        return services;
    }
}
