using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Tests.TestSupport;
using Pencil2.UI;
using Pencil2.UI.Controls;
using Xunit;

namespace Pencil2.App.Tests.Theming;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class UiControlRemediationTests
{
    [Fact]
    public void PagerControlUpdatesPrevNextEnabledWhenCommandsAssignedAfterTemplateAndHandlesNegativeTotal()
    {
        WpfTestApp.Run(() =>
        {
            var pager = new PagerControl
            {
                Page = 2,
                TotalPages = 3,
                Total = 50,
                PageSize = 20,
            };
            var window = HiddenWindow(pager);
            try
            {
                window.Show();
                window.UpdateLayout();

                var prev = Assert.IsType<Button>(pager.Template.FindName("PART_Previous", pager));
                var next = Assert.IsType<Button>(pager.Template.FindName("PART_Next", pager));
                var range = Assert.IsType<TextBlock>(pager.Template.FindName("PART_Range", pager));

                Assert.False(prev.IsEnabled);
                Assert.False(next.IsEnabled);

                pager.PrevCommand = new RelayCommand(() => { });
                pager.NextCommand = new RelayCommand(() => { });
                window.UpdateLayout();

                Assert.True(prev.IsEnabled);
                Assert.True(next.IsEnabled);

                pager.Total = -5;
                window.UpdateLayout();
                Assert.Equal(UiText.NoResults, range.Text);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void PageScaffoldUpdatesIsCompactOnRenderSizeChangedNotMeasure()
    {
        WpfTestApp.Run(() =>
        {
            var scaffold = new PageScaffold { Title = "عنوان" };

            scaffold.Measure(new Size(500, 800));
            Assert.False(scaffold.IsCompact);

            var window = HiddenWindow(scaffold, width: 500);
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.True(scaffold.IsCompact);

                window.Width = 1000;
                window.UpdateLayout();
                Assert.False(scaffold.IsCompact);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void DetailDrawerPreservesDrawerLogicalChildWhenSharedContentChangesAndClearsOpenerOnUnload()
    {
        WpfTestApp.Run(() =>
        {
            var shared = new TextBlock { Text = "Shared" };
            var logicalDrawer = new DetailDrawer
            {
                Content = shared,
                DrawerContent = shared,
            };
            logicalDrawer.Content = new TextBlock { Text = "Replacement" };
            Assert.Contains(shared, LogicalTreeHelper.GetChildren(logicalDrawer).Cast<object>());

            var firstButton = new Button { Content = "First" };
            var opener = new Button { Content = "Opener" };
            var drawer = new DetailDrawer
            {
                Content = new StackPanel { Children = { firstButton, opener } },
                DrawerContent = new TextBox(),
            };
            var host = new Grid { Children = { drawer } };
            var window = HiddenWindow(host, width: 400);
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.True(opener.Focus());

                drawer.IsOpen = true;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

                // Unloading clears retained opener reference.
                host.Children.Remove(drawer);
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

                host.Children.Add(drawer);
                window.UpdateLayout();

                drawer.IsOpen = false;
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

                Assert.NotSame(opener, Keyboard.FocusedElement);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static Window HiddenWindow(object content, double width = 600) => new()
    {
        Content = content,
        Width = width,
        Height = 400,
        WindowStyle = WindowStyle.None,
        ResizeMode = ResizeMode.NoResize,
        ShowActivated = false,
        ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.Manual,
        Left = -10000,
        Top = -10000,
    };
}
