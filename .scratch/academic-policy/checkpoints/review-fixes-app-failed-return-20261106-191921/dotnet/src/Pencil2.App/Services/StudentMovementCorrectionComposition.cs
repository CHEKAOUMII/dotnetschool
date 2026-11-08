using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Students;
using Pencil2.Application.Students;
using Pencil2.Infrastructure.Repositories;

namespace Pencil2.App.Services;

public static class StudentMovementCorrectionComposition
{
    public static IServiceCollection AddStudentMovementCorrections(this IServiceCollection services)
    {
        services.AddTransient<IStudentMovementCorrectionStore, EfStudentMovementCorrectionStore>();
        services.AddTransient<StudentMovementCorrectionService>();
        services.AddTransient<StudentMovementsViewModel>();
        return services;
    }
}
