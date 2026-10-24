using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Settings;
using Pencil2.App.Shell;
using Pencil2.App.Startup;
using Pencil2.App.Students.Views;
using Pencil2.App.Teachers.Views;
using Pencil2.App.Tests.TestSupport;
using Pencil2.App.UnresolvedWorklist;
using Pencil2.Application.Auth;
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

    [Fact]
    public void ShellWindowLoadsInBothThemes() =>
        InBothThemes(() => ShowAndClose(new ShellWindow()));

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

    private static void ShowAndClose(Window window)
    {
        window.ShowInTaskbar = false;
        window.Show();
        window.UpdateLayout();
        window.Close();
    }
}
