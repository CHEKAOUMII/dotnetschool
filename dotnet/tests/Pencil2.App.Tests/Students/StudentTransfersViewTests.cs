using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Pencil2.App.Shell;
using Pencil2.App.Students;
using Pencil2.App.Students.Views;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Pencil2.UI;
using Pencil2.UI.Controls;
using Pencil2.UI.Theming;
using Xunit;

namespace Pencil2.App.Tests.Students;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentTransfersViewTests
{
    private static readonly string[] YearOptions = ["2026/2027"];

    [Fact]
    public void ShellKeepsTheFullHeightSidebarSeparateFromTheTopBar() =>
        InBothThemes(() =>
        {
            var window = new ShellWindow
            {
                Width = 1280,
                Height = 800,
                ShowInTaskbar = false,
                DataContext = new
                {
                    SidebarWidth = ShellViewModel.SidebarExpandedWidth,
                    IsSidebarCollapsed = false,
                    CanBackup = true,
                    BackupButtonLabel = "نسخ احتياطي",
                    SchoolYearLabel = "السنة الدراسية",
                    SwitcherLabel = "السلك",
                    SchoolYearOptions = YearOptions,
                    SelectedSchoolYear = "2026/2027",
                },
            };
            try
            {
                window.Show();
                window.UpdateLayout();

                var yearSwitch = Assert.IsType<ComboBox>(window.FindName("SchoolYearSwitch"));
                var cycleSwitch = Assert.IsType<ComboBox>(window.FindName("CycleSwitch"));
                var backupButton = Assert.IsType<Button>(window.FindName("BackupButton"));
                Button themeButton = Assert.Single(
                    FindVisualChildren<Button>(window),
                    button => Equals(button.ToolTip, UiText.ThemeTooltip));

                double yearX = yearSwitch.PointToScreen(new Point()).X;
                double cycleX = cycleSwitch.PointToScreen(new Point()).X;
                double backupX = backupButton.PointToScreen(new Point()).X;
                double themeX = themeButton.PointToScreen(new Point()).X;

                var sidebar = Assert.IsType<Border>(window.FindName("Sidebar"));
                var topBar = Assert.IsType<Border>(window.FindName("TopBar"));
                var search = Assert.IsType<Button>(window.FindName("SearchButton"));
                Assert.True(themeX < search.PointToScreen(new Point()).X && search.PointToScreen(new Point()).X < cycleX);
                Assert.True(cycleX < yearX && yearX < backupX);
                Assert.Equal(2, Grid.GetRowSpan(sidebar));
                Assert.Equal(0, Grid.GetRow(sidebar));
                Assert.Equal(1, Grid.GetColumnSpan(topBar));
                Assert.Equal(sidebar.PointToScreen(new Point(sidebar.ActualWidth, 0)).X,
                    topBar.PointToScreen(new Point()).X, 1);
                Assert.True(backupButton.PointToScreen(new Point()).Y > yearSwitch.PointToScreen(new Point()).Y);
            }
            finally
            {
                window.Close();
            }
        });

