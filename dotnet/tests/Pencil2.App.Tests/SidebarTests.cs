using System.Windows;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.App.Theming;
using Xunit;

namespace Pencil2.App.Tests;

public sealed class SidebarTests
{
    private static ShellViewModel NewShell(string role, out PageRegistry registry)
    {
        ResxLocalizer localizer = new();
        WpfMessageService messages = new(localizer);
        registry = new PageRegistry();
        return new ShellViewModel(
            registry, new NavigationService(messages, localizer), messages, new ThemeManager(), localizer, null, role);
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
    public void EveryRegistryPageIsReachableForAdmin()
    {
        ShellViewModel shell = NewShell("admin", out PageRegistry registry);

        string[] reachable = shell.Groups.SelectMany(g => g.Items).Select(i => i.PageId).ToArray();

        Assert.Equal(
            registry.GetAllowedPages("admin").OrderBy(x => x, StringComparer.Ordinal),
            reachable.OrderBy(x => x, StringComparer.Ordinal));
        Assert.DoesNotContain(shell.Groups, g => g.Id == SidebarMenu.OtherSectionId);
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
