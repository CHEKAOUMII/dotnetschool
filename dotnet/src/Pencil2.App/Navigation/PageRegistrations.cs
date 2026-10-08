// W4: central page registry binding Shell navigation keys to view/view-model pairs.
// Keys mirror the Electron page ids in PageRegistry (permissions.js); "setup" is the
// first-run page (M0) which is navigated directly, not via the role-filtered sidebar.
// Composition root calls RegisterFactories() with a VM resolver; this file never
// constructs VMs itself (most require services / cycle scope owned by other workers).
namespace Pencil2.App.Navigation;

/// <summary>One navigable page: Shell key plus its view-model and view types.</summary>
public sealed record PageViewEntry(string PageId, Type ViewModelType, Type ViewType);

/// <summary>
/// The 25 shipped views with their navigation keys and view-model mappings.
/// Used by Shell navigation via <see cref="INavigationService.RegisterFactory"/>.
/// </summary>
public static class PageRegistrations
{
    public static IReadOnlyList<PageViewEntry> All { get; } =
    [
        new("index", typeof(Dashboard.DashboardViewModel), typeof(Dashboard.Views.DashboardView)),
        new("students-list", typeof(Students.StudentsListViewModel), typeof(Students.Views.StudentsListView)),
        new("students-register", typeof(Students.StudentEditorViewModel), typeof(Students.Views.StudentEditorView)),
        new("students-movement", typeof(Students.StudentMovementsViewModel), typeof(Students.Views.StudentMovementsView)),
        new("students-status", typeof(Students.StudentsStatusViewModel), typeof(Students.Views.StudentsStatusView)),
        new("students-files", typeof(Students.StudentFilesViewModel), typeof(Students.Views.StudentFilesView)),
        new("student-profile-prototype", typeof(StudentProfile.StudentProfileViewModel), typeof(StudentProfile.Views.StudentProfileView)),
        new("absence-students", typeof(Absences.AbsencesViewModel), typeof(Absences.Views.AbsencesView)),
        new("absence-weekly", typeof(Absences.AbsenceWeeklyViewModel), typeof(Absences.Views.AbsenceWeeklyView)),
        new("absence-analytics", typeof(Absences.AbsenceAnalyticsViewModel), typeof(Absences.Views.AbsenceAnalyticsView)),
        new("absence-correspondence", typeof(Correspondence.CorrespondenceViewModel), typeof(Correspondence.Views.CorrespondenceView)),
        new("grades-sheets", typeof(Grades.GradesSheetsViewModel), typeof(Grades.Views.GradesSheetsView)),
        new("grades-results", typeof(Grades.GradesResultsViewModel), typeof(Grades.Views.GradesResultsView)),
        new("exams-schedule", typeof(Exams.ExamsScheduleViewModel), typeof(Exams.Views.ExamsScheduleView)),
        new("exams-rooms", typeof(Exams.ExamsRoomsViewModel), typeof(Exams.Views.ExamsRoomsView)),
        new("exams-proctors", typeof(Exams.ProctorsViewModel), typeof(Exams.Views.ProctorsView)),
        new("teachers-list", typeof(Teachers.TeachersViewModel), typeof(Teachers.Views.TeachersView)),
        new("staff-attendance", typeof(Staff.StaffViewModel), typeof(Staff.Views.StaffView)),
        new("timetable", typeof(Timetable.TimetableViewModel), typeof(Timetable.Views.TimetableView)),
        new("reports-forms", typeof(Reports.ReportsViewModel), typeof(Reports.Views.ReportsView)),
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