    [Theory]
    [InlineData(false, "التلاميذ الوافدون", "المؤسسة الأصلية")]
    [InlineData(true, "التلاميذ المغادرون", "مؤسسة الاستقبال")]
    public void TransfersViewRendersSplitIdentityColumnsAndDocumentsBarInBothThemes(
        bool isDeparture, string expectedTitle, string expectedSchoolHeader) =>
        InBothThemes(() =>
        {
            StudentTransferRow pendingRow = SampleRow(1, "G181093016", "عبدالرحيم", "القادري", isDeparture,
                new DateOnly(2026, 11, 19), "إعدادية المهدي بن بركة", "إقليم: الصويرة", section: "", movementId: null);
            StudentTransferRow linkedRow = SampleRow(2, "G208106133", "يونس", "العماري", isDeparture,
                new DateOnly(2026, 9, 16), "الثانوية الإعدادية أحمد أمين", "إقليم: آسفي", section: "1APIC-5", movementId: 42);

            var state = new TransfersViewState(isDeparture, [pendingRow, linkedRow]);
            var view = new StudentTransfersView { DataContext = state };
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
                Assert.Equal(expectedTitle, scaffold.Title);
                Assert.Equal("سنة البيانات: 2026/2027", scaffold.Badge);

                DataGrid grid = Assert.Single(FindVisualChildren<DataGrid>(view));
                Assert.Equal(2, grid.FrozenColumnCount);
                Assert.Equal(["Transfer.StudentCode", "FullName", "Section", "OtherSchool",
                    "Transfer.OtherDirectorate", "Transfer.OtherAcademy", "Transfer.TransferDate",
                    "Transfer.TransferType", "IsPending"], grid.Columns.Select(c => c.SortMemberPath));
                Assert.Contains(
                    FindVisualChildren<DataGridColumnHeader>(grid)
                        .SelectMany(FindVisualChildren<TextBlock>)
                        .Select(tb => tb.Text),
                    text => text == expectedSchoolHeader);

                ToggleButton pendingToggle = Assert.Single(
                    FindVisualChildren<ToggleButton>(view),
                    toggle => AutomationProperties.GetName(toggle) == "في انتظار المطابقة فقط");
                Assert.False(pendingToggle.IsChecked);

                Assert.Contains(FindVisualChildren<TextBlock>(view), tb => tb.Text == "في الانتظار");
                Assert.Contains(FindVisualChildren<TextBlock>(view), tb => tb.Text == "مسجل في سجل الحركة");
                Assert.Contains(FindVisualChildren<TextBlock>(view), tb => tb.Text == "1APIC-5");
                window.Width = 960;
                window.UpdateLayout();
                grid.ScrollIntoView(pendingRow, grid.Columns[^1]);
                window.UpdateLayout();
                Assert.True(grid.Columns[6].ActualWidth >= 120);
                Assert.True(grid.Columns[7].ActualWidth >= 110);
                Assert.Contains(FindVisualChildren<TextBlock>(grid), tb => tb.Text == "19/11/2026");
                Assert.Contains(FindVisualChildren<TextBlock>(grid), tb => tb.Text == "تحويل فردي");
                window.Width = 1280;
                window.UpdateLayout();

                state.Select(pendingRow);
                window.UpdateLayout();

                TextBox certBox = Assert.Single(
                    FindVisualChildren<TextBox>(view),
                    tb => AutomationProperties.GetName(tb) == "رقم شهادة المغادرة");
                Assert.True(certBox.IsVisible);

                // A collapsed FormField does not materialize its child in the visual tree.
                TextBox requestBox = Assert.IsType<TextBox>(view.FindName("TransferRequestNumber"));
                Assert.Equal("رقم طلب التحويل", AutomationProperties.GetName(requestBox));
                Assert.Equal(isDeparture, requestBox.IsVisible);
            }
            finally
            {
                window.Close();
            }
        });

    private static StudentTransferRow SampleRow(
        int id, string code, string given, string family, bool isDeparture,
        DateOnly date, string otherSchool, string directorate, string section, int? movementId) =>
        new(
            new StudentTransfer
            {
                Id = id,
                StudentCode = code,
                GivenName = given,
                FamilyName = family,
                Direction = isDeparture ? MovementType.Departure : MovementType.Arrival,
                TransferDate = date,
                TransferType = "تحويل فردي",
                OriginSchool = isDeparture ? "مؤسستنا" : otherSchool,
                ReceivingSchool = isDeparture ? otherSchool : "مؤسستنا",
                OtherDirectorate = directorate,
                Level = "الأولى إعدادي مسار دولي",
                SchoolYear = "2026/2027",
                MovementId = movementId,
            },
            section,
            "M");

    private static void InBothThemes(Action body)
    {
        string path = Path.Combine(Path.GetTempPath(), "pencil2-transfers-" + Guid.NewGuid().ToString("N") + ".json");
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

    private sealed class TransfersViewState(bool isDeparture, IReadOnlyList<StudentTransferRow> rows) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public bool IsDeparture => isDeparture;
        public string Title => isDeparture ? "التلاميذ المغادرون" : "التلاميذ الوافدون";
        public string OtherSchoolLabel => isDeparture ? "مؤسسة الاستقبال" : "المؤسسة الأصلية";
        public string CorrespondenceLabel => isDeparture ? "إرسال ملفات المؤسسة" : "طلب ملفات المؤسسة";
        public string DocumentsLabel => isDeparture ? "بيانات شهادة المغادرة وطلب التحويل" : "بيانات شهادة المغادرة";
        public string SchoolYear { get; } = "2026/2027";
        public string Search { get; set; } = "";
        public string LevelFilter { get; set; } = "";
        public string SectionFilter { get; set; } = "";
        public TransferInstitutionOption SchoolFilter { get; set; } = TransferInstitutionOption.All;
        public bool PendingOnly { get; set; }
        public IReadOnlyList<string> Levels { get; } = ["", "الأولى إعدادي مسار دولي"];
        public IReadOnlyList<string> Sections { get; } = ["", "1APIC-5"];
        public IReadOnlyList<TransferInstitutionOption> Schools { get; } = [TransferInstitutionOption.All];
        public IReadOnlyList<StudentTransferRow> Rows => rows;
        public StudentTransferRow? Selected { get; set; }
        public bool HasSelection => Selected is not null;
        public bool HasReview { get; }
        public bool IsBusy { get; }
        public bool IsEmpty => rows.Count == 0;
        public bool CanWrite { get; } = true;
        public bool HasActiveFilters => PendingOnly;
        public string Message { get; } = "";
        public string CertificateNumber { get; set; } = "";
        public DateTime? CertificateDate { get; set; }
        public string RequestNumber { get; set; } = "";
        public DateTime? RequestDate { get; set; }
        public int ShownCount => rows.Count;
        public int TotalCount => rows.Count;
        public int PendingCount => rows.Count(r => r.IsPending);
        public int AllPendingCount => rows.Count(r => r.IsPending);
        public int SameDirectorateCount { get; }
        public int SameAcademyCount { get; }
        public int MaleCount => rows.Count(r => r.Gender == "M");
        public int FemaleCount => rows.Count(r => r.Gender == "F");

        public void Select(StudentTransferRow? row)
        {
            Selected = row;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasSelection)));
        }
    }
}
