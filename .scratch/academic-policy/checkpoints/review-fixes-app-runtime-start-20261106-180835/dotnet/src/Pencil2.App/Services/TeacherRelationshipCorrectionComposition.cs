using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Teachers;
using Pencil2.Infrastructure.Repositories;

namespace Pencil2.App.Services;

public static class TeacherRelationshipCorrectionComposition
{
    public static IServiceCollection AddTeacherRelationshipCorrections(this IServiceCollection services)
    {
        services.AddTransient<IAffiliationCorrectionStore, EfAffiliationCorrectionStore>();
        services.AddTransient<IAssignmentCorrectionStore, EfAssignmentCorrectionStore>();
        return services;
    }
}
