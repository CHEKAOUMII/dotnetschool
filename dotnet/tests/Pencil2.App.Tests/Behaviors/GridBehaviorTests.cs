using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Pencil2.UI.Behaviors;
using Pencil2.UI.Accessibility;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Behaviors;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class GridBehaviorTests
{
    [Theory]
    [InlineData(Key.Left, 0, 3)]
    [InlineData(Key.Right, 3, 0)]
    [InlineData(Key.Home, 3, 0)]
    [InlineData(Key.End, 0, 3)]
    public void RovingGridSkipsUnavailableCellsInRightToLeftDirection(Key key, int startColumn, int expectedColumn)
    {
        var target = RovingGridBehavior.ResolveEnabledDestination(new(0, startColumn), key,
            FlowDirection.RightToLeft, 1, 4, coordinate => coordinate.Column is 0 or 3);

        Assert.Equal(new RovingGridCoordinate(0, expectedColumn), target);
    }

    [Fact]
    public void RtlAndLtrArrowMappingsAreLogicalAndClamped()
    {
        RovingGridCoordinate origin = new(1, 1);

        RovingGridCoordinate rtlLeft = RovingGridBehavior.ResolveArrowDestination(
            origin, Key.Left, isRightToLeft: true, rowCount: 3, columnCount: 4);
        RovingGridCoordinate rtlRight = RovingGridBehavior.ResolveArrowDestination(
            origin, Key.Right, isRightToLeft: true, rowCount: 3, columnCount: 4);
        RovingGridCoordinate ltrLeft = RovingGridBehavior.ResolveArrowDestination(
            origin, Key.Left, isRightToLeft: false, rowCount: 3, columnCount: 4);
        RovingGridCoordinate ltrRight = RovingGridBehavior.ResolveArrowDestination(
            origin, Key.Right, isRightToLeft: false, rowCount: 3, columnCount: 4);

        Assert.Equal(new RovingGridCoordinate(1, 2), rtlLeft);
        Assert.Equal(new RovingGridCoordinate(1, 0), rtlRight);
        Assert.Equal(new RovingGridCoordinate(1, 0), ltrLeft);
        Assert.Equal(new RovingGridCoordinate(1, 2), ltrRight);
    }

    [Fact]
    public void RowAndColumnBoundariesStayOnTheGrid()
    {
        RovingGridCoordinate topLeft = new(0, 0);
        RovingGridCoordinate bottomRight = new(2, 3);

        Assert.Equal(topLeft, RovingGridBehavior.ResolveArrowDestination(
            topLeft, Key.Up, isRightToLeft: true, rowCount: 3, columnCount: 4));
        Assert.Equal(topLeft, RovingGridBehavior.ResolveArrowDestination(
            topLeft, Key.Home, isRightToLeft: true, rowCount: 3, columnCount: 4));
        Assert.Equal(bottomRight, RovingGridBehavior.ResolveArrowDestination(
            bottomRight, Key.Down, isRightToLeft: true, rowCount: 3, columnCount: 4));
        Assert.Equal(bottomRight, RovingGridBehavior.ResolveArrowDestination(
            bottomRight, Key.End, isRightToLeft: true, rowCount: 3, columnCount: 4));

        RovingGridCoordinate rowMove = RovingGridBehavior.ResolveArrowDestination(
            topLeft, Key.Down, isRightToLeft: true, rowCount: 3, columnCount: 4);
        Assert.Equal(new RovingGridCoordinate(1, 0), rowMove);
    }

    [Fact]
    public void RtlArrowKeysMoveFocusAcrossTheRealBehavior()
    {
        WpfTestApp.Run(() =>
        {
            Grid grid = new() { FlowDirection = FlowDirection.RightToLeft };
            CheckBox first = new();
            CheckBox unavailable = new() { IsEnabled = false };
            CheckBox second = new();
            RovingGridBehavior.SetRowIndex(first, 0);
            RovingGridBehavior.SetColumnIndex(first, 0);
            RovingGridBehavior.SetRowIndex(second, 0);
            RovingGridBehavior.SetColumnIndex(second, 2);
            RovingGridBehavior.SetRowIndex(unavailable, 0);
            RovingGridBehavior.SetColumnIndex(unavailable, 1);
            grid.Children.Add(first);
            grid.Children.Add(unavailable);
            grid.Children.Add(second);
            RovingGridBehavior.SetRowCount(grid, 1);
            RovingGridBehavior.SetColumnCount(grid, 3);
            RovingGridBehavior.SetIsEnabled(grid, true);
            Window window = new()
            {
                Content = grid,
                Width = 240,
                Height = 120,
                Left = -10000,
                Top = -10000,
                ShowInTaskbar = false,
                ShowActivated = false,
            };

            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.True(first.Focus());
                PresentationSource source =
                    Assert.IsAssignableFrom<PresentationSource>(PresentationSource.FromVisual(window));
                var move = new KeyEventArgs(
                    Keyboard.PrimaryDevice,
                    source,
                    0,
                    Key.Left)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };

                first.RaiseEvent(move);

                Assert.True(move.Handled);
                Assert.Same(second, Keyboard.FocusedElement);
                Assert.False(unavailable.IsTabStop);
                Assert.True(second.IsTabStop);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void RangeSelectionTogglesContiguousSlotsAndExposesBulkState()
    {
        WpfTestApp.Run(() =>
        {
            Grid grid = new();
            CheckBox first = new() { Content = "8-9" };
            CheckBox middle = new() { Content = "9-10" };
            CheckBox last = new() { Content = "10-11" };
            CheckBox[] slots = [first, middle, last];
            Assert.False(SlotRangeBehavior.GetIsEnabled(first));

            for (int index = 0; index < slots.Length; index++)
            {
                Grid.SetRow(slots[index], 0);
                Grid.SetColumn(slots[index], index);
                SlotRangeBehavior.SetColumnIndex(slots[index], index);
                SlotRangeBehavior.SetRowIndex(slots[index], 0);
                SlotRangeBehavior.SetLabel(slots[index], $"{8 + index}-{9 + index}");
                SlotRangeBehavior.SetIsEnabled(slots[index], true);
                SlotRangeBehavior.SetIsSelected(slots[index], index == 0);
                grid.Children.Add(slots[index]);
            }

            first.IsChecked = true;
            Assert.True(SlotRangeBehavior.ApplyRange(grid, first, last));

            Assert.All(slots, slot => Assert.True(slot.IsChecked));
            Assert.True(SlotRangeBehavior.GetRangeActive(grid));
            Assert.Equal("8-9", SlotRangeBehavior.GetRangeStart(grid));
            Assert.Equal("10-11", SlotRangeBehavior.GetRangeEnd(grid));
            Assert.Equal(3, SlotRangeBehavior.GetRangeCount(grid));
            Assert.All(slots, slot => Assert.True(SlotRangeBehavior.GetIsRangeSelected(slot)));

            Assert.True(SlotRangeBehavior.ApplyRange(grid, first, middle));
            Assert.Equal(2, SlotRangeBehavior.GetRangeCount(grid));
        });
    }

    [Fact]
    public void FallbackFocusRecoversOnlyForFocusInsideTheSubtree()
    {
        WpfTestApp.Run(() =>
        {
            Grid owner = new();
            Grid fallbackPanel = new();
            Button inside = new();
            Button fallback = new();
            owner.Children.Add(inside);
            fallbackPanel.Children.Add(fallback);

            Window window = new()
            {
                Content = fallbackPanel,
                Width = 320,
                Height = 160,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
            };

            try
            {
                fallbackPanel.Children.Insert(0, owner);
                window.Show();
                window.UpdateLayout();

                FocusRecovery.SetFallbackTarget(owner, fallback);
                Assert.True(inside.Focus());
                Assert.Same(inside, Keyboard.FocusedElement);

                owner.Visibility = Visibility.Collapsed;
                Assert.True(FocusRecovery.Recover(owner));
                window.Dispatcher.Invoke(
                    () => { },
                    DispatcherPriority.ApplicationIdle);

                Assert.Same(fallback, Keyboard.FocusedElement);

                Grid unowned = new();
                Button unownedInside = new();
                Button unownedFallback = new();
                unowned.Children.Add(unownedInside);
                fallbackPanel.Children.Add(unowned);
                fallbackPanel.Children.Add(unownedFallback);
                window.UpdateLayout();

                FocusRecovery.SetFallbackTarget(unowned, unownedFallback);
                unowned.Visibility = Visibility.Visible;
                unowned.Visibility = Visibility.Collapsed;
                Assert.False(FocusRecovery.Recover(unowned));
                Assert.NotSame(unownedFallback, Keyboard.FocusedElement);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void LiveAnnouncerDeduplicatesMessagesPerScope()
    {
        WpfTestApp.Run(() =>
        {
            TextBlock scope = new();
            LiveAnnouncer.Announce(scope, "النطاق من 8-9 إلى 10-11: 3 حصص");
            LiveAnnouncer.Announce(scope, "النطاق من 8-9 إلى 10-11: 3 حصص");

            Assert.Equal("النطاق من 8-9 إلى 10-11: 3 حصص", scope.Text);
            Assert.Equal(
                AutomationLiveSetting.Polite,
                AutomationProperties.GetLiveSetting(scope));
        });
    }

    [Fact]
    public void LiveAnnouncerRestoresExistingAutomationNames()
    {
        WpfTestApp.Run(() =>
        {
            Button scope = new();
            AutomationProperties.SetName(scope, "اختيار القسم");

            LiveAnnouncer.Announce(scope, "لا توجد نتائج");
            scope.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

            Assert.Equal("اختيار القسم", AutomationProperties.GetName(scope));
        });
    }
}
