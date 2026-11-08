using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Students;
using Pencil2.Infrastructure.Repositories;

namespace Pencil2.App.Services;

public static class StudentFileCorrectionComposition
{
    public static IServiceCollection AddStudentFileCorrections(this IServiceCollection services)
    {
        services.AddTransient<IStudentFileCorrectionStore, EfStudentFileCorrectionStore>();
        return services;
    }
}
