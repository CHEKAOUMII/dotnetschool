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
    public async Task SeededPageRendersAllTabsAndReflowsInBothThemes()
    {
        string settingsPath = Path.Combine(Path.GetTempPath(), "profile-theme-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await WpfTestApp.Run(async () =>
            {
                ThemeManager themes = new(settingsPath);
                try
                {
                    foreach (AppTheme theme in new[] { AppTheme.Light, AppTheme.Dark })
                    {
                        themes.SetTheme(theme);
                        await AssertPageAsync();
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

    private static async Task AssertPageAsync()
    {
        var actor = TestActorProvider.Admin(CycleCodes.Qualifiant);
        var vm = new StudentProfileViewModel(new ProfileTabService(new EmptyRepository(), actor), actor,
            new RecordingErrorSink(), new SeededQuery())
        {
            StudentCode = "TEST", SchoolYear = "2025/2026",
        };
        await vm.LoadAsync();
        StudentProfileView view = new() { DataContext = vm };
        var layout = Assert.IsType<Grid>(view.FindName("ProfileLayout"));
        // Keep the initial breakpoint independent of the CI display size.
        layout.Width = 1200;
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
            vm.Dispose();
        }
    }

    [Fact]
    public async Task EmptyGradesSuppressFalseLegacyWarningAndShowEmptySubjectMessage()
    {
        await WpfTestApp.Run(async () =>
        {
            var actor = TestActorProvider.Admin(CycleCodes.Collegial);
            using var vm = new StudentProfileViewModel(
                new ProfileTabService(new EmptyRepository(), actor),
                actor,
                new RecordingErrorSink(),
                new EmptyGradesLegacyPolicyQuery())
            {
                StudentCode = "G202063844",
                SchoolYear = "2026/2027",
            };
            await vm.LoadAsync();

            Assert.False(vm.Profile!.HasSubjects);
            Assert.False(vm.Profile.ShowLegacyPolicyWarning);
            Assert.False(vm.Profile.ShowIncompleteRulesWarning);

            StudentProfileView view = new() { DataContext = vm };
            Window window = new() { Content = view, Width = 1400, Height = 900, ShowInTaskbar = false };
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.Contains(
                    Descendants<TextBlock>(view),
                    tb => tb.IsVisible && tb.Text == "لا توجد نقط مرصودة بعد");
                Assert.DoesNotContain(
                    Descendants<Pencil2.UI.Controls.InfoBar>(view),
                    bar => bar.IsVisible && bar.Message == "القيم الافتراضية القديمة — غير مثبتة رسمياً.");
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task TabEditsTogglePerTabDirtyIndicatorsAndClearOnSave()
    {
        var actor = TestActorProvider.Admin(CycleCodes.Qualifiant);
        using var vm = new StudentProfileViewModel(
            new ProfileTabService(new EmptyRepository(), actor),
            actor,
            new RecordingErrorSink(),
            new SeededQuery())
        {
            StudentCode = "TEST",
            SchoolYear = "2026/2027",
        };
        await vm.LoadAsync();

        Assert.False(vm.IsGuidanceDirty);
        Assert.False(vm.IsSocioEconomicDirty);
        Assert.False(vm.IsHealthDirty);
        Assert.False(vm.IsFollowupDirty);

        vm.Economic.EcoStatus = "poor";
        Assert.True(vm.IsSocioEconomicDirty);
        Assert.False(vm.IsGuidanceDirty);

        vm.Guidance.Notes = "توصية توجيهية";
        Assert.True(vm.IsGuidanceDirty);

        await vm.SaveAllTabsAsync();
        Assert.False(vm.IsSocioEconomicDirty);
        Assert.False(vm.IsGuidanceDirty);
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task EconomicAndSocialRadioGroupsExposeClearCommandsAndRecordedLabels()
    {
        await WpfTestApp.Run(async () =>
        {
            var actor = TestActorProvider.Admin(CycleCodes.Qualifiant);
            using var vm = new StudentProfileViewModel(
                new ProfileTabService(new EmptyRepository(), actor),
                actor,
                new RecordingErrorSink(),
                new SeededQuery())
            {
                StudentCode = "TEST",
                SchoolYear = "2025/2026",
            };
            await vm.LoadAsync();

            StudentProfileView view = new() { DataContext = vm };
            Window window = new() { Content = view, Width = 1400, Height = 900, ShowInTaskbar = false };
            try
            {
                window.Show();
                window.UpdateLayout();
                var tabs = Assert.IsType<TabControl>(view.FindName("MainContent"));
                tabs.SelectedIndex = 2;
                window.UpdateLayout();

                Assert.Equal("لم تسجل المعلومة بعد", vm.Economic.RadioSelectionLabels["eco_status"]);
                vm.Economic.EcoStatus = "poor";
                window.UpdateLayout();
                Assert.Equal("هش", vm.Economic.RadioSelectionLabels["eco_status"]);

                var clearEco = Descendants<Button>(tabs)
                    .Single(b => AutomationProperties.GetName(b) == "مسح إجابة الوضع الاقتصادي العام");
                Assert.True(clearEco.Command.CanExecute(clearEco.CommandParameter));
                clearEco.Command.Execute(clearEco.CommandParameter);
                Assert.Null(vm.Economic.EcoStatus);
                Assert.Equal("لم تسجل المعلومة بعد", vm.Economic.RadioSelectionLabels["eco_status"]);
            }
            finally
            {
                window.Close();
            }
        });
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

    private sealed class EmptyGradesLegacyPolicyQuery : IStudentProfileQuery
    {
        public Task<StudentProfileDto> BuildAsync(string studentCode, string schoolYear, CancellationToken ct = default)
        {
            StudentDto student = new(2, studentCode, "آدم بنخير", null, "2014-08-01", "الخميسات", "m", "1APIC-5", "1APIC", "مدرسة", schoolYear, "active", "new", CycleCodes.Collegial);
            var legacyPolicy = Pencil2.Application.StageRules.CalculationPolicy.Legacy(1, 1, CycleCodes.Collegial);
            var refDate = new Pencil2.Application.StageRules.CalculationReferenceDateSelection(new DateOnly(2026, 11, 17), "today", "تاريخ اليوم", false, false);
            StudentAveragesResult averages = new(null, null, null, true, new("legacy", false, [], Policy: legacyPolicy));
            return Task.FromResult(new StudentProfileDto(student, true, averages, [],
                new Dictionary<string, double>(), true, false, false, 0, 0, [], true, [], true, refDate));
        }
    }
}
