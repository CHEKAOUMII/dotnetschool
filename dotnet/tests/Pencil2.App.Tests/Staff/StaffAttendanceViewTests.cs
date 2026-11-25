using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common;
using Pencil2.App.Common.Session;
using Pencil2.App.Services;
using Pencil2.App.Staff;
using Pencil2.App.Staff.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Staff;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.UI.Controls;
using Pencil2.UI.Theming;
using Xunit;
using ISchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;

namespace Pencil2.App.Tests.Staff;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StaffAttendanceViewTests
{
    private sealed class StubAttendanceService : IStaffAttendanceService
    {
        public Task<StaffAttendanceSaveOutcome> SaveAsync(StaffAttendanceSaveRequest request, CancellationToken ct = default) =>
            Task.FromResult(new StaffAttendanceSaveOutcome(1, [request.From], [], [request.From], true));

        public Task UpdateAsync(StaffAttendanceSaveRequest request, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task DeleteAsync(int id, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<StaffAttendancePage> QueryAsync(StaffAttendanceEntryFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new StaffAttendancePage(0, []));

        public Task<StaffAttendanceMonthStats> GetStatsAsync(CancellationToken ct = default) =>
            Task.FromResult(new StaffAttendanceMonthStats(2, 1, 3));

        public Task<IReadOnlyList<StaffTeacherOption>> GetTeacherOptionsAsync(string? subject, CancellationToken ct = default)
        {
            StaffTeacherOption[] teachers =
            [
                new(1, "أحمد العلمي", "رياضيات"),
                new(2, "ليلى الإدريسي", "الفيزياء"),
            ];
            return Task.FromResult<IReadOnlyList<StaffTeacherOption>>(
                subject is null ? teachers : teachers.Where(teacher => teacher.Subject == subject).ToArray());
        }

        public Task<IReadOnlyList<string>> GetSubjectOptionsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(["رياضيات"]);

        public Task<bool> HasTimetableDataAsync(CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<IReadOnlyList<string>> GetAffectedSectionsAsync(int? teacherId, string teacherName, DateOnly day, AbsencePeriod period, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<string>> GetScheduleAsync(int? teacherId, string teacherName, DateOnly day, AbsencePeriod period, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<DateOnly>> GetSchedulableDatesAsync(int? teacherId, string teacherName, DateOnly from, DateOnly through, AbsencePeriod period, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DateOnly>>([]);

        public Task<StaffAbsenceImpact> PreviewAbsenceImpactAsync(int? teacherId, string teacherName, DateOnly from, DateOnly through, AbsencePeriod period, CancellationToken ct = default) =>
            Task.FromResult(StaffAbsenceImpact.Empty);
    }

    private sealed class StubPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);
        public void Toast(string message, bool isError = false) { }
    }

    private sealed class StubSchoolYears : ISchoolYearProvider
    {
        public event Action<string>? ActiveYearChanged
        {
            add { }
            remove { }
        }

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>("2026/2027");
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(["2026/2027"]);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default) => Task.CompletedTask;
    }

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void ViewLaysOutContextualModesAndCollapsibleFormInBothThemes(AppTheme theme)
    {
        string themePath = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "pencil2-staff-attendance-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            WpfTestApp.Run(() =>
            {
                var themes = new ThemeManager(themePath);
                try
                {
                    themes.SetTheme(theme);
                    using var vm = new StaffAttendanceViewModel(
                        new StubAttendanceService(),
                        new RecordingErrorSink(),
                        new ResxLocalizer(),
                        new StubPrompts(),
                        TestActorProvider.Admin(),
                        new StubSchoolYears(),
                        new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 9, 0, 0, TimeSpan.Zero)));

                    var view = new StaffAttendanceView { DataContext = vm };
                    try
                    {
                        Layout(view);

                        var formCard = Assert.IsType<Border>(view.FindName("FormCard"));
                        var teacherPicker = Assert.IsType<LookupPicker>(view.FindName("TeacherPicker"));
                        var dateRange = Assert.IsType<DateRangePicker>(view.FindName("DateRangeInput"));

                        Assert.Equal(Visibility.Visible, formCard.Visibility);
                        Assert.NotNull(teacherPicker);
                        Assert.True(dateRange.IsRangeEnabled);

                        // Switching to Late switches contextual slot cleanly
                        vm.TypeCode = AttendanceTypeCodes.Late;
                        Layout(view);
                        Assert.False(dateRange.IsRangeEnabled);

                        // Collapsing form hides FormCard and reveals header primary add button
                        vm.ToggleFormCommand.Execute(null);
                        Layout(view);
                        Assert.Equal(Visibility.Collapsed, formCard.Visibility);
                        var headerAdd = Assert.IsType<Button>(view.FindName("HeaderAddButton"));
                        Assert.Equal(Visibility.Visible, headerAdd.Visibility);
                    }
                    finally
                    {
                        view.DataContext = null;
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
            if (System.IO.File.Exists(themePath))
            {
                System.IO.File.Delete(themePath);
            }
        }
    }

    [Fact]
    public async Task SelectingSubjectShowsAndCommitsTeacherFromPopup()
    {
        await WpfTestApp.Run(async () =>
        {
            var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 9, 0, 0, TimeSpan.Zero));
            using var vm = new StaffAttendanceViewModel(
                new StubAttendanceService(),
                new RecordingErrorSink(),
                new ResxLocalizer(),
                new StubPrompts(),
                TestActorProvider.Admin(),
                new StubSchoolYears(),
                time);
            await vm.ActivateAsync();

            var view = new StaffAttendanceView { DataContext = vm };
            using var source = new HwndSource(new HwndSourceParameters("Staff attendance teacher picker")
            {
                Width = 1280,
                Height = 800,
                WindowStyle = unchecked((int)0x80000000),
            }) { RootVisual = view };
            await view.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

            vm.SubjectFilter = "رياضيات";
            time.Advance(TimeSpan.FromMilliseconds(StaffAttendanceViewModel.DebounceMs));
            await vm.SubjectDebouncePending;
            var picker = Assert.IsType<LookupPicker>(view.FindName("TeacherPicker"));
            picker.Open();

            var matches = Assert.IsType<ListBox>(picker.Template.FindName("PART_Matches", picker));
            matches.UpdateLayout();
            Assert.IsType<ListBoxItem>(matches.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.Single(matches.Items);
            Assert.True(picker.CommitHighlightedMatch());
            Assert.Equal("أحمد العلمي", vm.TeacherName);
            view.DataContext = null;
        });
    }

    private static void Layout(FrameworkElement view)
    {
        view.Measure(new Size(1280, 800));
        view.Arrange(new Rect(0, 0, 1280, 800));
        view.UpdateLayout();
    }
}
