using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Data;
using System.Windows.Media;
using ShapePath = System.Windows.Shapes.Path;
using Pencil2.App.StudentProfile;
using Pencil2.App.StudentProfile.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Grades;
using Pencil2.Application.Profile;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.UI.Theming;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentProfileViewTests
{
    [Fact]
    public void SeededPageRendersAllTabsAndReflowsInBothThemes()
    {
        string settingsPath = Path.Combine(Path.GetTempPath(), "profile-theme-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            WpfTestApp.Run(() =>
            {
                ThemeManager themes = new(settingsPath);
                try
                {
                    foreach (AppTheme theme in new[] { AppTheme.Light, AppTheme.Dark })
                    {
                        themes.SetTheme(theme);
                        AssertPage();
                    }
                }
                finally
                {
                    themes.SetTheme(AppTheme.Light);
                }
            });
        }
        finally
        {
            if (File.Exists(settingsPath))
            {
                File.Delete(settingsPath);
            }
        }
    }

    private static void AssertPage()
    {
        var actor = TestActorProvider.Admin(CycleCodes.Qualifiant);
        var vm = new StudentProfileViewModel(new ProfileTabService(new EmptyRepository(), actor), actor,
            new RecordingErrorSink(), new SeededQuery())
        {
            StudentCode = "TEST", SchoolYear = "2025/2026",
        };
        vm.LoadAsync().GetAwaiter().GetResult();
        StudentProfileView view = new() { DataContext = vm };
        Window window = new() { Content = view, Width = 1400, Height = 900, ShowInTaskbar = false };
        try
        {
            window.Show();
            window.UpdateLayout();
            var tabs = Assert.IsType<TabControl>(view.FindName("MainContent"));
            Assert.Equal(6, tabs.Items.Count);
            for (int index = 0; index < tabs.Items.Count; index++)
            {
                tabs.SelectedIndex = index;
                window.UpdateLayout();
            }
            tabs.SelectedIndex = 1;
            window.UpdateLayout();
            var arc = Assert.IsType<ShapePath>(view.FindName("GuidanceArcPath"));
            Assert.Equal(FlowDirection.LeftToRight, arc.FlowDirection);
            var green = Assert.IsType<SolidColorBrush>(System.Windows.Application.Current.FindResource("Pencil.Panel.Green"));
            Assert.Equal(green.Color, Assert.IsType<SolidColorBrush>(arc.Stroke).Color);
            vm.Guidance.LitArabic = 18;
            window.UpdateLayout();
            var danger = Assert.IsType<SolidColorBrush>(System.Windows.Application.Current.FindResource("Pencil.Danger"));
            Assert.Equal(danger.Color, Assert.IsType<SolidColorBrush>(arc.Stroke).Color);
            tabs.SelectedIndex = 2;
            window.UpdateLayout();
            var fragile = Descendants<RadioButton>(tabs).Single(button => Equals(button.Content, "هش"));
            var expectedForeground = Assert.IsType<SolidColorBrush>(System.Windows.Application.Current.FindResource("Pencil.TextMain"));
            Assert.Equal(expectedForeground.Color, Assert.IsType<SolidColorBrush>(fragile.Foreground).Color);
            fragile.IsChecked = true;
            Assert.Equal("poor", vm.Economic.EcoStatus);
            var distance = Descendants<TextBox>(tabs).Single(box => AutomationProperties.GetName(box) == "مسافة المنزل (كم)");
            distance.Text = "-1";
            BindingOperations.GetBindingExpression(distance, TextBox.TextProperty)!.UpdateSource();
            Assert.True(vm.HasValidationErrors);
            Assert.False(vm.SaveAllTabsCommand.CanExecute(null));
            distance.Text = "2";
            BindingOperations.GetBindingExpression(distance, TextBox.TextProperty)!.UpdateSource();
            Assert.False(vm.HasValidationErrors);
            tabs.SelectedIndex = 3;
            window.UpdateLayout();
            foreach (var expander in Descendants<Expander>(tabs))
            {
                expander.IsExpanded = true;
            }
            window.UpdateLayout();
            var optionStyle = (Style)System.Windows.Application.Current.FindResource("Ui.Profile.Toggle");
            var choices = Descendants<ToggleButton>(tabs).Where(button => ReferenceEquals(button.Style, optionStyle)).ToList();
            Assert.Contains(choices, button => Equals(button.Content, "أفكار انتحارية"));
            Assert.Contains(choices, button => Equals(button.Content, "أعراض ذهانية"));
            Assert.Contains(choices, button => Equals(button.Content, "تفارق / انفصال"));
            Assert.All(choices, button => Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button))));
            var layout = Assert.IsType<Grid>(view.FindName("ProfileLayout"));
            var main = Assert.IsType<TabControl>(view.FindName("MainContent"));
            var side = Assert.IsType<StackPanel>(view.FindName("SideContent"));
            Assert.Equal(0, Grid.GetRow(main));
            Assert.Equal(1, Grid.GetColumn(main));
            Assert.Equal(0, Grid.GetRow(side));
            Assert.Equal(0, Grid.GetColumn(side));
            layout.Width = 800;
            window.UpdateLayout();
            Assert.Equal(0, Grid.GetRow(main));
            Assert.Equal(0, Grid.GetColumn(main));
            Assert.Equal(1, Grid.GetRow(side));
            Assert.Equal(0, Grid.GetColumn(side));
            Assert.True(Grid.GetRow(main) < Grid.GetRow(side));
        }
        finally
        {
            window.Close();
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T result)
            {
                yield return result;
            }
            foreach (T descendant in Descendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private sealed class EmptyRepository : IProfileRepository
    {
        public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ProfileTabRow>>([]);
        public Task<SaveTabOutcome> SaveTabAsync(string studentCode, string schoolYear, string cycleCode, string tabKey, string sanitizedDataJson, string? updatedBy, DateTime? expectedUpdatedAt = null, CancellationToken ct = default) => Task.FromResult(new SaveTabOutcome(SaveTabStatus.Saved, DateTime.UtcNow));
        public Task SaveRiskSnapshotAsync(string studentCode, string schoolYear, string cycleCode, long? riskScore, string? riskLevel, string? updatedBy, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class SeededQuery : IStudentProfileQuery
    {
        public Task<StudentProfileDto> BuildAsync(string studentCode, string schoolYear, CancellationToken ct = default)
        {
            StudentDto student = new(1, studentCode, "تلميذ تجريبي", null, "2010-01-01", "الرباط", "m", "2BACSP1", "2BAC", "مدرسة", schoolYear, "active", "new", CycleCodes.Qualifiant);
            StudentAveragesResult averages = new(12, 14, 13, false, new("complete", false, []));
            return Task.FromResult(new StudentProfileDto(student, true, averages, [],
                new Dictionary<string, double> { ["اللغة العربية"] = 12, ["الرياضيات"] = 14 },
                true, true, false, 1, 2, [], true, [new ProfileEnrollment(schoolYear, "2BACSP1", "2BAC")], true));
        }
    }
}
