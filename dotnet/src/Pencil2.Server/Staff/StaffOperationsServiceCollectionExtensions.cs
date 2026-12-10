using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Server.Endpoints;

namespace Pencil2.Server.Staff;

public static class StaffOperationsServiceCollectionExtensions
{
    /// <summary>
    /// Registers server-side application services required by the five remaining Staff operations
    /// endpoints (<c>compensation-tracking</c>, <c>staff-daily-report</c>, <c>staff-work-certificates</c>,
    /// <c>staff-minutes</c>, and <c>tracking-teachers-performance</c>).
    /// </summary>
    public static IServiceCollection AddStaffOperationsServerServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<Pencil2.Application.Staff.ISchoolYearProvider, InspectorEndpoints.SelectedSchoolYearProvider>();
        services.TryAddSingleton(new CompensationOptions());
        services.TryAddSingleton(new DailyReportOptions());

        services.TryAddTransient<ICompensationService>(static sp => new CompensationService(
            sp.GetRequiredService<ICompensationRepository>(),
            sp.GetRequiredService<IStaffAttendanceRepository>(),
            sp.GetRequiredService<IStaffTimetableReader>(),
            sp.GetRequiredService<ITeacherRepository>(),
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<Pencil2.Application.Staff.ISchoolYearProvider>(),
            sp.GetService<CompensationOptions>(),
            sp.GetService<TimeProvider>(),
            sp.GetRequiredService<IAcademicWriteGuard>()));

        services.TryAddTransient<IStaffSectionCatalog, StudentSectionCatalog>();

        services.TryAddTransient<IMentionIndex>(static sp => new MentionIndex(
            sp.GetRequiredService<ITeacherRepository>(),
            sp.GetRequiredService<IInspectorRepository>(),
            sp.GetRequiredService<IStaffSectionCatalog>(),
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<Pencil2.Application.Staff.ISchoolYearProvider>(),
            sp.GetService<IStudentRepository>()));

        services.TryAddTransient<ITagNoteService>(static sp => new TagNoteService(
            sp.GetRequiredService<ITagNoteRepository>(),
            sp.GetRequiredService<IMentionIndex>(),
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<Pencil2.Application.Staff.ISchoolYearProvider>(),
            sp.GetService<IInspectorRepository>()));

        services.TryAddTransient<IDailyReportService>(static sp => new DailyReportService(
            sp.GetRequiredService<IStaffAttendanceRepository>(),
            sp.GetRequiredService<IStaffTimetableReader>(),
            sp.GetRequiredService<ICompensationRepository>(),
            sp.GetRequiredService<ICompensationService>(),
            sp.GetRequiredService<ITagNoteService>(),
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<Pencil2.Application.Staff.ISchoolYearProvider>(),
            sp.GetService<DailyReportOptions>(),
            sp.GetService<CompensationOptions>(),
            reportSeedFailure: null,
            sp.GetService<IAbsenceRepository>(),
            sp.GetService<IStudentRepository>(),
            sp.GetService<ITeacherRepository>(),
            sp.GetService<TimeProvider>(),
            sp.GetRequiredService<IAcademicWriteGuard>()));

        services.TryAddTransient<IStaffAttendanceService, StaffAttendanceService>();
        services.TryAddTransient<WorkCertificateService>();
        services.TryAddTransient<StaffMinutesService>();

        services.TryAddTransient<ITeacherPerformanceService>(static sp => new TeacherPerformanceService(
            sp.GetRequiredService<IGradeStore>(),
            sp.GetRequiredService<ICompensationRepository>(),
            sp.GetRequiredService<ISupportSessionReader>(),
            sp.GetRequiredService<ITagNoteRepository>(),
            sp.GetRequiredService<IActorProvider>(),
            sp.GetRequiredService<Pencil2.Application.Staff.ISchoolYearProvider>(),
            sp.GetService<TimeProvider>()));

        return services;
    }
}
