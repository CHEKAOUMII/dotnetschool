using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.ImportCenter;
using Pencil2.App.ImportCenter.Views;
using Pencil2.App.Navigation;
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
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;
using Pencil2.UI;
using Pencil2.UI.Controls;
using Pencil2.UI.Gallery;
using Pencil2.UI.Theming;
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
                .SignIn(new SessionUser(1, "admin", null, WellKnownRoles.Admin));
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
    public void ShellWindowLoadsInBothThemes() =>
        InBothThemes(() => ShowAndClose(new ShellWindow()));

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

    private static void Layout(FrameworkElement element)
    {
        element.Measure(new Size(1280, 800));
        element.Arrange(new Rect(0, 0, 1280, 800));
        element.UpdateLayout();
    }

    private sealed class ImportSectionsState : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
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
            .SignIn(new SessionUser(1, "admin", null, WellKnownRoles.Admin));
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
            DataGrid grid = Assert.Single(FindVisualChildren<DataGrid>(expander));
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
