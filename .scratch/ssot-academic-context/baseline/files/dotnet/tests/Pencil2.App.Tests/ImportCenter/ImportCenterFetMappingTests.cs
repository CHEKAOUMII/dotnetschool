using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Pencil2.App.ImportCenter;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.ImportCenter.Fet;
using Xunit;

namespace Pencil2.App.Tests.ImportCenter;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class ImportCenterFetMappingTests
{
    private static readonly ILocalizer Localizer = new PassThroughLocalizer();

    private sealed class PassThroughLocalizer : ILocalizer
    {
        public System.Globalization.CultureInfo CurrentCulture { get; set; } =
            System.Globalization.CultureInfo.GetCultureInfo("ar");

        public string GetString(string key) => key;

        public string GetString(string key, params object?[] args) =>
            $"{key}:{string.Join(",", args)}";

        public bool TryGetString(string key, out string value)
        {
            value = key;
            return true;
        }
    }

    [Fact]
    public void GroupedComboBoxGeneratesVisibleItemContainersUnderGroupHeaders()
    {
        WpfTestApp.Run(() =>
        {
            var items = new ObservableCollection<FetTeacherCandidateOption>
            {
                new(1, "أحمد الدمسيري ★ (مقترح)", "مقترح", "suggested", "MATH"),
                new(2, "خالد الناصري", "المادة نفسها: الرياضيات", "same-subject", "MATH"),
            };

            ICollectionView view = CollectionViewSource.GetDefaultView(items);
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FetTeacherCandidateOption.GroupLabel)));

            var combo = new ComboBox
            {
                ItemsSource = view,
                SelectedValuePath = nameof(FetTeacherCandidateOption.TeacherId),
                DisplayMemberPath = nameof(FetTeacherCandidateOption.DisplayText),
                IsDropDownOpen = true,
                Width = 260,
                Height = 36,
            };
            ScrollViewer.SetCanContentScroll(combo, false);
            VirtualizingPanel.SetIsVirtualizing(combo, false);
            combo.GroupStyle.Add(new GroupStyle());

            var window = new Window
            {
                Content = combo,
                Width = 320,
                Height = 240,
                ShowInTaskbar = false,
            };
            window.Show();
            combo.ApplyTemplate();
            combo.IsDropDownOpen = true;
            combo.UpdateLayout();
            var popup = combo.Template.FindName("PART_Popup", combo) as System.Windows.Controls.Primitives.Popup;
            popup?.Child?.Measure(new Size(260, 320));
            popup?.Child?.Arrange(new Rect(0, 0, 260, 320));
            popup?.Child?.UpdateLayout();

            try
            {
                var container0 = combo.ItemContainerGenerator.ContainerFromIndex(0) as ComboBoxItem;
                var container1 = combo.ItemContainerGenerator.ContainerFromIndex(1) as ComboBoxItem;

                Assert.NotNull(container0);
                Assert.NotNull(container1);
                Assert.Equal(Visibility.Visible, container0.Visibility);
                Assert.Equal(Visibility.Visible, container1.Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void FetSubjectMappingItemPreselectsSuggestionAndTracksChanges()
    {
        var item = new FetSubjectItem(
            "علوم 4",
            SubjectCode: null,
            MatchStatus: "suggested",
            SuggestedCode: "EARTH_SCIENCES",
            LessonCount: 4,
            TeacherCount: 1,
            TeacherNames: ["خديجة الدنا"]);

        var vmItem = new FetSubjectMappingItem(
            item,
            [new FetSubjectCatalogOption("EARTH_SCIENCES", "علوم الحياة والأرض")],
            [new FetSubjectCatalogOption("MATH", "الرياضيات")],
            Localizer);

        Assert.False(vmItem.IsMatchedInitially);
        Assert.Equal("EARTH_SCIENCES", vmItem.SelectedSubjectCode);
        Assert.True(vmItem.HasChanges);

        vmItem.SelectedSubjectCode = null;
        Assert.False(vmItem.HasChanges);
    }

    [Fact]
    public void FetTeacherMappingItemFiltersCandidatesBySelectedSubjectAndShowAllTeachers()
    {
        var unresolved = new FetUnresolvedTeacher(
            Key: "tafwij:أحمد دمسيري",
            SourceName: "أحمد دمسيري",
            MatchStatus: "unmatched",
            Subjects: ["الرياضيات"],
            Classes: ["2APIC-7"],
            Candidates:
            [
                new FetTeacherCandidate(10, "أحمد الدمسيري", "الرياضيات", "suggested", "الرياضيات", "MATH", 0.95),
                new FetTeacherCandidate(11, "سعيد المرابط", "الرياضيات", "same-subject", "الرياضيات", "MATH", null),
                new FetTeacherCandidate(12, "خديجة الدنا", "علوم الحياة والأرض", "other", "علوم الحياة والأرض", "EARTH_SCIENCES", null),
                new FetTeacherCandidate(13, "أستاذ بدون مادة", null, "unclassified", null, null, null),
            ],
            SubjectOptions:
            [
                new FetSubjectOption("MATH", "الرياضيات", 4, IsTeacherSubject: true),
                new FetSubjectOption("EARTH_SCIENCES", "علوم الحياة والأرض", 0, IsTeacherSubject: false),
            ],
            PreselectedTeacherId: 10,
            IsTemporaryName: false);

        var vmItem = new FetTeacherMappingItem(unresolved, Localizer);

        Assert.Equal("MATH", vmItem.SelectedSubjectCode);
        Assert.Equal(10, vmItem.SelectedTeacherId);
        Assert.False(vmItem.ShowAllTeachers);

        // Filtered to MATH + unclassified
        FetTeacherCandidateOption[] mathVisible = vmItem.CandidateOptionsView.Cast<FetTeacherCandidateOption>().ToArray();
        Assert.Contains(mathVisible, c => c.TeacherId == 10);
        Assert.Contains(mathVisible, c => c.TeacherId == 11);
        Assert.Contains(mathVisible, c => c.TeacherId == 13);
        Assert.DoesNotContain(mathVisible, c => c.TeacherId == 12);

        // Switch subject filter to EARTH_SCIENCES
        vmItem.SelectedSubjectCode = "EARTH_SCIENCES";
        FetTeacherCandidateOption[] earthVisible = vmItem.CandidateOptionsView.Cast<FetTeacherCandidateOption>().ToArray();
        Assert.Contains(earthVisible, c => c.TeacherId == 12);
        Assert.Contains(earthVisible, c => c.TeacherId == 13);
        Assert.DoesNotContain(earthVisible, c => c.TeacherId == 10);

        // Enable ShowAllTeachers
        vmItem.ShowAllTeachers = true;
        FetTeacherCandidateOption[] allVisible = vmItem.CandidateOptionsView.Cast<FetTeacherCandidateOption>().ToArray();
        Assert.Equal(4, allVisible.Length);
    }
}
