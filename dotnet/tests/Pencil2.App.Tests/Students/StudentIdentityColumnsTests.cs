using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Pencil2.App.Correspondence.Views;
using Pencil2.App.Councils.Views;
using Pencil2.App.Navigation;
using Pencil2.App.Students.Views;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Xunit;
using static Pencil2.App.Correspondence.SchoolFileCorrespondenceViewModel;

namespace Pencil2.App.Tests.Students;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentIdentityColumnsTests
{
    private static readonly string[] CouncilFields =
    [
        "Dto.ClassRank", "Dto.ClassCohortSize", "ClassTieText",
        "Dto.LevelRank", "Dto.LevelCohortSize", "LevelTieText", "MissingSummaryText", "Dto.CouncilNote",
    ];

    [Fact]
    public void ArrivalsDeparturesSchoolFileAndClassCouncilUseTheSplitTables()
    {
        Assert.Equal(typeof(StudentTransfersView), View("students-arrivals"));
        Assert.Equal(typeof(StudentTransfersView), View("students-departures"));
        Assert.Equal(typeof(SchoolFileCorrespondenceView), View("school-file-request"));
        Assert.Equal(typeof(SchoolFileCorrespondenceView), View("school-file-send"));
        Assert.Equal(typeof(ClassCouncilView), View("class-council"));
    }

    [Fact]
    public void MassarCodeAndFullNameAreDistinctSortableColumns()
    {
        StudentTransferRow ahmad = Transfer("M100", "أحمد", "علي");
        StudentTransferRow mohamed = Transfer("M200", "محمد", "سعيد");
        SchoolFileQueueRow queueAhmad = new(ahmad, null, 0);
        SchoolFileQueueRow queueMohamed = new(mohamed, null, 0);
        SchoolFileHistoryRow historyAhmad = History("M100", "أحمد علي");
        SchoolFileHistoryRow historyMohamed = History("M200", "محمد سعيد");
        WpfTestApp.Run(() =>
        {
            AssertSorts(ahmad, mohamed, "Transfer.StudentCode", row => row.Transfer.StudentCode);
            AssertSorts(ahmad, mohamed, "FullName", row => row.FullName);
            AssertSorts(queueAhmad, queueMohamed, "Candidate.Transfer.StudentCode", row => row.Candidate.Transfer.StudentCode);
            AssertSorts(queueAhmad, queueMohamed, "Candidate.FullName", row => row.Candidate.FullName);
            AssertSorts(historyAhmad, historyMohamed, "Letter.StudentCode", row => row.Letter.StudentCode);
            AssertSorts(historyAhmad, historyMohamed, "Letter.StudentName", row => row.Letter.StudentName);
            DataGrid transfers = ShowSingleGrid(new StudentTransfersView());
            Assert.Equal(9, transfers.Columns.Count);
            AssertIdentityColumns(transfers, codeIndex: 0, "Transfer.StudentCode", "FullName");

            var schoolFiles = new SchoolFileCorrespondenceView();
            Window schoolWindow = Show(schoolFiles);
            try
            {
                DataGrid queue = Assert.IsType<DataGrid>(schoolFiles.FindName("QueueGrid"));
                Assert.Equal(11, queue.Columns.Count);
                AssertIdentityColumns(queue, codeIndex: 1, "Candidate.Transfer.StudentCode", "Candidate.FullName");

                TabControl tabs = Assert.Single(FindVisualChildren<TabControl>(schoolFiles));
                tabs.SelectedIndex = 1;
                schoolWindow.UpdateLayout();

                DataGrid history = Assert.IsType<DataGrid>(schoolFiles.FindName("HistoryGrid"));
                Assert.Equal(19, history.Columns.Count);
                AssertIdentityColumns(history, codeIndex: 0, "Letter.StudentCode", "Letter.StudentName");
            }
            finally
            {
                schoolWindow.Close();
            }

            DataGrid council = ShowSingleGrid(new ClassCouncilView());
            Assert.Equal(2, council.FrozenColumnCount);
            foreach (string path in CouncilFields)
            {
                Assert.Single(council.Columns.OfType<DataGridTextColumn>(),
                    column => ((Binding)column.Binding).Path.Path == path);
            }
            AssertIdentityColumns(council, codeIndex: 0, "StudentCode", "StudentName");
        });
    }

