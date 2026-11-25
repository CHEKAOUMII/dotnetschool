using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pencil2.App.StudentProfile;
using Pencil2.App.StudentProfile.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Grades;
using Pencil2.Application.Profile;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentProfileLayoutTests
{
    [Fact]
    public async Task CorrectionEditorWrapperIsCollapsedByDefaultWhenNoEditorActive()
    {
        await WpfTestApp.Run(async () =>
        {
            var (view, window, vm) = await CreateLoadedViewAsync();
            try
            {
                Assert.False(vm.HasCorrectionEditor);
                Assert.Null(vm.CorrectionEditor);
                var wrapper = Assert.IsType<Border>(view.FindName("CorrectionEditorWrapper"));
                Assert.Equal(Visibility.Collapsed, wrapper.Visibility);
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    [Fact]
    public async Task PermanentFooterContainsSaveAllTabsAction()
    {
        await WpfTestApp.Run(async () =>
        {
            var (view, window, vm) = await CreateLoadedViewAsync();
            try
            {
                var buttons = Descendants<Button>(view).ToList();
                var saveButton = buttons.Single(b => Equals(b.Content, "حفظ جميع التغييرات"));
                Assert.Same(vm.SaveAllTabsCommand, saveButton.Command);
                var scroll = Assert.IsType<ScrollViewer>(view.FindName("ProfileScroll"));
                Assert.DoesNotContain(saveButton, Descendants<Button>(scroll));
                scroll.ScrollToEnd();
                window.UpdateLayout();
                Point footerPosition = saveButton.TransformToAncestor(window).Transform(new Point());
                Assert.InRange(footerPosition.Y, 0, window.ActualHeight - saveButton.ActualHeight);
            }
            finally
            {
                window.Close();
                vm.Dispose();
            }
        });
    }

    private static async Task<(StudentProfileView View, Window Window, StudentProfileViewModel Vm)> CreateLoadedViewAsync()
    {
        var actor = TestActorProvider.Admin(CycleCodes.Qualifiant);
        var vm = new StudentProfileViewModel(new ProfileTabService(new EmptyRepository(), actor), actor,
            new RecordingErrorSink(), new SeededQuery())
        {
            StudentCode = "TEST",
            SchoolYear = "2025/2026",
        };
        await vm.LoadAsync();
        StudentProfileView view = new() { DataContext = vm };
        Window window = new() { Content = view, Width = 1400, Height = 900, ShowInTaskbar = false };
        window.Show();
        window.UpdateLayout();
        return (view, window, vm);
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
