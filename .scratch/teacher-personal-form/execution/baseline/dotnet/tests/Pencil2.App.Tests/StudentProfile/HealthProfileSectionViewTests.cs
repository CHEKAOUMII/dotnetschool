using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Pencil2.App.StudentProfile;
using Pencil2.App.StudentProfile.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Profile;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class HealthProfileSectionViewTests
{
    [Fact]
    public void ReadOnlyProfileAllowsInspectionWithoutClearingRecordedScale()
    {
        WithView(string.Empty, (view, profile, window) =>
        {
            profile.Health.Mood = 3;
            var health = Assert.IsType<Expander>(view.FindName("HealthSection"));
            var psych = Assert.IsType<Expander>(view.FindName("PsychSection"));
            Assert.True(health.IsEnabled);
            Assert.True(psych.IsEnabled);
            health.IsExpanded = true;
            psych.IsExpanded = true;
            window.UpdateLayout();
            var scale = Assert.IsType<ListBox>(view.FindName("MoodListBox"));
            Assert.False(scale.IsEnabled);
            ClearButton(view, scale).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, profile.Health.Mood);
        });
    }

    [Fact]
    public void ClearingScaleUpdatesTheModelAndPreservesItsBinding()
    {
        WithView("2026/2027", (view, profile, window) =>
        {
            profile.Health.Mood = 3;
            Assert.IsType<Expander>(view.FindName("PsychSection")).IsExpanded = true;
            window.UpdateLayout();
            var scale = Assert.IsType<ListBox>(view.FindName("MoodListBox"));
            scale.GetBindingExpression(Selector.SelectedValueProperty)!.UpdateTarget();
            Assert.Equal(3, scale.SelectedValue);
            ClearButton(view, scale).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(profile.Health.Mood);
            Assert.True(BindingOperations.IsDataBound(scale, Selector.SelectedValueProperty));
            profile.Health.Mood = 5;
            scale.GetBindingExpression(Selector.SelectedValueProperty)!.UpdateTarget();
            Assert.Equal(5, scale.SelectedValue);
            scale.SetCurrentValue(Selector.SelectedValueProperty, 4);
            Assert.Equal(4, profile.Health.Mood);
        });
    }

    [Fact]
    public void RecordedStatusRefreshesAfterSelectionAndClear()
    {
        WithView("2026/2027", (view, profile, window) =>
        {
            Assert.IsType<Expander>(view.FindName("HealthSection")).IsExpanded = true;
            window.UpdateLayout();
            var status = Assert.IsType<TextBlock>(view.FindName("RecordedHealthStatus"));
            Assert.Equal("لم تسجل المعلومة بعد", status.Text);
            profile.Health.HealthGen = "good";
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            Assert.Equal("جيدة", status.Text);
            profile.Health.ClearRadioGroupCommand.Execute("health_gen");
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            Assert.Equal("لم تسجل المعلومة بعد", status.Text);
        });
    }

    private static Button ClearButton(DependencyObject root, ListBox scale) =>
        Descendants<Button>(root).Single(button => ReferenceEquals(button.Tag, scale));

    private static void WithView(string schoolYear, Action<HealthProfileSectionView, StudentProfileViewModel, Window> test)
    {
        WpfTestApp.Run(() =>
        {
            var actor = TestActorProvider.Admin();
            var profile = new StudentProfileViewModel(new ProfileTabService(new UnusedRepository(), actor), actor, new RecordingErrorSink())
            {
                SchoolYear = schoolYear,
            };
            var view = new HealthProfileSectionView { DataContext = profile };
            var window = new Window { Content = view, Width = 1000, Height = 900, ShowInTaskbar = false };
            try
            {
                window.Show();
                window.UpdateLayout();
                test(view, profile, window);
            }
            finally
            {
                window.Close();
                profile.Dispose();
            }
        });
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }
            foreach (T descendant in Descendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private sealed class UnusedRepository : IProfileRepository
    {
        public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SaveTabOutcome> SaveTabAsync(string studentCode, string schoolYear, string cycleCode, string tabKey, string sanitizedDataJson, string? updatedBy, DateTime? expectedUpdatedAt = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveRiskSnapshotAsync(string studentCode, string schoolYear, string cycleCode, long? riskScore, string? riskLevel, string? updatedBy, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
