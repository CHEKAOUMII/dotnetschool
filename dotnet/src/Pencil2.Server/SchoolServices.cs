using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;
using Pencil2.Infrastructure.Repositories;
using Pencil2.Server.Endpoints;
using Pencil2.Server.ImportCenter;
using Pencil2.Server.Monitoring;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;
using Pencil2.Server.Realtime;
using Pencil2.Server.Security;
using Pencil2.Server.Settings;
using Pencil2.Server.Staff;
using Serilog;
using Pencil2.Contracts;

namespace Pencil2.Server;

internal static class SchoolServices
{
    internal static void AddSchoolServices(this IServiceCollection services)
    {
        services.AddSingleton<IHolidayProvider, DatabaseHolidayProvider>();
        services.AddSingleton<ServerRequestContextAccessor>();
        services.AddSingleton<ServerActorProvider>();
        services.AddSingleton<IActorProvider>(sp => sp.GetRequiredService<ServerActorProvider>());
        services.AddSingleton<ICorrectionSession>(sp => sp.GetRequiredService<ServerActorProvider>());
        services.AddTransient<IAcademicWriteGuard>(sp => new AcademicWriteGuard(
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<ISchoolCalendar>(),
            sp.GetService<TimeProvider>()));
        services.AddTransient<AcademicWriteGuard>(sp => new AcademicWriteGuard(
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<ISchoolCalendar>(),
            sp.GetService<TimeProvider>()));
        services.AddTransient<IAbsenceCorrectionStore, EfAbsenceCorrectionStore>();
        services.AddTransient<AbsenceService>();
        services.AddTransient<StudentQueryService>();
        services.AddTransient<IStudentTransferOperations, StudentTransferService>();
        services.AddTransient<ISchoolFileCorrespondence, SchoolFileCorrespondenceService>();
        services.AddSingleton<Pencil2.Application.Staff.ISchoolYearProvider, InspectorEndpoints.SelectedSchoolYearProvider>();
        services.AddTransient<Pencil2.Application.Staff.IInspectorService, Pencil2.Application.Staff.InspectorService>();
        services.AddTransient<ISectionLevelProvider, SectionLevelProvider>();
        services.AddTransient<IStudentListPageStore, EfStudentListPageStore>();
        services.AddTransient<StudentAgeRiskQueryService>();
        services.AddTransient<IStudentAgeRiskQueryService>(sp => sp.GetRequiredService<StudentAgeRiskQueryService>());
        services.AddTransient<LevelAgePolicyService>();
        services.AddTransient<RosterArchiveService>();
        services.AddTransient<IStudentListQueryService>(sp => new StudentListQueryService(
            sp.GetRequiredService<StudentQueryService>(),
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<ISectionLevelProvider>(),
            sp.GetRequiredService<IStudentListPageStore>(),
            sp.GetRequiredService<IStudentAgeRiskQueryService>()));
        services.AddTransient<SettingsMinService>();
        services.AddTransient<UserAdminService>();
        services.AddTransient<IUserAdminOperations>(sp => sp.GetRequiredService<UserAdminService>());
        services.AddTransient<Pencil2.Application.Issuance.ICalculationIssuanceStore, Pencil2.Infrastructure.Repositories.EfCalculationIssuanceStore>();
        services.AddTransient<ISchoolIdentityService, SchoolIdentityService>();
        services.AddSingleton<ISchoolIdentityImageNormalizer, ServerSchoolIdentityImageNormalizer>();
        services.AddTransient<SchoolCalendarService>();
    }
}
