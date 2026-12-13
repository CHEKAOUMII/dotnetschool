using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Teachers;
using Pencil2.App.Teachers.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;
using Pencil2.UI.Controls;
using Pencil2.UI.Theming;
using Xunit;

namespace Pencil2.App.Tests.Teachers;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class TeachersViewLayoutTests
{
    private const string CurrentYear = "2026/2027";

    [Fact]
    public void TeacherRoleOrSubjectConverterFormatsTeachingAndAdminStaff()
    {
        var converter = new TeacherRoleOrSubjectConverter();

        var teacher = new TeacherListItem(
            1, "أحمد القداوي", "1960106", "الرياضيات", TeacherScopeType.TeachingAssignment, false,
            FunctionTitle: "مدرس");
        var admin = new TeacherListItem(
            2, "سعيد الناظر", "111222", null, TeacherScopeType.InstitutionWide, false,
            FunctionTitle: "الناظر");
        var blank = new TeacherListItem(
            3, "موظف", null, null, TeacherScopeType.TeachingAssignment, false,
            FunctionTitle: null);

        Assert.Equal("الرياضيات", converter.Convert(teacher, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("الناظر", converter.Convert(admin, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("الناظر", converter.Convert(admin with { Subject = "الرياضيات" }, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("مدرس", converter.Convert(teacher with { Subject = " " }, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("الرياضيات", converter.Convert(teacher with { FunctionTitle = null }, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("—", converter.Convert(blank, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("—", converter.Convert(null, typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task CategoryKpisHeaderBadgeAndAdvancedFilterStateWork()
    {
        Teacher[] roster =
        [
            new() { Id = 1, SchoolYear = CurrentYear, FullName = "أحمد القداوي", Ppr = "1960106", Gender = "ذكر", Subject = "الرياضيات", Cadre = "الثانوي التأهيلي", Echelon = 4, FunctionTitle = "مدرس", Source = TeacherQuery.SourceMinistryFile },
            new() { Id = 2, SchoolYear = CurrentYear, FullName = "اجاعة أمينة", Ppr = "2369333", Gender = "أنثى", Subject = "الرياضيات", Cadre = "الثانوي الإعدادي", Echelon = 1, FunctionTitle = "مدرس", Source = TeacherQuery.SourceMinistryFile, IsSurplus = true },
            new() { Id = 3, SchoolYear = CurrentYear, FullName = "محمد المدير", Ppr = "1000001", Gender = "ذكر", Cadre = "متصرف تربوي", FunctionTitle = "المدير", Source = TeacherQuery.SourceManual },
        ];

        using TeachersViewModel vm = CreateViewModel(roster);
        await vm.RefreshAsync();

        Assert.Equal("2026/2027، الثانوي الإعدادي", vm.HeaderBadge);
        Assert.Equal(3, vm.Stats.Total);
        Assert.Equal(2, vm.TeachingCount);
        Assert.Equal(1, vm.AdministrativeCount);
        Assert.Equal("2 / 1", vm.GenderRatioText);
        Assert.True(vm.IsAllCategoriesSelected);
        Assert.False(vm.IsTeachingCategorySelected);
        Assert.False(vm.IsAdministrativeCategorySelected);
        Assert.True(vm.HasSurplus);
        Assert.False(vm.ShowAdvancedFilters);
        Assert.False(vm.HasAdvancedFiltersActive);
        Assert.Equal("كل المواد والمهام", vm.SubjectOptions[0].Label);

        // Filter to teaching staff
        vm.SelectCategoryCommand.Execute(TeacherQuery.FunctionTeaching);
        Assert.True(vm.IsTeachingCategorySelected);
        Assert.False(vm.IsAllCategoriesSelected);
        Assert.Equal(2, vm.FilteredCount);

        // Toggle same category back to all
        vm.SelectCategoryCommand.Execute(TeacherQuery.FunctionTeaching);
        Assert.True(vm.IsAllCategoriesSelected);
        Assert.Equal(3, vm.FilteredCount);

        // Filter to administrative staff, then switch to surplus, then reset to all
        vm.SelectCategoryCommand.Execute(TeacherQuery.FunctionNonTeaching);
        Assert.True(vm.IsAdministrativeCategorySelected);
        Assert.Single(vm.PagedRows);

        vm.ToggleSurplusOnly();
        Assert.True(vm.SurplusOnly);
        Assert.False(vm.IsAllCategoriesSelected);
        Assert.False(vm.IsAdministrativeCategorySelected);

        vm.SelectCategoryCommand.Execute(string.Empty);
        Assert.True(vm.IsAllCategoriesSelected);
        Assert.False(vm.SurplusOnly);
        Assert.Equal(3, vm.FilteredCount);

        // Advanced filter indicator tracks cadre/source/review filters and clears
        vm.CadreFilter = "الثانوي الإعدادي";
        Assert.True(vm.HasAdvancedFiltersActive);
        vm.ClearFiltersCommand.Execute(null);
        Assert.False(vm.HasAdvancedFiltersActive);
    }

    [Fact]
    public async Task TeachersViewRendersEightColumnsKpisAndFallbacksInBothThemes()
    {
        Teacher[] roster =
        [
            new()
            {
                Id = 1,
                SchoolYear = CurrentYear,
                FullName = "أحمد القداوي",
                Ppr = "1960106",
                Gender = "ذكر",
                Subject = "الرياضيات",
                Cadre = "الثانوي التأهيلي",
                Echelon = 4,
                Phone = null,
                FunctionTitle = "مدرس",
                Source = TeacherQuery.SourceMinistryFile,
            },
            new()
            {
                Id = 2,
                SchoolYear = CurrentYear,
                FullName = "سعيد الناظر",
                Ppr = "1000002",
                Gender = "ذكر",
                Cadre = null,
                Phone = "0650385675",
                FunctionTitle = "الناظر",
                Source = TeacherQuery.SourceManual,
            },
        ];

        using TeachersViewModel vm = CreateViewModel(roster);
        await vm.RefreshAsync();

        InBothThemes(() =>
        {
            var view = new TeachersView { DataContext = vm };
            var window = new Window
            {
                Content = view,
                Width = 1280,
                Height = 800,
                ShowInTaskbar = false,
                Style = (Style)global::System.Windows.Application.Current.FindResource("Ui.Window"),
            };

            try
            {
                window.Show();
                window.UpdateLayout();

                PageScaffold scaffold = Assert.Single(FindVisualChildren<PageScaffold>(view));
                Assert.Equal("قائمة الموظفين", scaffold.Title);
                Assert.Equal("2026/2027، الثانوي الإعدادي", scaffold.Badge);

                var addButton = Assert.IsType<Button>(view.FindName("AddTeacherButton"));
                Assert.Equal("إضافة موظف", addButton.Content);

                var previewButton = Assert.Single(FindVisualChildren<Button>(view),
                    b => AutomationProperties.GetName(b) == "معاينة لائحة الأساتذة بصيغة PDF");
                Assert.Equal("معاينة PDF", previewButton.Content);
                Assert.Same(vm.PdfPreviewCommand, previewButton.Command);
                Assert.NotNull(previewButton.ContextMenu);
                Assert.Contains(previewButton.ContextMenu.Items.OfType<MenuItem>(),
                    item => System.Windows.Data.BindingOperations.GetBinding(item, MenuItem.CommandProperty)?.Path.Path
                        == nameof(vm.RefreshCommand));

                var importButton = Assert.Single(FindVisualChildren<Button>(view),
                    b => AutomationProperties.GetName(b) == "استيراد لائحة الأساتذة");
                Assert.Equal("استيراد", importButton.Content);
                Assert.Same(vm.OpenImportCommand, importButton.Command);

                // In the RTL header, PDF preview sits closest to the title, then
                // import, then the extra Add action.
                double previewX = previewButton.PointToScreen(new Point()).X;
                double importX = importButton.PointToScreen(new Point()).X;
                double addX = addButton.PointToScreen(new Point()).X;
                Assert.True(previewX > importX && importX > addX,
                    $"Expected preview > import > add X positions; got {previewX:0.#}, {importX:0.#}, {addX:0.#}.");

                DataGrid grid = Assert.Single(
                    FindVisualChildren<DataGrid>(view),
                    g => AutomationProperties.GetName(g) == "جدول الموظفين");
                Assert.Equal(8, grid.Columns.Count);

                Assert.Contains(FindVisualChildren<TextBlock>(view), tb => tb.Text == "كل الموظفين");
                Assert.Contains(FindVisualChildren<TextBlock>(view), tb => tb.Text == "الأساتذة");
                Assert.Contains(FindVisualChildren<TextBlock>(view), tb => tb.Text == "الإداريون");
                Assert.Contains(FindVisualChildren<TextBlock>(view), tb => tb.Text == "أساتذة فائضون");

                Assert.Contains(FindVisualChildren<TextBlock>(grid), tb => tb.Text == "أستاذ");
                Assert.Contains(FindVisualChildren<TextBlock>(grid), tb => tb.Text == "إداري");
                Assert.Contains(FindVisualChildren<TextBlock>(grid), tb => tb.Text == "الرياضيات");
                Assert.Contains(FindVisualChildren<TextBlock>(grid), tb => tb.Text == "الناظر");
                Assert.Contains(FindVisualChildren<TextBlock>(grid), tb => tb.Text == "غير محدد");
                Assert.Contains(FindVisualChildren<TextBlock>(grid), tb => tb.Text == "غير مسجل");

                Assert.Equal(2, FindVisualChildren<Button>(grid).Count(b =>
                    AutomationProperties.GetName(b) == "عرض بطاقة الأستاذ"));
            }
            finally
            {
                view.DataContext = null;
                window.Close();
            }
        });
    }

    private static TeachersViewModel CreateViewModel(IReadOnlyList<Teacher> teachers)
    {
        var actor = TestActorProvider.Admin();
        var clock = TimeProvider.System;
        var guard = new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var service = new TeacherService(new StubTeacherRepository(teachers), actor, clock, guard: guard);
        var affiliations = new AffiliationService(new StubAffiliationRepository(), actor, new StubUnitOfWork(), guard);
        return new TeachersViewModel(
            service,
            affiliations,
            new RecordingErrorSink(),
            timeProvider: clock,
            actorProvider: actor)
        {
            SchoolYear = CurrentYear,
        };
    }

    private static void InBothThemes(Action body)
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-teachers-layout-" + Guid.NewGuid().ToString("N") + ".json");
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
                        body();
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

    private sealed class StubTeacherRepository(IReadOnlyList<Teacher> rows) : ITeacherRepository
    {
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) => rows;
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public Teacher? Find(int id, CancellationToken ct = default) => rows.FirstOrDefault(t => t.Id == id);
        public int Add(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void Update(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => throw new NotSupportedException();
        public void SoftDelete(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class StubAffiliationRepository : IAffiliationRepository
    {
        public Task<TeacherCycleAffiliation?> FindAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<TeacherCycleAffiliation?>(null);
        public Task<IReadOnlyList<TeacherCycleAffiliation>> ListForTeacherAsync(int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TeacherCycleAffiliation>>([]);
        public Task<Teacher?> FindTeacherAsync(int teacherId, CancellationToken ct = default) =>
            Task.FromResult<Teacher?>(null);
        public Task<bool> IsKnownCycleAsync(string cycleCode, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> IsInstitutionCycleAsync(string cycleCode, CancellationToken ct = default) => Task.FromResult(false);
        public Task UpsertAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteManualAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.CompletedTask;
        public Task AuditAsync(string kind, int teacherId, string schoolYear, string source, IReadOnlyList<string> cycles, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }
}
