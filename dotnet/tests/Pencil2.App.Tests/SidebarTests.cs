using System.Windows;
using System.Windows.Controls;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.App.Tests.TestSupport;
using Pencil2.UI.Theming;
using Xunit;

namespace Pencil2.App.Tests;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class SidebarTests
{
    private static ShellViewModel NewShell(
        string role, out PageRegistry registry, IModuleAvailability? availability = null)
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        registry = new PageRegistry();
        IModuleAvailability selectedAvailability =
            availability ?? FakeModuleAvailability.UnavailablePagePorts();
        NavigationService navigation = new(
            messages,
            localizer,
            registry,
            selectedAvailability,
            TestActorProvider.ForRole(role));
        PageRegistrations.RegisterFactories(navigation, _ => new object());
        return new ShellViewModel(
            registry, navigation, messages, new ThemeManager(), localizer,
            new Pencil2.App.Common.Mvvm.CommandErrorSink(messages, localizer),
            selectedAvailability, null, schoolYears: null, role: role);
    }

    [Fact]
    public void SchoolManagementGroupsFollowDailyWorkflowRegardlessOfPageRegistrationOrder()
    {
        var menu = SidebarMenu.Build(["settings-school", "school-file-send", "class-council",
            "timetable", "teachers-list", "absence-daily", "students-list", "index"]);

        Assert.Equal(["students", "absences", "staff", "sessions", "results", "correspondence", "settings"],
            menu.Select(group => group.Id));
    }

    [Fact]
    public void BuildKeepsMenuOrderAndDropsEmptySections()
    {
        var sections = SidebarMenu.Build(["absence-weekly", "students-list", "settings-users", "index"]);

        Assert.Equal(["students", "absences", "settings"], sections.Select(s => s.Id));
        Assert.Equal(["absence-weekly"], sections[1].PageIds);
    }

    [Fact]
    public void BuildPutsUnmappedPagesInTrailingMoreSection()
    {
        var sections = SidebarMenu.Build(["index", "students-list", "brand-new-page"]);

        Assert.Equal(SidebarMenu.OtherSectionId, sections[^1].Id);
        Assert.Equal(["brand-new-page"], sections[^1].PageIds);
    }

    [Fact]
    public void AbsenceSidebarNamesTheRebuiltPagesByTheirExactService()
    {
        ShellViewModel shell = NewShell("directeur", out _);
        SidebarGroup absences = Assert.Single(shell.Groups, group => group.Id == "absences");

        SidebarItem weekly = Assert.Single(
            absences.Items,
            item => item.PageId == "absence-weekly");
        SidebarItem correspondence = Assert.Single(
            absences.Items,
            item => item.PageId == "absence-correspondence");

        Assert.Equal("ورقة الغياب الأسبوعية", weekly.Title);
        Assert.Equal("مراسلة المتغيبين", correspondence.Title);
    }

    [Fact]
    public void SidebarListsOnlyRegisteredPagesForEveryRole()
    {
        string[] registered = [.. PageRegistrations.All.Select(e => e.PageId)];
        string[] roles = ["directeur", "censeur", "surveillant", "specialiste"];

        foreach (string role in roles)
        {
            ShellViewModel shell = NewShell(role, out _);
            foreach (string pageId in shell.Groups.SelectMany(g => g.Items).Select(i => i.PageId))
            {
                // H1 (D6 = hide): every sidebar entry can actually navigate.
                Assert.Contains(pageId, registered);
            }

            Assert.DoesNotContain(shell.Groups, g => g.Id == SidebarMenu.OtherSectionId);
        }
    }

    [Fact]
    public void UnregisteredRegistryPagesAreHiddenFromTheSidebar()
    {
        ShellViewModel shell = NewShell("directeur", out PageRegistry registry);

        string[] reachable = [.. shell.Groups.SelectMany(g => g.Items).Select(i => i.PageId)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        string[] hidden = [.. registry.GetAllowedPages("directeur")
            .Where(id => !reachable.Contains(id, StringComparer.OrdinalIgnoreCase))];

        Assert.Equal(23, hidden.Length);
        Assert.Contains("students-files", hidden);
        Assert.Contains("students-register", hidden);
        Assert.Contains("students-status", hidden);
        Assert.DoesNotContain("students-orientation", hidden);
        Assert.Contains("app-admin", hidden);
        Assert.Contains("settings-sync", hidden);
        Assert.DoesNotContain("student-profile-prototype", hidden);
        Assert.DoesNotContain("timetable", hidden);
        Assert.DoesNotContain("timetable-redistribution", hidden);
    }

    [Theory]
    [InlineData("directeur")]
    [InlineData("censeur")]
    public void UnavailablePagesAreHiddenFromTheSidebar(string role)
    {
        ShellViewModel shell = NewShell(role, out _);
        string[] pages = [.. shell.Groups.SelectMany(g => g.Items).Select(i => i.PageId)];

        Assert.DoesNotContain("student-profile-prototype", pages);
        Assert.DoesNotContain("exams-schedule", pages);
        Assert.DoesNotContain("exams-rooms", pages);
        Assert.Contains("timetable", pages);
        Assert.Contains("timetable-redistribution", pages);
        Assert.DoesNotContain("reports-forms", pages);
        Assert.Contains("absence-daily", pages);

        SidebarGroup students = Assert.Single(shell.Groups, group => group.Id == "students");
        string[] expectedPages = role == "directeur"
            ? ["students-list", "students-movement", "students-arrivals", "students-departures", "students-access-codes"]
            : ["students-list", "students-movement", "students-arrivals", "students-departures"];
        Assert.Equal(expectedPages, students.Items.Select(item => item.PageId));
        Assert.Contains("teachers-list", pages);
        Assert.Contains("inspectors", pages);
        // IStaffAttendanceService is real now, so the attendance page is visible.
        Assert.Contains("staff-attendance", pages);
        // ICompensationService / IDailyReportService are real now.
        Assert.Contains("compensation-tracking", pages);
        Assert.Contains("staff-daily-report", pages);
        // ITeacherPerformanceService is real now.
        Assert.Contains("tracking-teachers-performance", pages);
        // IGradeStore is real now (EfGradeStore), so the grades pages are visible.
        Assert.Contains("grades-sheets", pages);
        Assert.Contains("grades-results", pages);
    }

    [Fact]
    public void TeachersListRestoresTheStaffSection()
    {
        ShellViewModel shell = NewShell("directeur", out _);

        SidebarGroup staff = Assert.Single(shell.Groups, group => group.Id == "staff");
        Assert.Contains(staff.Items, item => item.PageId == "teachers-list");
    }

    [Fact]
    public async Task NavigatingToAnUnavailablePageShowsAToast()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        IModuleAvailability availability = FakeModuleAvailability.UnavailablePagePorts();
        NavigationService navigation = new(
            messages,
            localizer,
            registry,
            availability,
            TestActorProvider.Admin());
        PageRegistrations.RegisterFactories(navigation, _ => new object());
        ShellViewModel shell = new(
            registry, navigation, messages, new ThemeManager(), localizer,
            new Pencil2.App.Common.Mvvm.CommandErrorSink(messages, localizer),
            availability, null, schoolYears: null, role: "directeur");

        List<string> toasts = [];
        messages.ToastRaised += (_, toast) => toasts.Add(toast.Message);

        await shell.NavigateCommand.ExecuteAsync("exams-schedule");

        Assert.Contains(localizer.GetString("Nav.PageUnavailable"), toasts);
        Assert.Null(shell.CurrentPageId);
        Assert.Null(navigation.CurrentPageId);
    }

    [Fact]
    public async Task NavigatingToAnUnregisteredPageRaisesFeedback()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        PageRegistry registry = new();
        IModuleAvailability availability = FakeModuleAvailability.UnavailablePagePorts();
        NavigationService navigation = new(
            messages,
            localizer,
            registry,
            availability,
            TestActorProvider.Admin());
        PageRegistrations.RegisterFactories(navigation, _ => new object());
        ShellViewModel shell = new(
            registry, navigation, messages, new ThemeManager(), localizer,
            new Pencil2.App.Common.Mvvm.CommandErrorSink(messages, localizer),
            availability, null, schoolYears: null, role: "directeur");

        List<string> toasts = [];
        messages.ToastRaised += (_, toast) => toasts.Add(toast.Message);

        // "exams-tests" is in the matrix but has no registered view (H1).
        await shell.NavigateCommand.ExecuteAsync("exams-tests");

        Assert.Contains(localizer.GetString("Nav.PageUnavailable"), toasts);
    }

    [Fact]
    public void StaffAttendanceIsVisibleOnceItsPortAdapterIsRegistered()
    {
        ShellViewModel shell = NewShell("directeur", out _, FakeModuleAvailability.AllAvailable());
        string[] pages = [.. shell.Groups.SelectMany(g => g.Items).Select(i => i.PageId)];

        Assert.Contains("staff-attendance", pages);
        SidebarGroup staff = Assert.Single(shell.Groups, group => group.Id == "staff");
        Assert.Contains(staff.Items, item => item.PageId == "staff-attendance");
    }

    [Fact]
    public void AccordionOpensOneSectionAndCollapsedRailExpandsOnClick()
    {
        ShellViewModel shell = NewShell("directeur", out _);
        SidebarGroup students = shell.Groups.First(g => g.Id == "students");
        SidebarGroup absences = shell.Groups.First(g => g.Id == "absences");

        shell.GroupCommand.Execute(students);
        shell.GroupCommand.Execute(absences);
        Assert.False(students.IsExpanded);
        Assert.True(absences.ShowItems);

        shell.ToggleSidebarCommand.Execute(null);
        Assert.True(shell.IsSidebarCollapsed);
        Assert.Equal(ShellViewModel.SidebarCollapsedWidth, shell.SidebarWidth);

        shell.GroupCommand.Execute(students);
        Assert.False(shell.IsSidebarCollapsed);
        Assert.True(students.IsExpanded);
        Assert.False(absences.IsExpanded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShellWindowLoadsWithSidebarOnPhysicalRight(bool collapsed)
    {
        WpfTestApp.Run(() =>
        {
            ShellViewModel shell = NewShell("directeur", out _);
            if (collapsed)
            {
                shell.ToggleSidebarCommand.Execute(null);
            }
            ShellWindow window = new() { DataContext = shell, Width = 1000, Height = 700, ShowInTaskbar = false };
            try
            {
                window.Show();
                window.UpdateLayout();
                var root = Assert.IsType<Grid>(window.Content);
                var sidebar = Assert.IsType<Border>(window.FindName("Sidebar"));
                var bar = Assert.IsType<Border>(window.FindName("TopBar"));
                Assert.Equal(root.ActualWidth, sidebar.TranslatePoint(new Point(), root).X, 1);
                Assert.Equal(0, sidebar.TranslatePoint(new Point(), root).Y, 1);
                Assert.Equal(root.ActualHeight, sidebar.ActualHeight, 1);
                Assert.Equal(root.ActualWidth - sidebar.ActualWidth, bar.ActualWidth, 1);
                Assert.InRange(Math.Abs(sidebar.ActualWidth - shell.SidebarWidth), 0, 1);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void PageSearchFiltersOnlyAvailableSidebarEntries()
    {
        WpfTestApp.Run(() =>
        {
            ShellViewModel shell = NewShell("directeur", out _);
            ShellWindow window = new() { DataContext = shell, ShowInTaskbar = false };
            try
            {
                window.Show();
                var search = Assert.IsType<Button>(window.FindName("SearchButton"));
                var query = Assert.IsType<TextBox>(window.FindName("SearchQuery"));
                var results = Assert.IsType<ListBox>(window.FindName("SearchResults"));
                search.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                query.Text = "ورقة الغياب الأسبوعية";
                Assert.Equal("absence-weekly", Assert.IsType<SidebarItem>(results.SelectedItem).PageId);
                query.Text = "no-such-page";
                Assert.Empty(results.Items);
                query.Clear();
                Assert.Equal(shell.Groups.SelectMany(group => group.Items), results.Items.Cast<SidebarItem>());
            }
            finally
            {
                window.Close();
            }
        });
    }
}
