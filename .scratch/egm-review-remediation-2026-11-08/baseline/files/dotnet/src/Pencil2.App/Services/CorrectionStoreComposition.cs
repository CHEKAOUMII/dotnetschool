using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Students;
using Pencil2.Application.Grades;
using Pencil2.Application.Profile;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Infrastructure.Repositories;

namespace Pencil2.App.Services;

public static class CorrectionStoreComposition
{
    public static IServiceCollection AddCorrectionStores(this IServiceCollection services)
    {
        services.AddTeacherCorrections();
        services.AddGradeCorrections();
        services.AddGradeTeacherCorrections();
        services.AddStudentFileCorrections();
        services.AddProfileCorrections();
        services.AddTeacherRelationshipCorrections();
        services.AddStudentMovementCorrections();
        return services;
    }

    public static IServiceCollection AddTeacherCorrections(this IServiceCollection services)
    {
        services.AddTransient<ITeacherCorrectionStore, EfTeacherCorrectionStore>();
        return services;
    }

    public static IServiceCollection AddGradeCorrections(this IServiceCollection services)
    {
        services.AddTransient<IGradeCorrectionStore, EfGradeCorrectionStore>();
        return services;
    }

    public static IServiceCollection AddGradeTeacherCorrections(this IServiceCollection services)
    {
        services.AddTransient<IGradeTeacherCorrectionStore, EfGradeTeacherCorrectionStore>();
        return services;
    }

    public static IServiceCollection AddStudentFileCorrections(this IServiceCollection services)
    {
        services.AddTransient<IStudentFileCorrectionStore, EfStudentFileCorrectionStore>();
        return services;
    }

    public static IServiceCollection AddProfileCorrections(this IServiceCollection services)
    {
        services.AddTransient<IProfileCorrectionStore, EfProfileCorrectionStore>();
        return services;
    }

    public static IServiceCollection AddTeacherRelationshipCorrections(this IServiceCollection services)
    {
        services.AddTransient<IAffiliationCorrectionStore, EfAffiliationCorrectionStore>();
        services.AddTransient<IAssignmentCorrectionStore, EfAssignmentCorrectionStore>();
        return services;
    }

    public static IServiceCollection AddStudentMovementCorrections(this IServiceCollection services)
    {
        services.AddTransient<IStudentMovementCorrectionStore, EfStudentMovementCorrectionStore>();
        services.AddTransient<StudentMovementCorrectionService>();
        services.AddTransient<StudentMovementsViewModel>();
        return services;
    }
}
