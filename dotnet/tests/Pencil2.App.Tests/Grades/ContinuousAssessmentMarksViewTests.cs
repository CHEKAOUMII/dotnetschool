using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Pencil2.App.Common.Session;
using Pencil2.App.Grades;
using Pencil2.App.Grades.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Grades;
using Pencil2.UI.Theming;
using Xunit;

namespace Pencil2.App.Tests.Grades;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class ContinuousAssessmentMarksViewTests
{
    [Fact]
    public void TheSheetIsRightToLeftVirtualizedAndScrollsHorizontally()
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-marks-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            WpfTestApp.Run(() =>
            {
                var themes = new ThemeManager(path);
                try
                {
                    themes.SetTheme(AppTheme.Light);
                    using ContinuousAssessmentMarksViewModel model = LoadedViewModel();
                    var view = new ContinuousAssessmentMarksView { DataContext = model };
                    view.Measure(new Size(1280, 800));
                    view.Arrange(new Rect(0, 0, 1280, 800));
                    view.UpdateLayout();

                    Assert.Equal(FlowDirection.RightToLeft, view.FlowDirection);
                    DataGrid grid = FindGrid(view);
                    Assert.Equal("جدول نقاط المراقبة المستمرة", AutomationProperties.GetName(grid));
                    Assert.True(grid.EnableRowVirtualization);
                    Assert.True(grid.EnableColumnVirtualization);
                    Assert.Equal(ScrollBarVisibility.Auto, ScrollViewer.GetHorizontalScrollBarVisibility(grid));
                    Assert.Equal(16, grid.Columns.Count);
                    Assert.True(grid.Columns.Sum(column => column.MinWidth) > 1280);
                    Assert.Contains(grid.Columns, column => HeaderText(column) == "الفرض الأول");
                    Assert.Contains(grid.Columns, column => HeaderText(column) == "الفرض 12");
                    Assert.True(Index(grid, "الفرض 9") < Index(grid, "الفرض 10"));
                    Assert.Contains(Names(view), name => name == "تصفية حسب المستوى");
                    Assert.Contains(Names(view), name => name == "اختيار القسم");
                    Assert.Contains(Names(view), name => name == "اختيار الدورة");
                    Assert.Contains(Names(view), name => name == "اختيار المادة");
                    Assert.Contains(Names(view), name => name == "اختيار الفرض أو النشاط");
                    Assert.Contains(Names(view), name => name == "عرض التلاميذ الذين لديهم صفر في فرض");
                    Assert.Contains(Names(view), name => name == "تصفية حسب التقدير");
                    Assert.Contains(Names(view), name => name == "البحث بالاسم أو رمز مسار");
                    Assert.Contains(Names(view), name => name == "تحديث نقاط المراقبة المستمرة");
                    Assert.Contains(Names(view), name => name == "سنة البيانات وتاريخ الحساب المرجعي");

                    var picker = Assert.IsType<ComboBox>(FindNamed(view, "AssessmentPicker"));
                    picker.SelectedValue = "ACTIVITIES";
                    Assert.Equal("ACTIVITIES", model.SelectedAssessment);
                    Assert.Equal(4, grid.Columns.Count);
                    Assert.Contains(grid.Columns, column => HeaderText(column) == "الأنشطة المندمجة");
                    Assert.Contains(grid.Columns, column => HeaderText(column) == "معدل المادة");
                    picker.SelectedValue = string.Empty;

                    themes.SetTheme(AppTheme.Dark);
                    view.Measure(new Size(1280, 800));
                    view.Arrange(new Rect(0, 0, 1280, 800));
                    view.UpdateLayout();
                    Assert.Equal(16, grid.Columns.Count);
                }
                finally
                {
                    themes.SetTheme(AppTheme.Light);
                }
            });
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private static ContinuousAssessmentMarksViewModel LoadedViewModel()
    {
        var columns = new List<ContinuousAssessmentColumn>();
        for (int number = 1; number <= 12; number++)
        {
            string header = number switch
            {
                1 => "الفرض الأول",
                9 => "الفرض 9",
                10 => "الفرض 10",
                12 => "الفرض 12",
                _ => "الفرض " + number,
            };
            columns.Add(new ContinuousAssessmentColumn("EXAM_" + number, header));
        }
        columns.Add(new ContinuousAssessmentColumn("ACTIVITIES", "الأنشطة المندمجة"));

        var row = new ContinuousAssessmentMarksRow(
            "M1",
            "سلمى",
            columns.Select(column => new ContinuousAssessmentCell(column.Key, ContinuousAssessmentCellKind.Empty, null, "—")).ToArray(),
            "—",
            null,
            ContinuousAssessmentCellKind.Empty);
        var vm = new ContinuousAssessmentMarksViewModel(new SheetQuery(columns, [row]), new YearDouble(), new RecordingErrorSink());
        vm.ActivateAsync().GetAwaiter().GetResult();
        vm.SelectedSection = "1APIC-1";
        vm.SelectedSemester = "1";
        vm.SelectedSubject = "ARABIC";
        vm.PendingLoad.GetAwaiter().GetResult();
        return vm;
    }

    private static DataGrid FindGrid(DependencyObject root) =>
        FindNamed(root, "MarksGrid") as DataGrid
        ?? throw new InvalidOperationException("Missing MarksGrid");

    private static FrameworkElement? FindNamed(DependencyObject root, string name)
    {
        if (root is FrameworkElement element && element.Name == name)
        {
            return element;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            FrameworkElement? found = FindNamed(VisualTreeHelper.GetChild(root, index), name);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static IEnumerable<string> Names(DependencyObject root)
    {
        if (root is UIElement element)
        {
            string name = AutomationProperties.GetName(element);
            if (name.Length > 0)
            {
                yield return name;
            }
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            foreach (string name in Names(VisualTreeHelper.GetChild(root, index)))
            {
                yield return name;
            }
        }
    }

    private static string HeaderText(DataGridColumn column) =>
        column.Header is TextBlock block ? block.Text : column.Header?.ToString() ?? string.Empty;

    private static int Index(DataGrid grid, string header) =>
        grid.Columns.ToList().FindIndex(column => HeaderText(column) == header);

    private sealed class SheetQuery(IReadOnlyList<ContinuousAssessmentColumn> columns, IReadOnlyList<ContinuousAssessmentMarksRow> rows)
        : IContinuousAssessmentMarksQuery
    {
        public Task<ContinuousAssessmentMarksCatalog> GetCatalogAsync(
            string schoolYear, string? sectionKey, CancellationToken ct = default) =>
            Task.FromResult(new ContinuousAssessmentMarksCatalog(
                schoolYear,
                "secondary_collegial",
                [new ContinuousAssessmentFilterOption("1APIC-1", "1APIC-1")],
                [new ContinuousAssessmentFilterOption("ARABIC", "اللغة العربية")],
                false));

        public Task<ContinuousAssessmentMarksSheet> GetSheetAsync(
            ContinuousAssessmentMarksRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ContinuousAssessmentMarksSheet(
                false,
                "07/12/2026 (تاريخ اليوم)",
                true,
                true,
                true,
                "07/12/2026 (تاريخ اليوم)",
                null,
                columns,
                rows));
    }

    private sealed class YearDouble : ISchoolYearProvider
    {
        public event Action<string>? ActiveYearChanged;
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>("2026/2027");
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(["2026/2027"]);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }
}
