using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Teachers;
using Pencil2.App.Teachers.Documents;
using Pencil2.App.Teachers.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.App.Tests.Theming;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.App.Tests.Teachers;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class TeacherWorkspaceOutputGatingTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "secondary_collegial";
    private const int TeacherId = 7;
    private static readonly TimeProvider Clock = new AcademicYear2025Clock();

    [Fact]
    public async Task ArchivedTeacherOpensWithArchiveDateAndReadOnlyProfile()
    {
        Harness harness = new();
        harness.Teachers.Teacher!.ArchivedAt = new DateTime(2026, 2, 9, 12, 0, 0, DateTimeKind.Local);
        using TeacherWorkspaceViewModel workspace = harness.CreateViewModel(withEditor: true);

        Assert.True(await workspace.LoadAsync(TeacherId, Year, Cycle));

        Assert.Equal(TeacherId, workspace.TeacherId);
        Assert.True(workspace.IsArchived);
        Assert.Contains("09/02/2026", workspace.ArchiveDateLabel, StringComparison.Ordinal);
        Assert.False(workspace.SaveProfileCommand.CanExecute(null));
        Assert.False(workspace.OpenEditorCommand.CanExecute(null));
    }

    [Fact]
    public async Task TeacherOpensInsideDirectoryAndReturnPreservesFiltersPageAndSelection()
    {
        Harness harness = new();
        Teacher teacher = harness.Teachers.Teacher!;
        teacher.FullName = "أستاذ 2";
        teacher.Gender = "أنثى";
        using TeacherWorkspaceViewModel workspace = harness.CreateViewModel();
        using TeachersViewModel directory = TeachersViewModelListTests.CreateViewModel(
            [new Teacher { Id = 8, SchoolYear = Year, FullName = "أستاذ 1", Gender = "أنثى" }, teacher],
            workspace: workspace);
        await directory.RefreshAsync();
        directory.SearchText = "أستاذ";
        directory.GenderFilter = TeacherQuery.GenderFemale;
        directory.PageSize = 1;
        await directory.SearchDebouncePending;
        directory.SetPage(2);
        TeacherGridRow selected = Assert.Single(directory.PagedRows);
        Assert.Equal(TeacherId, selected.Teacher.Id);

        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)directory.OpenRowCommand).ExecuteAsync(selected);

        Assert.True(directory.IsWorkspaceOpen);
        Assert.Same(workspace, directory.Workspace);
        Assert.True(workspace.HasTeacher);
        Assert.Equal(TeacherId, workspace.TeacherId);
        AssertDirectoryPresentation(directory, profileVisible: true);

        WpfTestApp.Run(() =>
        {
            directory.SelectedRow = null;
            workspace.CloseCommand.Execute(null);
        });
        await directory.ReturnToListPending;

        Assert.False(directory.IsWorkspaceOpen);
        Assert.Equal("أستاذ", directory.SearchText);
        Assert.Equal(TeacherQuery.GenderFemale, directory.GenderFilter);
        Assert.Equal(2, directory.Page);
        Assert.Equal(TeacherId, directory.SelectedRow?.Teacher.Id);
        AssertDirectoryPresentation(directory, profileVisible: false);
    }

    [Fact]
    public async Task ReturningToDirectoryRequiresSavingPendingPersonalFormChanges()
    {
        Harness harness = new();
        using TeacherWorkspaceViewModel workspace = harness.CreateViewModel();
        using TeachersViewModel directory = TeachersViewModelListTests.CreateViewModel(
            [harness.Teachers.Teacher!], workspace: workspace);
        await directory.RefreshAsync();
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)directory.OpenRowCommand)
            .ExecuteAsync(Assert.Single(directory.PagedRows));
        workspace.Nationality = "مغربية";
        Assert.True(((IDirtyAware)directory).IsDirty);

        workspace.CloseCommand.Execute(null);

        Assert.True(directory.IsWorkspaceOpen);
        Assert.Contains("غير محفوظة", workspace.StatusMessage ?? string.Empty, StringComparison.Ordinal);

        await workspace.SaveProfileCommand.ExecuteAsync(null);
        workspace.CloseCommand.Execute(null);
        await directory.ReturnToListPending;

        Assert.False(directory.IsWorkspaceOpen);
        Assert.False(((IDirtyAware)directory).IsDirty);
        Assert.Equal("مغربية", harness.Profiles.Current?.Data.Nationality);
    }

    [Fact]
    public async Task WorkspaceEditorKeepsKeyboardFocusInsideAndRestoresItAfterCancelAndSave()
    {
        await WpfTestApp.Run(async () =>
        {
            Harness harness = new();
            harness.Teachers.Teacher!.FunctionCode = " e001 ";
            using TeacherWorkspaceViewModel workspace = harness.CreateViewModel(withEditor: true);
            Assert.True(await workspace.LoadAsync(TeacherId, Year, Cycle));
            var view = new TeacherWorkspaceView { DataContext = workspace };
            var window = new Window
            {
                Content = view,
                Width = 1024,
                Height = 720,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                ShowActivated = false,
            };

            try
            {
                window.Show();
                window.UpdateLayout();
                var opener = Assert.IsType<Button>(view.FindName("EditTeacherButton"));
                Assert.True(opener.Focus());

                await workspace.OpenEditorCommand.ExecuteAsync(null);
                await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

                Assert.True(workspace.IsEditorOpen);
                Assert.False(opener.IsEnabled);
                var overlay = Assert.IsType<TeacherEditorModal>(view.FindName("EditorModalOverlay"));
                var editorView = Assert.IsType<TeacherEditorView>(overlay.FindName("EditorView"));
                var name = Assert.IsType<TextBox>(editorView.FindName("FullNameTextBox"));
                Assert.Same(name, Keyboard.FocusedElement);
                var function = Assert.IsType<ComboBox>(editorView.FindName("FunctionComboBox"));
                Assert.Equal("E001", function.SelectedValue);
                function.SelectedItem = Assert.Single(function.Items.OfType<TeacherFunctionOption>(), option => option.Code is null);
                Assert.Null(workspace.Editor?.FunctionCode);
                for (int step = 0; step < 10; step++)
                {
                    var focused = Assert.IsAssignableFrom<UIElement>(Keyboard.FocusedElement);
                    focused.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                    Assert.True(editorView.IsKeyboardFocusWithin);
                }

                workspace.CloseEditorCommand.Execute(null);
                await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

                Assert.False(workspace.IsEditorOpen);
                Assert.Same(opener, Keyboard.FocusedElement);

                Assert.True(opener.Focus());
                await workspace.OpenEditorCommand.ExecuteAsync(null);
                await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                overlay = Assert.IsType<TeacherEditorModal>(view.FindName("EditorModalOverlay"));
                editorView = Assert.IsType<TeacherEditorView>(overlay.FindName("EditorView"));
                name = Assert.IsType<TextBox>(editorView.FindName("FullNameTextBox"));
                name.Text = "فاطمة الزهراء المعدلة";

                await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)workspace.Editor!.SaveCommand)
                    .ExecuteAsync(null);
                await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

                Assert.False(workspace.IsEditorOpen);
                Assert.False(workspace.IsBusy);
                Assert.Same(opener, Keyboard.FocusedElement);
                Assert.Equal("فاطمة الزهراء المعدلة", harness.Teachers.Teacher?.FullName);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task ClosingWorkspaceDuringEditorLoadCancelsTheStaleOpen()
    {
        Harness harness = new();
        using TeacherWorkspaceViewModel workspace = harness.CreateViewModel(withEditor: true);
        Assert.True(await workspace.LoadAsync(TeacherId, Year, Cycle));
        var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        harness.Teachers.BeforeFind = _ =>
        {
            loading.SetResult();
            release.Wait();
        };
        int closeRequests = 0;
        workspace.CloseRequested += (_, _) => closeRequests++;

        Task opening = workspace.OpenEditorCommand.ExecuteAsync(null);
        try
        {
            await loading.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(workspace.CloseCommand.CanExecute(null));

            workspace.CloseCommand.Execute(null);
            Assert.Equal(1, closeRequests);
            Assert.False(workspace.OpenEditorCommand.CanExecute(null));
        }
        finally
        {
            harness.Teachers.BeforeFind = null;
            release.Set();
            await opening;
        }

        Assert.False(workspace.IsEditorOpen);
        Assert.Null(workspace.StatusMessage);

        harness.Teachers.Teacher = new Teacher
        {
            Id = 8,
            SchoolYear = Year,
            FullName = "أستاذ جديد",
            Active = true,
        };
        Assert.True(await workspace.LoadAsync(8, Year, Cycle));
        await workspace.OpenEditorCommand.ExecuteAsync(null);

        Assert.True(workspace.IsEditorOpen);
        Assert.Equal(8, workspace.TeacherId);
        Assert.Equal("أستاذ جديد", workspace.Editor?.FullName);
    }

    private static void AssertDirectoryPresentation(TeachersViewModel directory, bool profileVisible)
    {
        WpfTestApp.Run(() =>
        {
            int windowsBefore = System.Windows.Application.Current.Windows.Count;
            TeachersView view = new() { DataContext = directory };
            try
            {
                view.Measure(new Size(1240, 800));
                view.Arrange(new Rect(0, 0, 1240, 800));
                view.UpdateLayout();
                FrameworkElement list = Assert.IsAssignableFrom<FrameworkElement>(view.FindName("DirectoryPage"));
                Border profile = Assert.IsType<Border>(view.FindName("WorkspaceHost"));
                Assert.Equal(profileVisible ? Visibility.Collapsed : Visibility.Visible, list.Visibility);
                Assert.Equal(profileVisible ? Visibility.Visible : Visibility.Collapsed, profile.Visibility);
                Assert.Same(directory.Workspace, ((FrameworkElement)profile.Child).DataContext);
                Assert.Equal(windowsBefore, System.Windows.Application.Current.Windows.Count);
            }
            finally
            {
                view.DataContext = null;
            }
        });
    }

    [Fact]
    public async Task FailedTeacherSwitchClearsPreviousIdentityAndCanBeRetried()
    {
        Harness harness = new();
        using TeacherWorkspaceViewModel workspace = harness.CreateViewModel();
        Assert.True(await workspace.LoadAsync(TeacherId, Year, Cycle));

        Assert.False(await workspace.LoadAsync(8, Year, Cycle));

        Assert.False(workspace.HasTeacher);
        Assert.Equal(8, workspace.TeacherId);
        Assert.Empty(workspace.FullName);
        Assert.False(workspace.PreviewCardCommand.CanExecute(null));
        Assert.True(workspace.ReloadCommand.CanExecute(null));

        harness.Teachers.Teacher = new Teacher { Id = 8, SchoolYear = Year, FullName = "أستاذ آخر" };
        await workspace.ReloadCommand.ExecuteAsync(null);

        Assert.True(workspace.HasTeacher);
        Assert.Equal("أستاذ آخر", workspace.FullName);
    }

    [Fact]
    public void TeacherDatePickerProjectionsPreserveStringStorageContracts()
    {
        Harness harness = new();
        using TeacherWorkspaceViewModel vm = harness.CreateViewModel();
        vm.InstitutionAppointmentDate = "2015-09-01";
        Assert.Equal(new DateTime(2015, 9, 1), vm.InstitutionAppointmentDateSelectedDate);

        vm.InstitutionAppointmentDateSelectedDate = new DateTime(2016, 10, 2);
        Assert.Equal("2016-10-02", vm.InstitutionAppointmentDate);

        var row = new TeacherPostingRow(
            "مدرسة", "مؤسسة النهضة", "مراكش", "مراكش",
            "02/10/2016", "إلى الآن");
        Assert.Equal(new DateTime(2016, 10, 2), row.FromDateSelectedDate);
        Assert.True(row.IsToDateOpenEnded);

        row.FromDateSelectedDate = new DateTime(2017, 5, 6);
        Assert.Equal("2017-05-06", row.FromDate);
        row.IsToDateOpenEnded = false;
        Assert.Null(row.ToDate);
        row.ToDateSelectedDate = new DateTime(2018, 7, 8);
        Assert.Equal("2018-07-08", row.ToDate);
    }

    [Fact]
    public void TeacherWorkspaceUsesDatePickersForAppointmentAndServiceDates()
    {
        string file = Path.Combine(
            SolutionPaths.Root,
            "src",
            "Pencil2.App",
            "Teachers",
            "Views",
            "TeacherWorkspaceView.xaml");
        string xaml = File.ReadAllText(file);

        Assert.DoesNotContain(
            "{Binding InstitutionAppointmentDate, UpdateSourceTrigger=PropertyChanged}",
            xaml,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "{Binding FromDate, UpdateSourceTrigger=PropertyChanged}",
            xaml,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "{Binding ToDate, UpdateSourceTrigger=PropertyChanged}",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "{Binding InstitutionAppointmentDateSelectedDate, Mode=TwoWay}",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "{Binding FromDateSelectedDate, Mode=TwoWay}",
            xaml,
            StringComparison.Ordinal);
        Assert.Contains(
            "{Binding ToDateSelectedDate, Mode=TwoWay}",
            xaml,
            StringComparison.Ordinal);
    }

    [Fact]
    public void PersonalFormAssignmentMustMatchTheSavedTimetable()
    {
        var assignment = new TeacherTeachingAssignment
        {
            Id = 1,
            TeacherId = TeacherId,
            SchoolYear = Year,
            CycleCode = Cycle,
            Section = "2APIC-1",
            SubjectCode = "MATH",
            SubjectLabel = "الرياضيات",
            Confidence = AssignmentConfidence.Confirmed,
            IsActive = true,
        };
        var assignmentRow = new TeacherAssignmentRow(
            new AssignmentReviewRow(assignment, "أستاذ"),
            Cycle,
            "2APIC-1",
            "الرياضيات",
            "وزارة",
            "مؤكد",
            false,
            true);
        var matchingTimetable = new TeacherSectionSummary(
            "2APIC-1", "الثانية", "الرياضيات", 4, 30);

        Assert.Null(TeacherAssignmentConsistency.Problem(
            [assignmentRow], [matchingTimetable], Cycle));
        string? problem = TeacherAssignmentConsistency.Problem(
            [assignmentRow],
            [matchingTimetable with { Section = "2APIC-2" }],
            Cycle);

        Assert.NotNull(problem);
        Assert.Contains("2APIC-1", problem, StringComparison.Ordinal);
        Assert.Contains("2APIC-2", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void PopulatedWorkspaceBindsEveryTabWithoutWritingReadOnlyState()
    {
        WpfTestApp.Run(() =>
        {
            Harness harness = new();
            using TeacherWorkspaceViewModel vm = harness.CreateViewModel();
            Assert.True(vm.LoadAsync(TeacherId, Year, Cycle).GetAwaiter().GetResult());
            TeacherWorkspaceView view = new() { DataContext = vm };
            try
            {
                view.Measure(new Size(1240, 800));
                view.Arrange(new Rect(0, 0, 1240, 800));
                view.UpdateLayout();
                TabControl tabs = Assert.IsType<TabControl>(FindTabs(view));
                Assert.Equal(5, tabs.Items.Count);
                for (int index = 0; index < tabs.Items.Count; index++)
                {
                    tabs.SelectedIndex = index;
                    view.UpdateLayout();
                }
            }
            finally
            {
                view.DataContext = null;
            }
        });
    }

    private static TabControl? FindTabs(DependencyObject parent)
    {
        if (parent is TabControl tabs)
        {
            return tabs;
        }
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            if (FindTabs(VisualTreeHelper.GetChild(parent, index)) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    [Fact]
    public async Task IssuedDocumentKeepsCapturedTeacherAndAnnualRecords()
    {
        Harness harness = new();
        using TeacherWorkspaceViewModel vm = harness.CreateViewModel();
        Assert.True(await vm.LoadAsync(TeacherId, Year, Cycle));
        vm.AddQualificationCommand.Execute(null);
        vm.Qualifications[0].Title = "شهادة التأهيل التربوي";
        await vm.SaveProfileCommand.ExecuteAsync(null);
        await vm.PrintPersonalFormCommand.ExecuteAsync(null);
        TeacherDocumentSnapshot snapshot = Assert.Single(harness.Printer.PersonalForms);

        harness.Teachers.Teacher!.FullName = "تعديل بعد إصدار الوثيقة";
        ((List<TeacherQualificationEntry>)harness.Profiles.Current!.Qualifications).Clear();
        harness.Timetable.Lessons.Clear();

        Assert.Equal("فاطمة الزهراء بنعلي", snapshot.Teacher.FullName);
        Assert.NotNull(snapshot.Profile);
        Assert.Equal("شهادة التأهيل التربوي", Assert.Single(snapshot.Profile.Qualifications).Title);
        Assert.Single(snapshot.Lessons);
    }

    [Theory]
    [InlineData("support")]
    [InlineData("qualification")]
    [InlineData("service")]
    public async Task PendingProfileEditsMustBeSavedBeforeEitherDocumentIsIssued(string field)
    {
        Harness harness = new();
        using TeacherWorkspaceViewModel vm = harness.CreateViewModel();
        Assert.True(await vm.LoadAsync(TeacherId, Year, Cycle));
        switch (field)
        {
            case "support":
                vm.WeeklySupportHoursText = "5";
                break;
            case "qualification":
                vm.AddQualificationCommand.Execute(null);
                vm.Qualifications[0].Title = "شهادة التأهيل التربوي";
                break;
            case "service":
                vm.AddServiceCommand.Execute(null);
                vm.ServiceHistory[0].Institution = "مؤسسة النهضة";
                break;
        }

        await vm.PreviewCardCommand.ExecuteAsync(null);
        await vm.PreviewPersonalFormCommand.ExecuteAsync(null);
        await vm.PrintCardCommand.ExecuteAsync(null);
        await vm.PrintPersonalFormCommand.ExecuteAsync(null);

        Assert.Empty(harness.Documents.Requests);
        Assert.Empty(harness.Printer.Cards);
        Assert.Empty(harness.Printer.PersonalForms);
        Assert.Contains("غير محفوظة", vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);

        await vm.SaveProfileCommand.ExecuteAsync(null);
        await vm.PrintCardCommand.ExecuteAsync(null);
        await vm.PrintPersonalFormCommand.ExecuteAsync(null);

        TeacherDocumentSnapshot snapshot = Assert.Single(harness.Printer.PersonalForms);
        Assert.Single(harness.Printer.Cards);
        Assert.NotNull(snapshot.Profile);
        switch (field)
        {
            case "support":
                Assert.Equal(5, snapshot.Workload.SupportHours);
                break;
            case "qualification":
                Assert.Equal("شهادة التأهيل التربوي", Assert.Single(snapshot.Profile.Qualifications).Title);
                break;
            case "service":
                Assert.Equal("مؤسسة النهضة", Assert.Single(snapshot.Profile.ServiceHistory).Institution);
                break;
        }
    }

    [Fact]
    public async Task SavedTimetableEnablesOutputAndReloadAppliesRedistribution()
    {
        Harness harness = new();
        using TeacherWorkspaceViewModel vm = harness.CreateViewModel();

        Assert.True(await vm.LoadAsync(TeacherId, Year, Cycle));
        Assert.True(vm.PreviewPersonalFormCommand.CanExecute(null));
        Assert.True(vm.PrintPersonalFormCommand.CanExecute(null));
        await vm.PreviewCardCommand.ExecuteAsync(null);
        await vm.PreviewPersonalFormCommand.ExecuteAsync(null);
        Assert.Equal(["teacher-card", "teacher-personal-form"],
            harness.Documents.Requests.Select(request => request.Metadata.Kind));

        await vm.PrintPersonalFormCommand.ExecuteAsync(null);
        Assert.Equal("2APIC-1", Assert.Single(Assert.Single(harness.Printer.PersonalForms).TeachingRows).Section);

        harness.Timetable.Lessons[0] = harness.Timetable.Lessons[0] with { Section = "2APIC-2" };
        await vm.ReloadCommand.ExecuteAsync(null);
        await vm.PrintCardCommand.ExecuteAsync(null);
        await vm.PrintPersonalFormCommand.ExecuteAsync(null);

        Assert.Equal("2APIC-2", Assert.Single(vm.SectionRows).Section);
        Assert.Equal("2APIC-2", Assert.Single(Assert.Single(harness.Printer.Cards).TeachingRows).Section);
        Assert.Equal("2APIC-2", Assert.Single(harness.Printer.PersonalForms[1].TeachingRows).Section);
    }

    [Fact]
    public async Task QualificationAndServiceEditsPersistThroughWindowSave()
    {
        Harness harness = new();
        TeacherWorkspaceViewModel vm = harness.CreateViewModel();
        Assert.True(await vm.LoadAsync(TeacherId, Year, Cycle));

        vm.AddQualificationCommand.Execute(null);
        vm.Qualifications[0].Title = "الإجازة المهنية";
        vm.Qualifications[0].Year = "2011";
        vm.AddServiceCommand.Execute(null);
        vm.ServiceHistory[0].Task = "مدرسة";
        vm.ServiceHistory[0].Institution = "مؤسسة النهضة";
        vm.ServiceHistory[0].FromDate = "2012-09-01";

        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)vm.SaveProfileCommand).ExecuteAsync(null);

        Assert.Equal(1, harness.Profiles.SaveCount);
        Assert.NotNull(harness.Profiles.Current);
        Assert.Equal("الإجازة المهنية", Assert.Single(harness.Profiles.Current.Qualifications).Title);
        TeacherServiceEntry service = Assert.Single(harness.Profiles.Current.ServiceHistory);
        Assert.Equal("مدرسة", service.Task);
        Assert.Equal("مؤسسة النهضة", service.Institution);
        Assert.Equal("2012-09-01", service.FromDate);
    }

    [Fact]
    public async Task MissingTimetableIdentityMatchIsSurfacedAndBlocksPersonalForm()
    {
        Harness harness = new();
        harness.Timetable.Lessons.Clear();
        TeacherWorkspaceViewModel vm = harness.CreateViewModel();

        Assert.True(await vm.LoadAsync(TeacherId, Year, Cycle));
        Assert.False(vm.HasLessons);
        Assert.Contains("لم تُطابق", vm.WarningMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.Contains("لم تُطابق", vm.TimetableProblemMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.False(vm.CanPreviewPersonalForm);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public async Task NonFiniteManualHoursAreRejectedAndNotPersisted(string text)
    {
        Harness harness = new();
        TeacherWorkspaceViewModel vm = harness.CreateViewModel();
        Assert.True(await vm.LoadAsync(TeacherId, Year, Cycle));

        vm.WeeklySupportHoursText = text;
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)vm.SaveProfileCommand).ExecuteAsync(null);

        Assert.Equal(0, harness.Profiles.SaveCount);
        Assert.Contains("غير صالحة", vm.StatusMessage ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ArabicIndicNumbersAreAcceptedInWorkspaceProfileSave()
    {
        Harness harness = new();
        TeacherWorkspaceViewModel vm = harness.CreateViewModel();
        Assert.True(await vm.LoadAsync(TeacherId, Year, Cycle));

        vm.WeeklySupportHoursText = "٢٫٥";
        vm.ChildrenCountText = "٣";
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)vm.SaveProfileCommand).ExecuteAsync(null);

        Assert.Equal(1, harness.Profiles.SaveCount);
        Assert.NotNull(harness.Profiles.Current);
        Assert.Equal(2.5, harness.Profiles.Current.Data.WeeklySupportHours);
        Assert.Equal(3, harness.Profiles.Current.Data.ChildrenCount);
    }

    [Fact]
    public async Task WorkspaceIsDirtyReflectsHasPendingChanges()
    {
        Harness harness = new();
        TeacherWorkspaceViewModel vm = harness.CreateViewModel();
        Assert.True(await vm.LoadAsync(TeacherId, Year, Cycle));
        Assert.False(((Pencil2.App.Navigation.IDirtyAware)vm).IsDirty);

        vm.Notes = "تعديل غير محفوظ";

        Assert.True(vm.HasPendingChanges);
        Assert.True(((Pencil2.App.Navigation.IDirtyAware)vm).IsDirty);
    }

    private sealed class Harness
    {
        public FakeTeacherRepository Teachers { get; } = new();
        public FakeProfileRepository Profiles { get; } = new();
        public FakeTimetable Timetable { get; } = new();
        public FakeRoster Roster { get; } = new();
        public FakeDocuments Documents { get; } = new();
        public FakePrinter Printer { get; } = new();

        public Harness()
        {
            Teachers.Teacher = new Teacher
            {
                Id = TeacherId,
                SchoolYear = Year,
                FullName = "فاطمة الزهراء بنعلي",
                Ppr = "P-1024",
                FunctionCode = "E001",
                Subject = "الرياضيات",
                SpecialtySubject = "الرياضيات",
                Phone = "0612345678",
                Email = "f.benali@example.ma",
                Address = "مراكش",
                Active = true,
            };
            Timetable.Lessons.Add(new StaffLesson(
                DayOfWeek.Monday, DayPeriod.Morning, "H1", 1, "2APIC-1",
                "الرياضيات", "7", Cycle, "قاعة 12", "act-1"));
            Roster.Sections.Add(new TeacherRosterSection("2APIC-1", "2APIC", "الثانية إعدادي", 28));
        }

        public TeacherWorkspaceViewModel CreateViewModel(bool withEditor = false)
        {
            TestActorProvider actor = TestActorProvider.Admin(Cycle);
            var guard = new AcademicWriteGuard(
                actor, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
            var profiles = new TeacherProfileService(
                Teachers, Profiles, actor, guard, clock: Clock);
            var teaching = new TeacherTeachingDataService(
                Teachers, Timetable, Roster, Profiles);
            var errors = new RecordingErrorSink();
            TeacherEditorViewModel? editor = withEditor
                ? new TeacherEditorViewModel(new TeacherService(Teachers, actor, Clock, guard: guard), errors, clock: Clock)
                : null;
            return new TeacherWorkspaceViewModel(
                profiles,
                teaching,
                detail: null,
                editor,
                errors,
                messages: null,
                identity: null,
                documents: Documents,
                printer: Printer,
                clock: Clock);
        }
    }
    private sealed class FakeTeacherRepository : ITeacherRepository
    {
        public Teacher? Teacher { get; set; }
        public Action<int>? BeforeFind { get; set; }
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            Teacher is not null && Teacher.SchoolYear == schoolYear ? [Teacher] : [];
        public Teacher? Find(int id, CancellationToken ct = default)
        {
            BeforeFind?.Invoke(id);
            return Teacher?.Id == id ? Teacher : null;
        }
        public int Add(Teacher teacher, CancellationToken ct = default)
        {
            Teacher = teacher;
            return teacher.Id;
        }
        public void Update(Teacher teacher, CancellationToken ct = default) => Teacher = teacher;
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Teacher = teacher;
        public void SoftDelete(int id, CancellationToken ct = default) { }
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => 0;
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
    }

    private sealed class FakeProfileRepository : ITeacherProfileDetailsRepository
    {
        public TeacherProfileDetailsSnapshot? Current { get; set; }
        public int SaveCount { get; private set; }

        public Task<TeacherProfileDetailsSnapshot?> GetAsync(
            int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(Current is not null
                && Current.TeacherId == teacherId
                && Current.SchoolYear == schoolYear ? Current : null);

        public Task<TeacherProfileDetailsSnapshot> SaveAsync(
            TeacherProfileSaveRequest request, CancellationToken ct = default)
        {
            SaveCount++;
            Current = new TeacherProfileDetailsSnapshot(
                request.TeacherId, request.SchoolYear, request.Data,
                request.Qualifications, request.ServiceHistory, DateTime.UtcNow);
            return Task.FromResult(Current);
        }
    }
    private sealed class FakeTimetable : IStaffTimetableReader
    {
        public List<StaffLesson> Lessons { get; } = [];
        public Task<bool> HasTimetableDataAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(true);
        public Task<IReadOnlyList<StaffLesson>> GetTeacherLessonsAsync(
            int? teacherId, string teacherName, string schoolYear, string cycleCode,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<StaffLesson>>(Lessons);
    }

    private sealed class FakeRoster : ITeacherRosterQuery
    {
        public List<TeacherRosterSection> Sections { get; } = [];
        public Task<IReadOnlyList<TeacherRosterSection>> ListSectionsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TeacherRosterSection>>(Sections);
    }
    private sealed class FakeDocuments : IDocumentOutputService
    {
        public List<PdfPreviewRequest> Requests { get; } = [];
        public Task<PreviewAdmission> TryOpenPreviewAsync(
            PdfPreviewRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.FromResult(PreviewAdmission.Accepted);
        }
        public Task CloseAsync() => Task.CompletedTask;
    }

    private sealed class FakePrinter : ITeacherDocumentPrintService
    {
        public List<TeacherDocumentSnapshot> Cards { get; } = [];
        public List<TeacherDocumentSnapshot> PersonalForms { get; } = [];
        public Task PrintCardAsync(TeacherDocumentSnapshot snapshot, CancellationToken ct = default)
        {
            Cards.Add(snapshot);
            return Task.CompletedTask;
        }
        public Task PrintPersonalFormAsync(TeacherDocumentSnapshot snapshot, CancellationToken ct = default)
        {
            PersonalForms.Add(snapshot);
            return Task.CompletedTask;
        }
    }

}