    private static void AssertIdentityColumns(DataGrid grid, int codeIndex, string codePath, string namePath)
    {
        Assert.All(grid.Columns, column =>
            Assert.True(column.MinWidth >= 48, $"Column {column.Header} can collapse on narrow screens."));
        Assert.DoesNotContain(grid.Columns.Cast<DataGridColumn>(), column => Equals(column.Header, "التلميذ"));

        DataGridTextColumn code = Assert.IsType<DataGridTextColumn>(grid.Columns[codeIndex]);
        DataGridTextColumn name = Assert.IsType<DataGridTextColumn>(grid.Columns[codeIndex + 1]);
        AssertBoundColumn(code, "رمز مسار", codePath, 118);
        AssertBoundColumn(name, "الاسم الكامل", namePath, 160);

        Style number = Assert.IsType<Style>(System.Windows.Application.Current.FindResource("Ui.Cell.Number"));
        Assert.Same(number, code.ElementStyle);
        Assert.Equal(128, code.Width.Value);
        Assert.Equal(DataGridLengthUnitType.Pixel, code.Width.UnitType);

        Assert.Same(System.Windows.Application.Current.FindResource("Ui.Cell.StudentName"), name.ElementStyle);
        Assert.Equal(DataGridLengthUnitType.Star, name.Width.UnitType);
    }

    private static void AssertBoundColumn(DataGridTextColumn column, string header, string path, double minWidth)
    {
        Assert.Equal(header, column.Header);
        Assert.True(column.CanUserSort);
        Assert.Equal(path, column.SortMemberPath);
        Binding binding = Assert.IsType<Binding>(column.Binding);
        Assert.Equal(path, binding.Path.Path);
        Assert.Equal(minWidth, column.MinWidth);
    }

    private static void AssertSorts<T>(T left, T right, string path, Func<T, string> text)
        where T : class
    {
        int comparison = Comparer<string>.Default.Compare(text(left), text(right));
        Assert.NotEqual(0, comparison);
        T lower = comparison < 0 ? left : right;
        T higher = ReferenceEquals(lower, left) ? right : left;

        var view = new ListCollectionView(new List<T> { higher, lower });
        view.SortDescriptions.Add(new SortDescription(path, ListSortDirection.Ascending));
        Assert.Same(lower, view.GetItemAt(0));
        Assert.Same(higher, view.GetItemAt(1));
    }

    private static DataGrid ShowSingleGrid(FrameworkElement view)
    {
        Window window = Show(view);
        try
        {
            return Assert.Single(FindVisualChildren<DataGrid>(view));
        }
        finally
        {
            window.Close();
        }
    }

    private static Window Show(FrameworkElement view)
    {
        var window = new Window
        {
            Content = view,
            Width = 1280,
            Height = 800,
            ShowInTaskbar = false,
            ShowActivated = false, Left = -10000, Top = -10000,
            Style = (Style)System.Windows.Application.Current.FindResource("Ui.Window"),
        };
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static Type View(string pageId) =>
        Assert.Single(PageRegistrations.All, entry => entry.PageId == pageId).ViewType;

    private static StudentTransferRow Transfer(string code, string given, string family) =>
        new(
            new StudentTransfer
            {
                StudentCode = code,
                GivenName = given,
                FamilyName = family,
                Direction = MovementType.Arrival,
                TransferDate = new DateOnly(2026, 9, 1),
                OriginSchool = "إعدادية المهدي بن بركة",
                ReceivingSchool = "مؤسستنا",
                SchoolYear = "2026/2027",
            },
            "1APIC-1",
            "M");

    private static SchoolFileHistoryRow History(string code, string name) =>
        new(new SchoolFileLetter { StudentCode = code, StudentName = name, Reference = code }, 1);

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            if (child is Visual visual)
            {
                foreach (T nested in FindVisualChildren<T>(visual))
                {
                    yield return nested;
                }
            }
        }
    }
}
