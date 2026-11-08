using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Teachers;
using Pencil2.Infrastructure.Repositories;

namespace Pencil2.App.Services;

public static class TeacherCorrectionComposition
{
    public static IServiceCollection AddTeacherCorrections(this IServiceCollection services)
    {
        services.AddTransient<ITeacherCorrectionStore, EfTeacherCorrectionStore>();
        return services;
    }
}
