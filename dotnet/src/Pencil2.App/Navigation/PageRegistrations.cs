// W4: central page registry binding Shell navigation keys to view/view-model pairs.
// Keys mirror the Electron page ids in PageRegistry (permissions.js); "setup" is the
// first-run page (M0) which is navigated directly, not via the role-filtered sidebar.
// Composition root calls RegisterFactories() with a VM resolver; this file never
// constructs VMs itself (most require services / cycle scope owned by other workers).
using Pencil2.Application.Exams;
using Pencil2.Application.Grades;
using Pencil2.Application.Profile;
using Pencil2.Application.Teachers;
using Pencil2.App.Services;
using Pencil2.App.Timetable;
using Pencil2.Contracts.Client;
using Pencil2.Infrastructure.Reporting;

namespace Pencil2.App.Navigation;

/// <summary>
/// One navigable page: Shell key plus its view-model and view types. Required
/// ports whose adapter is missing hide the whole page (D-RF1); optional ports
/// keep the page visible and disable only the affected action.
/// </summary>
public sealed record PageViewEntry(
    string PageId,
    Type ViewModelType,
    Type ViewType,
    IReadOnlyList<Type>? portTypes = null)
{
    public IReadOnlyList<Type> RequiredPorts { get; init; } = portTypes ?? [];
}

/// <summary>
/// Shipped views with their navigation keys and view-model mappings.
/// Used by Shell navigation via <see cref="INavigationService.RegisterFactory"/>.
/// </summary>
public static class PageRegistrations
{
    public static IReadOnlyList<PageViewEntry> All { get; } =
    [
        new("index", typeof(Dashboard.DashboardViewModel), typeof(Dashboard.Views.DashboardView)),
        new("students-list", typeof(Students.StudentsListViewModel), typeof(Students.Views.StudentsListView)),
        new("students-roster-preview",
            typeof(ImportCenter.PilotMassarRosterPreviewViewModel),
            typeof(ImportCenter.Views.PilotMassarRosterPreviewView),
            [typeof(IPilotMassarRosterPreviewClient)]),
        new("students-register", typeof(Students.StudentEditorViewModel), typeof(Students.Views.StudentEditorView)),
        new("students-movement", typeof(Students.StudentMovementsViewModel), typeof(Students.Views.StudentMovementsView)),
        new("school-file-request", typeof(Correspondence.RequestSchoolFileViewModel), typeof(Correspondence.Views.SchoolFileCorrespondenceView)),
        new("school-file-send", typeof(Correspondence.SendSchoolFileViewModel), typeof(Correspondence.Views.SchoolFileCorrespondenceView)),
        new("students-arrivals", typeof(Students.StudentArrivalsViewModel), typeof(Students.Views.StudentTransfersView)),
        new("students-departures", typeof(Students.StudentDeparturesViewModel), typeof(Students.Views.StudentTransfersView)),
        new("students-status", typeof(Students.StudentsStatusViewModel), typeof(Students.Views.StudentsStatusView)),
        new("students-access-codes", typeof(Students.StudentAccessCodesViewModel), typeof(Students.Views.StudentAccessCodesView)),
        new("students-files", typeof(Students.StudentFilesViewModel), typeof(Students.Views.StudentFilesView)),
        new("student-profile-prototype", typeof(StudentProfile.StudentProfileViewModel), typeof(StudentProfile.Views.StudentProfileView)),
        new("absence-daily", typeof(Absences.DailyAbsencesViewModel), typeof(Absences.Views.DailyAbsencesView)),
        new("absence-students", typeof(Absences.AbsencesViewModel), typeof(Absences.Views.AbsencesView)),
        new("absence-weekly", typeof(Absences.AbsenceWeeklyViewModel), typeof(Absences.Views.AbsenceWeeklyView)),
        new("absence-analytics", typeof(Absences.AbsenceAnalyticsViewModel), typeof(Absences.Views.AbsenceAnalyticsView)),
        new("absence-correspondence", typeof(Correspondence.CorrespondenceViewModel), typeof(Correspondence.Views.CorrespondenceView)),
        new("grades-sheets", typeof(Grades.GradesSheetsViewModel), typeof(Grades.Views.GradesSheetsView)),
        new("periodic-grade-sheets", typeof(Grades.PeriodicGradeSheetsViewModel), typeof(Grades.Views.PeriodicGradeSheetsView)),
        new("exam-paper-tracking", typeof(Grades.ExamPaperTrackingViewModel), typeof(Grades.Views.ExamPaperTrackingView)),
        new("grades-results", typeof(Grades.GradesResultsViewModel), typeof(Grades.Views.GradesResultsView)),
        new("grades-continuous-assessment-marks", typeof(Grades.ContinuousAssessmentMarksViewModel), typeof(Grades.Views.ContinuousAssessmentMarksView)),
        new("class-council", typeof(Councils.ClassCouncilViewModel), typeof(Councils.Views.ClassCouncilView)),
        new("students-orientation", typeof(Orientation.OrientationViewModel), typeof(Orientation.Views.OrientationView)),
        new("exams-schedule", typeof(Exams.ExamsScheduleViewModel), typeof(Exams.Views.ExamsScheduleView),
            [typeof(IExamScheduleService)]),
        new("exams-rooms", typeof(Exams.ExamsRoomsViewModel), typeof(Exams.Views.ExamsRoomsView),
            [typeof(IExamScheduleService)]),
        new("exams-proctors", typeof(Exams.ProctorsViewModel), typeof(Exams.Views.ProctorsView)),
        new("teachers-list", typeof(Teachers.TeachersViewModel), typeof(Teachers.Views.TeachersView)),
        new("inspectors", typeof(Staff.InspectorsViewModel), typeof(Staff.Views.InspectorsView)),
        new("staff-attendance", typeof(Staff.StaffAttendanceViewModel), typeof(Staff.Views.StaffAttendanceView)),
        new("compensation-tracking", typeof(Staff.CompensationViewModel), typeof(Staff.Views.CompensationView)),
        new("staff-daily-report", typeof(Staff.DailyReportViewModel), typeof(Staff.Views.DailyReportView)),
        new("staff-work-certificates", typeof(Staff.WorkCertificatesViewModel), typeof(Staff.Views.WorkCertificatesView)),
        new("staff-minutes", typeof(Staff.StaffMinutesViewModel), typeof(Staff.Views.StaffMinutesView)),
        new("tracking-teachers-performance", typeof(Staff.PerformanceViewModel),
            typeof(Staff.Views.PerformanceView)),
        new("timetable", typeof(Timetable.TimetableViewModel), typeof(Timetable.Views.TimetableView)),
        new("timetable-redistribution", typeof(Timetable.TimetableRedistributionViewModel), typeof(Timetable.Views.TimetableRedistributionView)),
        new("reports-forms", typeof(Reports.ReportsViewModel), typeof(Reports.Views.ReportsView),
            [typeof(IReportRenderer)]),
        new("settings-school", typeof(Settings.SchoolIdentityViewModel), typeof(Settings.Views.SchoolIdentityView)),
        new("settings-imports", typeof(ImportCenter.ImportCenterViewModel), typeof(ImportCenter.Views.ImportCenterView)),
        new("settings-users", typeof(Settings.UsersAdminViewModel), typeof(Settings.Views.UsersAdminView)),
        new("settings-defaults", typeof(StageRules.StageRulesViewModel), typeof(StageRules.Views.StageRulesView)),
        new("setup", typeof(Settings.SetupViewModel), typeof(Settings.Views.SetupView)),
    ];

