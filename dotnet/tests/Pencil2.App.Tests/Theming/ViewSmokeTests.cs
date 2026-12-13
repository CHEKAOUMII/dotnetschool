using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Documents;
using Pencil2.App.Dashboard;
using Pencil2.App.Dashboard.Views;
using Pencil2.App.Exams.Views;
using Pencil2.App.Grades.Views;
using Pencil2.App.ImportCenter;
using Pencil2.App.ImportCenter.Views;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Shell;
using Pencil2.App.Startup;
using Pencil2.App.Students.Views;
using Pencil2.App.Teachers.Views;
using Pencil2.App.Tests.TestSupport;
using Pencil2.App.Timetable;
using Pencil2.App.Timetable.Views;
using Pencil2.App.UnresolvedWorklist;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;
using Pencil2.UI;
using Pencil2.UI.Controls;
using Pencil2.UI.Gallery;
using Pencil2.UI.Theming;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Theming;

/// <summary>
/// Instantiates every page view and window with the shared Pencil2.UI resources merged, in light
/// and dark, and lays them out at 1280x800. Catches renamed/missing StaticResource keys and
/// template faults at test time instead of at runtime.
/// </summary>
[Collection(WpfUiCollectionDefinition.Name)]
public sealed class ViewSmokeTests
{
    public static TheoryData<string> PageIds
    {
        get
        {
            TheoryData<string> data = [];
            foreach (PageViewEntry entry in PageRegistrations.All)
            {
                data.Add(entry.PageId);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(PageIds))]
    public void PageViewLoadsAndLaysOutInBothThemes(string pageId)
    {
        Type viewType = PageRegistrations.All.Single(e => e.PageId == pageId).ViewType;
        InBothThemes(() =>
        {
            var view = (FrameworkElement)Activator.CreateInstance(viewType)!;
            Layout(view);
        });
    }

    [Fact]
    public void DirectoryTitleAndYearStayAboveActionsWhenThePageNarrows()
    {
        InBothThemes(() =>
        {
            var view = new StudentsListView { DataContext = new YearBadgeState() };
            Layout(view, width: 600);

            var title = Assert.Single(FindVisualChildren<TextBlock>(view), text => text.Text == "لوائح التلاميذ");
            var year = Assert.Single(FindVisualChildren<TextBlock>(view), text => text.Text == "سنة البيانات: 2026/2027");
            var preview = Assert.Single(FindVisualChildren<Button>(view), button => Equals(button.Content, "معاينة PDF"));
            var import = Assert.Single(FindVisualChildren<Button>(view), button => Equals(button.Content, "استيراد"));
            double actionTop = preview.TranslatePoint(new Point(), view).Y;
            Assert.True(title.ActualWidth > 0 && year.ActualWidth > 0);
            Assert.True(preview.ActualHeight > 0 && import.ActualHeight > 0);
            Assert.True(title.TranslatePoint(new Point(0, title.ActualHeight), view).Y < actionTop);
            Assert.True(year.TranslatePoint(new Point(0, year.ActualHeight), view).Y < actionTop);

            Layout(view);
            Assert.Equal(Visibility.Visible, preview.Visibility);
            Assert.Equal(Visibility.Visible, import.Visibility);
        });
    }

    [Fact]
    public void DashboardGroupsRisksWithMovementAndStacksTheCardPairsWhenNarrow()
    {
        var age = new RiskCohort(RiskLevel.Critical, "المتجاوزون للسن / الأكثر تكراراً",
            "172 منهم ضمن السن الإلزامي", 217, 25) { IsAgeRisk = true };
        RiskCohort[] mobility =
        [
            new(RiskLevel.Critical, "المنقطعون عن الدراسة", "انقطاع", 0, 0),
            new(RiskLevel.Warning, "غير الملتحقين", "لم يباشروا الدراسة", 0, 0),
            new(RiskLevel.Monitor, "المغادرون", "انتقلوا إلى مؤسسة أخرى", 0, 0),
            new(RiskLevel.Stable, "الوافدون الجدد", "التحقوا بالمؤسسة", 0, 0),
        ];

        InBothThemes(() =>
        {
            var command = new CommunityToolkit.Mvvm.Input.RelayCommand<RiskCohort>(_ => { });
            var view = new DashboardView
            {
                DataContext = new DashboardHeaderState
                {
                    AgeRisk = age,
                    AgeRiskRateText = "24.7% من التلاميذ المسجلين",
                    MobilityRisks = mobility,
                    OpenAgeRiskStudentsCommand = command,
                },
            };
            Layout(view);

            var agePanel = Assert.Single(FindVisualChildren<ContentControl>(view), control => ReferenceEquals(control.Content, age));
            var mobilityList = Assert.Single(FindVisualChildren<ItemsControl>(view), list => ReferenceEquals(list.ItemsSource, mobility));
            var action = Assert.Single(FindVisualChildren<Button>(agePanel), button => Equals(button.Content, "عرض لائحة التلاميذ"));
            Assert.Same(age, action.CommandParameter);
            Assert.Same(command, action.Command);
            Assert.Equal(4, mobilityList.Items.Count);
            Assert.All(FindVisualChildren<TextBlock>(mobilityList).Where(text => text.Name == "MobilityNote"),
                text => Assert.Equal(Visibility.Collapsed, text.Visibility));

            var subjects = Assert.IsType<Border>(view.FindName("SubjectLoadCard"));
            var vigilance = Assert.IsType<Border>(view.FindName("VigilanceCard"));
            var ageChart = Assert.IsType<Border>(view.FindName("AgeChartCard"));
            var levels = Assert.IsType<Border>(view.FindName("LevelDistributionCard"));
            Assert.True(vigilance.IsAncestorOf(agePanel));
            Assert.True(vigilance.IsAncestorOf(mobilityList));
            Assert.DoesNotContain(FindVisualChildren<TextBlock>(view), text => text.Text == "مؤشر الخطر المركّب");
            Assert.Equal(2, Grid.GetColumn(vigilance));
            Assert.Equal(2, Grid.GetColumn(levels));
            Assert.True(subjects.ActualWidth > vigilance.ActualWidth);

            Layout(view, width: 600);

            Assert.Equal(1, Grid.GetRow(vigilance));
            Assert.Equal(1, Grid.GetRow(levels));
            Assert.Equal(subjects.ActualWidth, vigilance.ActualWidth, precision: 0);
            Assert.Equal(ageChart.ActualWidth, levels.ActualWidth, precision: 0);
            Assert.True(agePanel.TranslatePoint(new Point(0, agePanel.ActualHeight), view).Y
                < mobilityList.TranslatePoint(new Point(), view).Y);
        });
    }

    [Fact]
    public void DashboardFillsTheAvailableWidthAndReflowsCardsWhenResized()
    {
        InBothThemes(() =>
        {
            var view = new DashboardView { DataContext = new DashboardHeaderState() };
            var scaffold = Assert.IsType<PageScaffold>(view.Content);
            var cards = Assert.IsType<UniformGrid>(view.FindName("SummaryCards"));
            var levels = Assert.IsType<Border>(view.FindName("LevelDistributionCard"));

            // Logical widths after subtracting the expanded sidebar, then a collapsed sidebar.
            foreach ((int width, int columns, int pairRow) in new[]
            {
                (3592, 4, 0), (1672, 4, 0), (1288, 2, 0), (1118, 2, 0),
                (1032, 2, 1), (845, 2, 1), (600, 1, 1), (1474, 4, 0),
            })
            {
                Layout(view, width);
                Assert.Equal(width, scaffold.ActualWidth, 0);
                Assert.Equal(new Thickness(24), scaffold.Padding);
                Assert.Equal(columns, cards.Columns);
                Assert.Equal(pairRow, Grid.GetRow(levels));
                Assert.InRange(width - cards.ActualWidth, 48, 72);
            }
        });
    }

    [Theory]
    [InlineData(1400, false)]
    [InlineData(1000, true)]
    public void DashboardAdaptsHeaderWithLevelFiltersAndOmitsVigilanceInfoBar(double width, bool isCompact)
    {
        InBothThemes(() =>
        {
            var app = global::System.Windows.Application.Current;
            var view = new DashboardView { DataContext = new DashboardHeaderState() };
            var host = new Grid { FlowDirection = FlowDirection.LeftToRight, Children = { view } };
            Layout(host, width);

            Assert.Empty(FindVisualChildren<InfoBar>(view));
            Assert.DoesNotContain(FindVisualChildren<Button>(view), button => Equals(button.Content, "حسب المادة"));
            Assert.Contains(FindVisualChildren<TextBlock>(view), text =>
                text.ActualHeight > 0 && text.Text == "تجاوز السن القانوني: 3 تلميذ");

            PageScaffold scaffold = Assert.Single(FindVisualChildren<PageScaffold>(view));
            Assert.Null(scaffold.Filters);
            Assert.NotNull(scaffold.InlineFilters);
            Assert.Equal(isCompact, scaffold.IsCompact);

            var title = Assert.Single(FindVisualChildren<TextBlock>(view), text => text.Text == "مسار الطالب");
            var allLevels = Assert.IsType<ComboBox>(view.FindName("LevelSwitch"));
            Assert.Equal("all", allLevels.SelectedValue);
            Assert.True(scaffold.IsDashboard);
            Assert.Empty(scaffold.Badge);
            Assert.Empty(scaffold.Subtitle);
            Assert.Contains(FindVisualChildren<Button>(view), button => AutomationProperties.GetName(button) == "تصدير التقرير");
            Assert.True(allLevels.ActualWidth > 0 && allLevels.ActualHeight > 0);

            Rect titleBounds = title.TransformToAncestor(host).TransformBounds(new Rect(title.RenderSize));
            Rect filterBounds = allLevels.TransformToAncestor(host).TransformBounds(new Rect(allLevels.RenderSize));
            if (isCompact)
            {
                Assert.True(filterBounds.Top >= titleBounds.Bottom,
                    $"Expected level filters below the title at width {width}. Title: {titleBounds}, filters: {filterBounds}.");
            }
            else
            {
                Assert.True(filterBounds.Top < titleBounds.Bottom && titleBounds.Top < filterBounds.Bottom,
                    $"Expected level filters in the title row at width {width}. Title: {titleBounds}, filters: {filterBounds}.");
                Assert.True(filterBounds.Right <= titleBounds.Left,
                    $"Expected level filters to the visual left of the title. Title: {titleBounds}, filters: {filterBounds}.");
            }

            var crowdingChips = FindVisualChildren<Border>(view).Where(b => b.Name == "CrowdingChip").ToList();
            Assert.Equal(2, crowdingChips.Count);
            Assert.All(crowdingChips, chip =>
            {
                Assert.Equal(new Thickness(0), chip.BorderThickness);
                Assert.Same(app.FindResource("Pencil.DangerSoft"), chip.Background);
                var crowdingText = Assert.Single(FindVisualChildren<TextBlock>(chip));
                Assert.Same(app.FindResource("Pencil.Danger"), crowdingText.Foreground);
            });
        });
    }

    [Theory]
    [InlineData(759, true)]
    [InlineData(760, false)]
    [InlineData(900, false)]
    public void InlineHeaderReservesRoomForFiltersAndActions(double width, bool isCompact)
    {
        InBothThemes(() =>
        {
            var filters = new WrapPanel();
            filters.Children.Add(new Button { Width = 145, Content = "جميع المستويات" });
            filters.Children.Add(new Button { Width = 145, Content = "المستوى الأولى إعدادي مسار دولي" });
            var refresh = new Button { Width = 100, Content = "تحديث" };
            var scaffold = new PageScaffold
            {
                FlowDirection = FlowDirection.RightToLeft,
                Title = "مسار الطالب",
                Subtitle = string.Join(' ', Enumerable.Repeat("توزيع المتعلمين على المستويات الدراسية", 12)),
                InlineFilters = filters,
                Actions = refresh,
            };
            var window = new Window
            {
                Content = scaffold,
                Width = width,
                Height = 800,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
            };

            try
            {
                window.Show();
                window.UpdateLayout();

                Assert.Equal(isCompact, scaffold.IsCompact);
                Assert.True(filters.ActualWidth >= 290, $"Filters got {filters.ActualWidth:0.#} px at {width} px.");
                Assert.Equal(100, refresh.ActualWidth);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void WideArabicPageHeaderPlacesPdfBetweenImportAndTitle()
    {
        InBothThemes(() =>
        {
            var resources = global::System.Windows.Application.Current;
            var preview = new Button { Style = (Style)resources.FindResource("Ui.Button.PreviewPdf") };
            var import = new Button { Style = (Style)resources.FindResource("Ui.Button.ImportData") };
            var actions = new WrapPanel { Children = { preview, import } };
            var scaffold = new PageScaffold
            {
                Title = "لوائح التلاميذ",
                FlowDirection = FlowDirection.RightToLeft,
                Actions = actions,
            };
            var host = new Grid { FlowDirection = FlowDirection.LeftToRight, Children = { scaffold } };
            Layout(host);

            var title = Assert.Single(FindVisualChildren<TextBlock>(scaffold),
                text => AutomationProperties.GetHeadingLevel(text) == AutomationHeadingLevel.Level1);
            Rect titleBounds = title.TransformToAncestor(host).TransformBounds(new Rect(title.RenderSize));
            Rect previewBounds = preview.TransformToAncestor(host).TransformBounds(new Rect(preview.RenderSize));
            Rect importBounds = import.TransformToAncestor(host).TransformBounds(new Rect(import.RenderSize));
            Assert.True(importBounds.Width > 0 && previewBounds.Width > 0 && titleBounds.Width > 0);
            Assert.True(importBounds.Right <= previewBounds.Left + 0.1,
                $"Import {importBounds}, preview {previewBounds}, title {titleBounds}");
            Assert.True(previewBounds.Right < titleBounds.Left,
                $"Preview {previewBounds}, title {titleBounds}");
        });
    }

    [Fact]
    public void DetailDrawerDisablesBackgroundAndRestoresOpenerFocus()
    {
        InBothThemes(() =>
        {
            var opener = new Button { Content = "Open details" };
            var drawer = new DetailDrawer { Content = opener, DrawerContent = new TextBox() };
            var window = new Window
            {
                Content = drawer,
                Width = 360,
                Height = 260,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
            };

            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.True(opener.Focus());

                drawer.IsOpen = true;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

                Assert.False(opener.IsEnabled);
                var close = Assert.IsType<Button>(drawer.Template.FindName("PART_Close", drawer));
                Assert.Same(close, Keyboard.FocusedElement);
                close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

                Assert.True(opener.IsEnabled);
                Assert.Same(opener, Keyboard.FocusedElement);
            }
            finally
            {
                window.Close();
            }
        });
    }

    /// <summary>
    /// Lays every page out bound to its real view-model from the production container.
    /// Without a DataContext no binding attaches, so binding faults (e.g. a TwoWay-by-default
    /// ProgressBar.Value bound to a read-only property) would only surface at runtime.
    /// </summary>
    [Theory]
    [MemberData(nameof(PageIds))]
    public void PageViewBindsToItsViewModel(string pageId)
    {
        PageViewEntry entry = PageRegistrations.All.Single(e => e.PageId == pageId);
        using TestHost host = new();
        WpfTestApp.Run(() =>
        {
            // Some command CanExecute checks read the signed-in actor while binding.
            host.Services.GetRequiredService<SessionContext>()
                .SignIn(new SessionUser(1, "admin", null, WellKnownRoles.Directeur));
            object viewModel = ActivatorUtilities.GetServiceOrCreateInstance(host.Services, entry.ViewModelType);
            FrameworkElement? view = null;
            try
            {
                view = (FrameworkElement)Activator.CreateInstance(entry.ViewType)!;
                view.DataContext = viewModel;
                Layout(view);
            }
            finally
            {
                // Detach before dispose on the owning dispatcher: the view's
                // buttons re-query CanExecute on PropertyChanged, and the host
                // teardown disposes the container off this thread.
                if (view is not null)
                {
                    view.DataContext = null;
                }

                (viewModel as IDisposable)?.Dispose();
            }
        });
    }

    [Fact]
    public void TeacherImportShowsOneCenteredCommitActionAndKeepsWarningsCollapsed()
    {
        WpfTestApp.Run(() =>
        {
            using TestHost host = new();
            host.Services.GetRequiredService<SessionContext>()
                .SignIn(new SessionUser(1, "admin", null, WellKnownRoles.Directeur));
            using var vm = ActivatorUtilities.GetServiceOrCreateInstance<ImportCenterViewModel>(host.Services);
            vm.SetNavigationParameter(ImportKind.PprTeachers);
            var view = new ImportCenterView { DataContext = vm };
            Layout(view, 900);
            Assert.True(Assert.IsType<Button>(view.FindName("PickImportFileButton")).ActualHeight >= 50);
            vm.SetPreviewForTesting(new ImportReviewReport(ImportKind.PprTeachers, "PPR.xlsx", 42, 42, [], [], true)
            {
                Warnings = [new RowReject(-1, ImportErrorCodes.InstitutionCodeMismatch, "OTHER")]
            });
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Layout(view, 900);
            var section = Assert.IsType<ContentControl>(view.FindName("ReviewSection"));
            Button commit = Assert.Single(FindVisualChildren<Button>(section), button => button.Command == vm.CommitCommand);
            Assert.Equal(HorizontalAlignment.Center, commit.HorizontalAlignment);
            Assert.True(commit.ActualHeight >= 50);
            Assert.False(commit.IsEnabled);
            Assert.All(FindVisualChildren<Expander>(section), panel => Assert.False(panel.IsExpanded));
        });
    }

    [Fact]
    public void RosterReviewKeepsConfirmationVisibleAndExpandsOnlyRejectedRows()
    {
        WpfTestApp.Run(() =>
        {
            using TestHost host = new();
            host.Services.GetRequiredService<SessionContext>()
                .SignIn(new SessionUser(1, "admin", null, WellKnownRoles.Directeur));
            using var vm = ActivatorUtilities.GetServiceOrCreateInstance<ImportCenterViewModel>(host.Services);
            vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.MassarStudents);
            var review = new ImportReviewReport(ImportKind.MassarStudents, "ListEleve.xlsx", 811, 811, [], [], true)
            {
                StudentCoverage = new StudentRosterCoverage([], ["1AC-1", "1AC-2"]),
                Warnings = [new RowReject(-1, ImportErrorCodes.InstitutionCodeMismatch, "OTHER")]
            };
            var view = new ImportCenterView { DataContext = vm };
            vm.SelectCardCommand.Execute(vm.SelectedCard);

            Assert.True(vm.IsImportDialogOpen);
            Layout(view, 900);
            Assert.True(Assert.IsType<Button>(view.FindName("PickImportFileButton")).ActualHeight >= 50);
            vm.SetPreviewForTesting(review);
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Layout(view, 900);
            var picker = Assert.IsType<ContentControl>(view.FindName("FileDropZone"));
            var section = Assert.IsType<ContentControl>(view.FindName("ReviewSection"));
            Assert.True(vm.IsImportDialogOpen);
            Assert.Equal(Visibility.Collapsed, picker.Visibility);
            Assert.Contains(FindVisualChildren<CheckBox>(section), box => box.ActualHeight > 0);
            Assert.All(FindVisualChildren<Expander>(section), panel => Assert.False(panel.IsExpanded));

            Assert.Contains("1AC-2", vm.RosterSections);
            vm.ResetImportCommand.Execute(null);
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Layout(view, 900);
            Assert.Equal(Visibility.Visible, picker.Visibility);
            vm.SetPreviewForTesting(review with { Rejects = [new RowReject(2, "INVALID", "Invalid row")] });
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Layout(view, 900);
            Assert.True(vm.IsImportDialogOpen);
            Assert.Contains(FindVisualChildren<Expander>(section), panel => panel.IsExpanded);
            vm.CloseImportCommand.Execute(null);
            Assert.False(vm.IsImportDialogOpen);
        });
    }

    [Fact]
    public void ImportCenterHistoryKindHeaderUsesLocalizedViewModelText()
    {
        using TestHost host = new();
        WpfTestApp.Run(() => AssertImportCenterHeaderUsesViewModelText(host));
    }

    [Fact]
    public void ImportCenterDetailPanelsAreCreatedOnlyWhileNeeded()
    {
        WpfTestApp.Run(() =>
        {
            ImportSectionsState state = new();
            ImportCenterView view = new() { DataContext = state };
            ContentControl[] sections =
            [
                Assert.IsType<ContentControl>(view.FindName("GradesBatchSection")),
                Assert.IsType<ContentControl>(view.FindName("AbsencesBatchSection")),
                Assert.IsType<ContentControl>(view.FindName("ReviewSection")),
                Assert.IsType<ContentControl>(view.FindName("FetMappingSection")),
                Assert.IsType<ContentControl>(view.FindName("DepartedStudentsSection")),
                Assert.IsType<ContentControl>(view.FindName("RecentImportsSection"))
            ];

            Layout(view);
            Assert.All(sections, section => Assert.Null(section.ContentTemplate));

            state.SetVisible(true);
            Layout(view);
            Assert.All(sections, section =>
            {
                Assert.Same(state, section.Content);
                Assert.NotNull(section.ContentTemplate);
                Assert.NotEmpty(FindVisualChildren<Border>(section));
            });

            state.SetVisible(false);
            Layout(view);
            Assert.All(sections, section => Assert.Null(section.ContentTemplate));
        });
    }

    [Fact]
    public void ImportCenterTeacherMappingRevealsSourceClassesAndKeepsTheChoiceEditable()
    {
        InBothThemes(() =>
        {
            var teacher = new FetTeacherMappingItem(
                new FetUnresolvedTeacher(
                    "teacher-1", "أحمد العلمي", "unmatched", ["الرياضيات"], ["1APIC-1 G2", "1APIC-2"],
                    [new FetTeacherCandidate(7, "محمد الإدريسي", "الرياضيات", "suggested", null, "MATH")],
                    [new FetSubjectOption("MATH", "الرياضيات", 2)]),
                new ResxLocalizer());
            var view = new ImportCenterView
            {
                DataContext = new { IsMappingPanelVisible = true, IsStep2Active = true, FetMappings = new[] { teacher } },
            };

            Layout(view);
            var mapping = Assert.IsType<ContentControl>(view.FindName("FetMappingSection"));
            Expander details = Assert.Single(FindVisualChildren<Expander>(mapping),
                expander => expander.Header is TextBlock heading && heading.Text == teacher.SourceClassesHeading);
            Assert.False(details.IsExpanded);

            details.IsExpanded = true;
            Layout(view);
            Assert.Contains(FindVisualChildren<TextBlock>(details),
                text => text.Text == teacher.SourceClassesText && text.ActualHeight > 0);

            ComboBox choice = Assert.Single(FindVisualChildren<ComboBox>(mapping),
                candidate => AutomationProperties.GetName(candidate) == teacher.AutomationName);
            choice.SetCurrentValue(ComboBox.SelectedValueProperty, 7);
            Assert.Equal(7, teacher.SelectedTeacherId);
        });
    }

    [Fact]
    public void ShellWindowLoadsInBothThemes() =>
        InBothThemes(() => ShowAndClose(new ShellWindow()));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShellSidebarMarksTheActiveDestinationInBothLayouts(bool collapsed)
    {
        InBothThemes(() =>
        {
            var studentList = new SidebarItem("students-list", "لائحة التلاميذ") { IsActive = true };
            var students = new SidebarGroup("students", Icons.People, "تدبير التلاميذ", "التلاميذ", [studentList])
            {
                IsExpanded = true,
                HasActive = true,
            };
            var window = new ShellWindow
            {
                DataContext = new
                {
                    Groups = new[] { students },
                    IsSidebarCollapsed = collapsed,
                    SidebarWidth = collapsed ? ShellViewModel.SidebarCollapsedWidth : ShellViewModel.SidebarExpandedWidth,
                },
                ShowInTaskbar = false,
            };
            try
            {
                window.Show();
                window.UpdateLayout();

                Button section = Assert.Single(FindVisualChildren<Button>(window),
                    button => AutomationProperties.GetName(button) == students.Title);
                Button destination = collapsed
                    ? section
                    : Assert.Single(FindVisualChildren<Button>(window),
                        button => AutomationProperties.GetName(button) == studentList.Title);

                Assert.Equal(collapsed, Selection.GetIsSelected(section));
                Assert.True(Selection.GetIsSelected(destination));
                var marker = Assert.IsType<System.Windows.Shapes.Rectangle>(
                    destination.Template.FindName("ActiveMarker", destination));
                Assert.Equal(Visibility.Visible, marker.Visibility);
                var label = Assert.Single(FindVisualChildren<TextBlock>(destination),
                    text => text.Text == (collapsed ? students.ShortTitle : studentList.Title));
                Assert.Same(destination.Foreground, label.Foreground);
                Assert.NotNull(destination.FocusVisualStyle);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void PdfPreviewActionsUseTheStandardControlHeight() =>
        InBothThemes(() =>
        {
            var metadata = new PdfDocumentMetadata
            {
                Kind = "sizing-check", Title = "معاينة الوثيقة", SchoolYear = "2026/2027",
                Context = "اختبار قياسات الأزرار", CapturedAt = DateTimeOffset.UnixEpoch, SuggestedFileName = "preview.pdf",
            };
            var window = new Window
            {
                Width = 1280, Height = 800, ShowInTaskbar = false,
                Style = (Style)global::System.Windows.Application.Current.FindResource("Ui.Window"),
            };
            using var view = new PdfPreviewView(new PdfPreviewRequest(metadata, Document.Create(_ => { }), new PdfInputSize()), window, _ => { });
            window.Content = view;
            try
            {
                var retry = Assert.IsType<Button>(view.FindName("RetryButton"));
                retry.Visibility = Visibility.Visible;
                window.Show();
                window.UpdateLayout();
                Button[] actions =
                [
                    Assert.IsType<Button>(view.FindName("SaveButton")),
                    Assert.IsType<Button>(view.FindName("ReturnButton")),
                    retry,
                ];
                Assert.All(actions, button => Assert.Equal((double)window.FindResource("Pencil.ControlHeight"), button.ActualHeight, 1));
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void DatePickerMatchesTheInputHeightAndKeepsCalendarSelectionWorking() =>
        InBothThemes(() =>
        {
            var date = new DatePicker { SelectedDate = new DateTime(2026, 11, 15), Width = 160, VerticalAlignment = VerticalAlignment.Top };
            var input = new TextBox { Text = "2026-11-15", Width = 160, VerticalAlignment = VerticalAlignment.Top };
            var controls = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            controls.Children.Add(date);
            controls.Children.Add(input);
            var window = new Window
            {
                Content = controls, Width = 500, Height = 200, ShowInTaskbar = false,
                Style = (Style)global::System.Windows.Application.Current.FindResource("Ui.Window"),
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.True(Math.Abs(date.ActualHeight - input.ActualHeight) < 1,
                    $"Date picker height is {date.ActualHeight:0.#}; adjacent input height is {input.ActualHeight:0.#}.");
                Assert.Single(FindVisualChildren<TextBlock>(date), glyph => glyph.Text == Icons.Calendar);
                date.IsDropDownOpen = true;
                window.UpdateLayout();
                var popup = Assert.IsType<Popup>(date.Template.FindName("PART_Popup", date));
                Assert.True(popup.IsOpen);
                var calendar = Assert.IsType<Calendar>(popup.Child);
                calendar.SelectedDate = new DateTime(2026, 11, 16);
                Assert.Equal(calendar.SelectedDate, date.SelectedDate);
                date.IsDropDownOpen = false;
                date.SelectedDate = null;
                window.UpdateLayout();
                var dateText = Assert.IsType<DatePickerTextBox>(date.Template.FindName("PART_TextBox", date));
                var watermark = Assert.IsType<ContentControl>(dateText.Template.FindName("PART_Watermark", dateText));
                Assert.Equal(Visibility.Visible, watermark.Visibility);
                Assert.False(string.IsNullOrWhiteSpace(watermark.Content?.ToString()));
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void DashboardFilterPillsMatchTheToolbarActionHeight() =>
        InBothThemes(() =>
        {
            var app = global::System.Windows.Application.Current;
            var toolbar = new Button { Content = "تحديث", Style = (Style)app.FindResource("Ui.Button.Toolbar") };
            var filter = new Button { Content = "جميع المستويات", Style = (Style)app.FindResource("Ui.Button.FilterPill") };
            foreach (Button button in new[] { toolbar, filter })
            {
                button.SetResourceReference(Control.FontFamilyProperty, "Pencil.FontMain");
                button.SetResourceReference(Control.FontSizeProperty, "Pencil.FontSize.Body");
                button.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                button.Arrange(new Rect(button.DesiredSize));
            }
            Assert.Equal(toolbar.ActualHeight, filter.ActualHeight, 1);
        });

    [Fact]
    public void SearchFieldKeepsItsHeightWhenTheClearIconAppears() =>
        InBothThemes(() =>
        {
            var search = new SearchBox { Width = 240, VerticalAlignment = VerticalAlignment.Top };
            var input = new TextBox { Width = 160, VerticalAlignment = VerticalAlignment.Top };
            var controls = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            controls.Children.Add(search);
            controls.Children.Add(input);
            var window = new Window
            {
                Content = controls,
                Width = 500,
                Height = 200,
                ShowInTaskbar = false,
                Style = (Style)global::System.Windows.Application.Current.FindResource("Ui.Window"),
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                double emptyHeight = search.ActualHeight;
                var inner = Assert.IsAssignableFrom<TextBox>(search.Template.FindName("PART_Input", search));
                inner.Text = "بحث التلاميذ";
                window.UpdateLayout();
                var clear = Assert.IsType<Button>(search.Template.FindName("PART_Clear", search));
                Assert.Equal(Visibility.Visible, clear.Visibility);
                Assert.True(Math.Abs(search.ActualHeight - emptyHeight) < 1,
                    $"Search height grew from {emptyHeight:0.#} to {search.ActualHeight:0.#} when its clear icon appeared.");
                Assert.Equal(input.ActualHeight, search.ActualHeight, 1);
                clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, clear.Visibility);
                Assert.Equal(emptyHeight, search.ActualHeight, 1);
            }
            finally
            {
                window.Close();
            }
        });

    [Theory]
    [InlineData(0, "الأستاذ المختار", 1280)]
    [InlineData(1, "القسم المختار", 1280)]
    [InlineData(2, "القاعة المختارة", 1280)]
    [InlineData(0, "الأستاذ المختار", 720)]
    public void TimetableShowsTheGridBeforeSchoolAlertsAndKeepsItVisibleWhenOpeningLocalAlerts(
        int tabIndex, string resourceName, double width) =>
        InBothThemes(() =>
        {
            var view = new TimetableView
            {
                DataContext = new TimetableSummaryState { ActiveTabIndex = tabIndex },
            };
            var window = new Window
            {
                Content = view,
                Width = width,
                Height = 800,
                ShowInTaskbar = false,
                Style = (Style)global::System.Windows.Application.Current.FindResource("Ui.Window"),
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                var picker = Assert.Single(FindVisualChildren<LookupPicker>(view));
                Assert.Single(FindVisualChildren<Button>(view), button => button.IsVisible && Equals(button.Content, "استيراد"));
                Assert.Single(FindVisualChildren<Button>(view), button => button.IsVisible && Equals(button.Content, "معاينة PDF"));
                var heading = Assert.Single(FindVisualChildren<TextBlock>(view), text =>
                    text.Text == resourceName && AutomationProperties.GetHeadingLevel(text) == AutomationHeadingLevel.Level2);
                var grid = Assert.Single(FindVisualChildren<WeeklyTimetableGrid>(view));
                var schoolAlerts = Assert.Single(FindVisualChildren<TextBlock>(view), text => text.Text == "تنبيهات المؤسسة");
                var toggle = Assert.Single(FindVisualChildren<ToggleButton>(view),
                    button => AutomationProperties.GetName(button) == "تنبيهات هذا الجدول");
                Assert.Contains(FindVisualChildren<TextBlock>(toggle), text => text.Text == "تعارضات هذا الجدول (1)");

                Assert.True(picker.TranslatePoint(new Point(), view).Y < heading.TranslatePoint(new Point(), view).Y);
                Assert.True(heading.TranslatePoint(new Point(), view).Y < grid.TranslatePoint(new Point(), view).Y);
                Assert.True(toggle.PointToScreen(new Point()).X < heading.PointToScreen(new Point()).X);
                Assert.True(grid.TranslatePoint(new Point(), view).Y + grid.ActualHeight <= schoolAlerts.TranslatePoint(new Point(), view).Y);
                Assert.DoesNotContain(FindVisualChildren<ListView>(view), list => list.IsVisible);

                toggle.IsChecked = true;
                window.UpdateLayout();
                var alerts = Assert.Single(FindVisualChildren<ListView>(view), list => list.IsVisible);
                Assert.Equal("تنبيهات هذا الجدول", AutomationProperties.GetName(alerts));
                Assert.True(grid.IsVisible && grid.ActualWidth > 0);
            }
            finally
            {
                window.Close();
            }
        });

    [Theory]
    [InlineData(1280)]
    [InlineData(2000)]
    public void ShellIconButtonsMatchTheAdjacentInputHeight(double width) =>
        InBothThemes(() =>
        {
            var window = new ShellWindow { Width = width, ShowInTaskbar = false };
            try
            {
                window.Show();
                window.UpdateLayout();
                var yearSwitch = Assert.IsType<ComboBox>(window.FindName("SchoolYearSwitch"));
                Button themeButton = Assert.Single(FindVisualChildren<Button>(window),
                    button => Equals(button.ToolTip, UiText.ThemeTooltip));
                Button menuButton = Assert.Single(FindVisualChildren<Button>(window),
                    button => button.Content is TextBlock { Text: Icons.Menu });
                foreach (Button button in new[] { themeButton, menuButton })
                {
                    Assert.True(Math.Abs(button.ActualHeight - yearSwitch.ActualHeight) < 1,
                        $"Icon button is {button.ActualWidth:0.#}x{button.ActualHeight:0.#}; adjacent input height is {yearSwitch.ActualHeight:0.#}.");
                    Assert.Equal(button.ActualHeight, button.ActualWidth, 1);
                }
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void UnlockWindowLoadsInBothThemes() =>
        InBothThemes(() => ShowAndClose(new UnlockWindow(null)));

    [Fact]
    public void StudentCardDialogLoadsInBothThemes() =>
        InBothThemes(() => ShowAndClose(new StudentCardDialog()));

    [Fact]
    public void LoginWindowLoadsInBothThemes()
    {
        using TestHost host = new();
        InBothThemes(() => ShowAndClose(new LoginWindow(
            host.Services.GetRequiredService<LoginService>(),
            host.Services.GetRequiredService<ICommandErrorSink>())));
    }

    [Fact]
    public void SetupWindowLoadsInBothThemes()
    {
        using TestHost host = new();
        InBothThemes(() => ShowAndClose(new SetupWindow(
            ActivatorUtilities.CreateInstance<SetupViewModel>(host.Services))));
    }

    [Fact]
    public void GalleryWindowLoadsInBothThemes() =>
        InBothThemes(themes => ShowAndClose(new GalleryWindow(themes)));

    [Fact]
    public void TeacherDetailViewLoadsInBothThemes() =>
        InBothThemes(() => Layout(new TeacherDetailView()));

    [Fact]
    public void ExamsAndGradesYearContextsStayGlossaryAware()
    {
        InBothThemes(() =>
        {
            var yearState = new YearBadgeState();
            var exams = new ExamsRoomsView { DataContext = yearState };
            Layout(exams);
            PageScaffold examsScaffold = Assert.Single(FindVisualChildren<PageScaffold>(exams));
            Assert.Equal("سنة الجلسة: 2026/2027", examsScaffold.Badge);

            var grades = new GradesResultsView { DataContext = yearState };
            Layout(grades);
            PageScaffold gradesScaffold = Assert.Single(FindVisualChildren<PageScaffold>(grades));
            Assert.Equal("سنة البيانات: 2026/2027", gradesScaffold.Badge);
            Assert.Contains(
                FindVisualChildren<TextBlock>(grades),
                text => text.Text == yearState.ExportStatusLabel);
        });
    }

    [Fact]
    public void TeacherWorkspaceViewLoadsInBothThemes() =>
        InBothThemes(() => Layout(new TeacherWorkspaceView()));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GradesResultsRendersTheMassarStatusBanner(bool isError)
    {
        InBothThemes(() =>
        {
            const string message = "حالة المقارنة مع مسار";
            var view = new GradesResultsView
            {
                DataContext = new MassarBannerState(message, isError),
            };
            Layout(view);

            InfoBar banner = Assert.Single(FindVisualChildren<InfoBar>(view),
                candidate => candidate.Visibility == Visibility.Visible && candidate.Message == message);
            Assert.Equal("المقارنة مع مسار", banner.Title);
        });
    }

    private sealed record MassarBannerState(string MassarComparisonStatusMessage, bool MassarComparisonHasError)
    {
        public bool HasMassarComparisonInformationMessage => !MassarComparisonHasError;
    }

    [Fact]
    public void TeacherEditorViewLoadsInBothThemes() =>
        InBothThemes(() => Layout(new TeacherEditorView()));

    [Fact]
    public void UnresolvedWorklistViewLoadsInBothThemes() =>
        InBothThemes(() => Layout(new UnresolvedWorklistView()));

    [Fact]
    public void DialogWindowLoadsInBothThemes() =>
        InBothThemes(() => ShowAndClose(new DialogWindow()));

    [Fact]
    public void TimetableTeacherEditDialogLoadsInBothThemes()
    {
        var workspace = new TimetableWorkspace(new TimetableValidator(), "2026/2027", "qualifiant");
        workspace.Initialize(new TimetableDocument(), 1, "generation");

        InBothThemes(() =>
        {
            var viewModel = new TimetableTeacherEditViewModel(workspace, "T1", referenceRooms: ["R1"]);
            var dialog = new TimetableTeacherEditDialog
            {
                DataContext = viewModel,
                ShowInTaskbar = false,
            };
            dialog.Show();
            try
            {
                dialog.UpdateLayout();

                ComboBox roomCombo = Assert.Single(
                    FindVisualChildren<ComboBox>(dialog),
                    cb => string.Equals(
                        cb.GetBindingExpression(ItemsControl.ItemsSourceProperty)?.ParentBinding.Path.Path,
                        nameof(TimetableTeacherEditViewModel.AvailableRooms),
                        StringComparison.Ordinal));
                Assert.True(roomCombo.IsEnabled);

                viewModel.IsNewRoom = true;
                Assert.False(roomCombo.IsEnabled);

                Button cancelButton = Assert.Single(
                    FindVisualChildren<Button>(dialog),
                    b => b.IsCancel);
                Assert.Same(
                    global::System.Windows.Application.Current.FindResource("Ui.Button.Secondary"),
                    cancelButton.Style);
            }
            finally
            {
                dialog.DataContext = null;
                dialog.Close();
            }
        });
    }

    [Fact]
    public void KeyDynamicResourcesResolveInBothThemes()
    {
        string[] requiredKeys =
        [
            // Color tokens
            "Pencil.Background",
            "Pencil.Surface",
            "Pencil.SurfaceAlt",
            "Pencil.TextMain",
            "Pencil.TextMuted",
            "Pencil.TextLight",
            "Pencil.Primary",
            "Pencil.PrimaryMist",
            "Pencil.Border",
            "Pencil.BorderStrong",
            "Pencil.FocusRing",
            "Pencil.Overlay",
            "Pencil.Sidebar",
            "Pencil.Danger",
            "Pencil.DangerSoft",
            "Pencil.Success",
            "Pencil.SuccessSoft",
            "Pencil.Warning",
            "Pencil.WarningSoft",
            "Pencil.Info",
            "Pencil.InfoSoft",
            "Pencil.OnPrimary",

            // Metric and typography tokens
            "Pencil.RadiusSm",
            "Pencil.RadiusMd",
            "Pencil.RadiusPill",
            "Pencil.FontSize.Caption",
            "Pencil.FontSize.Body",
            "Pencil.FontSize.Subtitle",
            "Pencil.FontSize.Title",
            "Pencil.FontSize.Display",
            "Pencil.ControlHeight",
            "Pencil.ControlHeightInline",
            "Pencil.ControlHeightCompact",
            "Pencil.ControlHeightLarge",
            "Pencil.RowHeight",
            "Pencil.RowHeightComfortable",
            "Pencil.PagePadding",
            "Pencil.CardPadding",
            "Pencil.StackGap",
            "Pencil.InlineGap",
            "Pencil.FontMain",
            "Pencil.FontDisplay",
            "Pencil.FontIcons",
            "Pencil.IconSize.Sort",
            "Pencil.IconSize.Small",
            "Pencil.IconSize.Default",
            "Pencil.IconSize.Accent",
            "Pencil.IconSize.Empty",
            "Pencil.IconSize.Hero",

            // Typography styles
            "Ui.Text.Body",
            "Ui.Text.BodyStrong",
            "Ui.Text.Title",
            "Ui.Text.Subtitle",
            "Ui.Text.Caption",
            "Ui.Text.Label",
            "Ui.Text.Muted",
            "Ui.Text.Display",
            "Ui.Icon",

            // Component and layout styles
            "Ui.Window",
            "Ui.PageScaffold",
            "Ui.StateView",
            "Ui.Button",
            "Ui.Button.Primary",
            "Ui.Button.Secondary",
            "Ui.Button.Danger",
            "Ui.Button.Ghost",
            "Ui.Button.Toolbar",
            "Ui.Button.Icon",
            "Ui.Button.Icon.Inline",
            "Ui.Card",
            "Ui.Card.Interactive",
            "Ui.Card.Tile",
            "Ui.Chip",
            "Ui.Chip.Primary",
            "Ui.Chip.Success",
            "Ui.Chip.Warning",
            "Ui.Chip.Danger",
            "Ui.Chip.Neutral",
        ];

        InBothThemes(() =>
        {
            var app = global::System.Windows.Application.Current;
            Assert.NotNull(app);
            foreach (string key in requiredKeys)
            {
                object? resource = app.TryFindResource(key);
                Assert.True(resource is not null, $"Key dynamic resource '{key}' failed to resolve.");
            }
        });
    }

    [Fact]
    public void ShellWindowDynamicResourcesResolveInBothThemes()
    {
        InBothThemes(() =>
        {
            var window = new ShellWindow();
            Assert.NotNull(window.Background);
            string shellXaml = File.ReadAllText(Path.Combine(SolutionPaths.Root, "src", "Pencil2.App", "Shell", "ShellWindow.xaml"));
            var matches = System.Text.RegularExpressions.Regex.Matches(shellXaml, @"DynamicResource\s+([A-Za-z0-9_.]+)");
            foreach (System.Text.RegularExpressions.Match match in matches)
            {
                string key = match.Groups[1].Value;
                object? resource = window.TryFindResource(key);
                Assert.True(resource is not null, $"ShellWindow dynamic resource '{key}' failed to resolve.");
            }
            ShowAndClose(window);
        });
    }

    private static void InBothThemes(Action body) => InBothThemes(_ => body());

    private static void InBothThemes(Action<ThemeManager> body)
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-smoke-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            WpfTestApp.Run(() =>
            {
                var themes = new ThemeManager(path);
                try
                {
                    foreach (AppTheme theme in new[] { AppTheme.Light, AppTheme.Dark })
                    {
                        themes.SetTheme(theme);
                        body(themes);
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
            File.Delete(path);
        }
    }

    private static void Layout(FrameworkElement element, double width = 1280)
    {
        element.Measure(new Size(width, 800));
        element.Arrange(new Rect(0, 0, width, 800));
        element.UpdateLayout();
    }

    private sealed class YearBadgeState
    {
        public string SchoolYear { get; init; } = "2026/2027";
        public string ExportStatusLabel { get; init; } = "التصدير الرسمي: متاح";
        public bool ShowImport { get; init; } = true;
    }

    private sealed class DashboardHeaderState
    {
        public string SchoolYear { get; init; } = "2026/2027";
        public bool IsLoading { get; init; }
        public string? ErrorMessage { get; init; }
        public bool HasOverAgeStudents { get; init; } = true;
        public string OverAgeBadgeText { get; init; } = "تجاوز السن القانوني: 3 تلميذ";
        public string? LevelFilter { get; set; } = "all";
        public IReadOnlyList<DashboardLevelOption> LevelOptions { get; } = [new("all", "جميع المستويات")];
        public bool IsAllLevelsSelected { get; init; } = true;
        public bool HasRatioData { get; init; }
        public bool HasAgeData { get; init; }
        public RiskCohort? AgeRisk { get; init; }
        public string AgeRiskRateText { get; init; } = string.Empty;
        public IReadOnlyList<RiskCohort> MobilityRisks { get; init; } = [];
        public string MobilityStatusText { get; init; } = "لا توجد حالات مسجلة هذا الموسم";
        public bool AreAllRisksZero { get; init; }
        public bool ShowZeroRiskDetails { get; init; }
        public string ZeroRisksToggleText { get; init; } = "عرض التفاصيل";
        public ICommand? ToggleExpandZeroRiskCardsCommand { get; init; }
        public ICommand? OpenAgeRiskStudentsCommand { get; init; }
        public string SubjectCardTitle { get; init; } = "نسبة الطلاب لكل معلم";
        public string SubjectCardSubtitle { get; init; } = "توزيع الكثافة الطلابية لكل أستاذ حسب التخصصات التربوية";
        public IReadOnlyList<LevelBreakdownItem> Levels { get; } =
        [
            new("1", "المستوى الأولى إعدادي مسار دولي", "10 أقسام", 375, 43, "(43% من الإجمالي)", "معدل 37.5 تلميذ/قسم", "226 ذكور • 149 إناث", false)
            {
                CrowdingBadgeText = "معدل 37.5 تلميذ/قسم (اكتظاظ مرتفع)",
                CrowdingLevel = RiskLevel.Critical,
            },
            new("2", "المستوى الثانية إعدادي مسار دولي", "7 أقسام", 284, 32, "(32% من الإجمالي)", "معدل 40.6 تلميذ/قسم", "140 ذكور • 144 إناث", false)
            {
                CrowdingBadgeText = "معدل 40.6 تلميذ/قسم (اكتظاظ مرتفع)",
                CrowdingLevel = RiskLevel.Critical,
            },
        ];
    }

    private sealed class TimetableSummaryState
    {
        public bool IsEmpty { get; init; }
        public bool IsBusy { get; init; }
        public int ActiveTabIndex { get; set; }
        public TeacherLookupItem SelectedTeacher { get; set; } = new("T1", "الأستاذ المختار", "الأستاذ المختار");
        public IReadOnlyList<TeacherLookupItem> TeacherOptions => [SelectedTeacher];
        public string SelectedClass { get; set; } = "القسم المختار";
        public IReadOnlyList<string> ClassOptions => [SelectedClass];
        public bool HasSelectedClass => !string.IsNullOrWhiteSpace(SelectedClass);
        public string SelectedRoom { get; set; } = "القاعة المختارة";
        public IReadOnlyList<string> RoomOptions => [SelectedRoom];
        public IReadOnlyList<TimetableIssueItem> SelectedResourceIssues { get; } =
            [new() { Category = TimetableIssueCategory.SchedulingClash, Title = "تداخل حصتين" }];
        public bool HasSelectedResourceIssues => SelectedResourceIssues.Count > 0;
        public int SelectedResourceClashCount => SelectedResourceIssues.Count(issue => issue.Category == TimetableIssueCategory.SchedulingClash);
        public bool RoomHasConflicts { get; init; } = true;
        public int TeacherWeeklyHours { get; init; } = 18;
        public int TeacherTotalLessons { get; init; } = 18;
        public int ClassOccupiedPeriods { get; init; } = 18;
        public int ClassTotalLessons { get; init; } = 18;
        public int ClassTeacherCount { get; init; } = 8;
        public int ClassSubjectCount { get; init; } = 8;
        public string RoomUtilizationText { get; init; } = "50%";
        public int RoomOccupiedPeriods { get; init; } = 24;
        public int RoomTotalBookings { get; init; } = 18;
    }

    private sealed class ImportSectionsState : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public bool IsImportDialogOpen => HasReview;
        public bool HasBatch { get; private set; }
        public bool HasAbsenceBatch { get; private set; }
        public bool HasReview { get; private set; }
        public bool IsMappingPanelVisible { get; private set; }
        public bool HasDepartedStudents { get; private set; }
        public bool IsRecentImportsExpanded { get; set; }

        public void SetVisible(bool visible)
        {
            HasBatch = visible;
            HasAbsenceBatch = visible;
            HasReview = visible;
            IsMappingPanelVisible = visible;
            HasDepartedStudents = visible;
            IsRecentImportsExpanded = visible;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }

    private static void AssertImportCenterHeaderUsesViewModelText(TestHost host)
    {
        host.Services.GetRequiredService<SessionContext>()
            .SignIn(new SessionUser(1, "admin", null, WellKnownRoles.Directeur));
        ImportCenterViewModel viewModel =
            ActivatorUtilities.GetServiceOrCreateInstance<ImportCenterViewModel>(host.Services);
        var view = new ImportCenterView { DataContext = viewModel };
        try
        {
            AssertHistoryKindHeader(
                view,
                viewModel.ImportKindHeaderText);
        }
        finally
        {
            view.DataContext = null;
            (viewModel as IDisposable)?.Dispose();
        }
    }

    private static void AssertHistoryKindHeader(ImportCenterView view, string expectedHeader)
    {
        Expander expander = Assert.IsType<Expander>(view.FindName("RecentImportsExpander"));
        var window = new Window { Content = view, Width = 1280, Height = 800 };
        try
        {
            window.Show();
            expander.SetCurrentValue(Expander.IsExpandedProperty, true);
            window.UpdateLayout();
            Assert.True(((ImportCenterViewModel)view.DataContext).IsRecentImportsExpanded);
            DataGrid grid = Assert.Single(FindVisualChildren<DataGrid>(expander), grid => grid.Name == "RecentImportsGrid");
            DataGridColumn column = grid.Columns[4];
            DataGridColumnHeader header = FindHistoryKindHeader(grid, column);
            Assert.Contains(
                expectedHeader,
                FindVisualChildren<TextBlock>(header).Select(candidate => candidate.Text));
        }
        finally
        {
            window.Close();
        }
    }

    private static DataGridColumnHeader FindHistoryKindHeader(DataGrid grid, DataGridColumn column) =>
        Assert.Single(
            FindVisualChildren<DataGridColumnHeader>(grid),
            candidate => ReferenceEquals(candidate.Column, column));

    private static IEnumerable<T> FindVisualChildren<T>(Visual root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            if (child is Visual childVisual)
            {
                foreach (T nested in FindVisualChildren<T>(childVisual))
                {
                    yield return nested;
                }
            }
        }
    }

    private static void ShowAndClose(Window window)
    {
        window.ShowInTaskbar = false;
        window.Show();
        window.UpdateLayout();
        window.Close();
    }
}
