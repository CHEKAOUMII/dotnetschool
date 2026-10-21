using System.Windows;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.App.Theming;
using Xunit;

namespace Pencil2.App.Tests;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class SidebarTests
{
    private static ShellViewModel NewShell(string role, out PageRegistry registry)
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        registry = new PageRegistry();
        NavigationService navigation = new(messages, localizer);
        PageRegistrations.RegisterFactories(navigation, _ => new object());
        return new ShellViewModel(
            registry, navigation, messages, new ThemeManager(), localizer,
            new Pencil2.App.Common.Mvvm.CommandErrorSink(messages), null, schoolYears: null, role: role);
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
    public void SidebarListsOnlyRegisteredPagesForEveryRole()
    {
        string[] registered = [.. PageRegistrations.All.Select(e => e.PageId)];
        string[] roles =
        [
            "admin", "developer", "principal", "director", "staff", "supervisor", "teacher", "viewer",
            "external-guardian", "internal-guardian", "admin-assistant", "educational-specialist", "social-specialist",
        ];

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
        ShellViewModel shell = NewShell("admin", out PageRegistry registry);

        string[] reachable = [.. shell.Groups.SelectMany(g => g.Items).Select(i => i.PageId)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        string[] hidden = [.. registry.GetAllowedPages("admin")
            .Where(id => !reachable.Contains(id, StringComparer.OrdinalIgnoreCase))];

        Assert.Equal(23, hidden.Length);
        Assert.Contains("students-orientation", hidden);
        Assert.Contains("app-admin", hidden);
        Assert.Contains("settings-sync", hidden);
    }

    [Fact]
    public async Task NavigatingToAnUnregisteredPageRaisesFeedback()
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        NavigationService navigation = new(messages, localizer);
        PageRegistrations.RegisterFactories(navigation, _ => new object());
        ShellViewModel shell = new(
            new PageRegistry(), navigation, messages, new ThemeManager(), localizer,
            new Pencil2.App.Common.Mvvm.CommandErrorSink(messages), null, schoolYears: null, role: "admin");

        List<string> toasts = [];
        messages.ToastRaised += (_, toast) => toasts.Add(toast.Message);

        // "students-orientation" is in the matrix but has no registered view (H1).
        await shell.NavigateCommand.ExecuteAsync("students-orientation");

        Assert.Contains(localizer.GetString("Nav.PageUnavailable"), toasts);
    }

    [Fact]
    public void AccordionOpensOneSectionAndCollapsedRailExpandsOnClick()
    {
        ShellViewModel shell = NewShell("admin", out _);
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

    [Fact]
    public void ShellWindowLoadsWithSidebarOnPhysicalRight()
    {
        Exception? failure = null;
        double sidebarX = 0, windowWidth = 0;
        Thread thread = new(() =>
        {
            try
            {
                System.Windows.Application app = System.Windows.Application.Current ?? new System.Windows.Application();
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Pencil2.App;component/Theming/Themes.xaml"),
                });
                ShellViewModel shell = NewShell("admin", out _);
                ShellWindow window = new() { DataContext = shell, Width = 1000, Height = 700, ShowInTaskbar = false };
                window.Show();
                window.UpdateLayout();
                FrameworkElement sidebar = (FrameworkElement)((System.Windows.Controls.Grid)window.Content)
                    .Children.OfType<System.Windows.Controls.Border>()
                    .First(b => System.Windows.Controls.Grid.GetColumn(b) == 1 && System.Windows.Controls.Grid.GetRow(b) == 1);
                sidebarX = sidebar.TranslatePoint(new Point(0, 0), window).X;
                windowWidth = window.ActualWidth;
                window.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(failure);
        Assert.True(sidebarX > windowWidth / 2, $"sidebar x={sidebarX}, window width={windowWidth}");
    }
}