    /// <summary>
    /// Registers every page factory with Shell navigation. The composition root
    /// supplies <paramref name="resolveViewModel"/> (typically DI + cycle scope).
    /// </summary>
    public static void RegisterFactories(INavigationService navigation, Func<Type, object> resolveViewModel)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(resolveViewModel);
        foreach (PageViewEntry entry in All)
        {
            Type vmType = entry.ViewModelType;
            navigation.RegisterFactory(entry.PageId, () => resolveViewModel(vmType));
        }

        navigation.RegisterAlias("timetable-teachers", "timetable", "teachers");
        navigation.RegisterAlias("timetable-students", "timetable", "students");
        navigation.RegisterAlias("timetable-rooms", "timetable", "rooms");
    }

    /// <summary>Resolves the registration for a page id, or null when no view ships for it.</summary>
    public static PageViewEntry? Find(string pageId)
    {
        string id = PageRegistry.NormalizePageId(pageId);
        foreach (PageViewEntry entry in All)
        {
            if (string.Equals(entry.PageId, id, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>D-RF1: a page is available only when every required port has an adapter.</summary>
    public static bool IsPageAvailable(string pageId, IModuleAvailability availability)
    {
        ArgumentNullException.ThrowIfNull(availability);
        PageViewEntry? entry = Find(pageId);
        return entry is null || entry.RequiredPorts.All(availability.IsAvailable);
    }

    /// <summary>Resolves the view type for a view-model type (for DataTemplate wiring).</summary>
    public static bool TryGetViewType(Type viewModelType, out Type? viewType)
    {
        ArgumentNullException.ThrowIfNull(viewModelType);
        foreach (PageViewEntry entry in All)
        {
            if (entry.ViewModelType == viewModelType)
            {
                viewType = entry.ViewType;
                return true;
            }
        }

        viewType = null;
        return false;
    }
}
