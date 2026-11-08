using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Grades;
using Pencil2.Infrastructure.Repositories;

namespace Pencil2.App.Services;

public static class GradeTeacherCorrectionComposition
{
    public static IServiceCollection AddGradeTeacherCorrections(this IServiceCollection services)
    {
        services.AddTransient<IGradeTeacherCorrectionStore, EfGradeTeacherCorrectionStore>();
        return services;
    }
}
