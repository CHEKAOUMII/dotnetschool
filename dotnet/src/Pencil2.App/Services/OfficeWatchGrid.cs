using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Pencil2.App.Services;

internal interface IOfficeWatchGrid
{
    DataGrid? RealtimeGrid { get; set; }
}

public static class OfficeWatchGrid
{
    public static readonly DependencyProperty WatchProperty = DependencyProperty.RegisterAttached(
        "Watch", typeof(bool), typeof(OfficeWatchGrid), new PropertyMetadata(false, OnWatchChanged));

    public static void SetWatch(DependencyObject target, bool value) => target.SetValue(WatchProperty, value);
    public static bool GetWatch(DependencyObject target) => (bool)target.GetValue(WatchProperty);

    private static void OnWatchChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not DataGrid grid) { return; }
        if ((bool)args.NewValue)
        {
            grid.Loaded += Attach;
            grid.Unloaded += Detach;
            grid.DataContextChanged += ContextChanged;
            if (grid.IsLoaded) { Attach(grid, new RoutedEventArgs()); }
        }
        else
        {
            grid.Loaded -= Attach;
            grid.Unloaded -= Detach;
            grid.DataContextChanged -= ContextChanged;
            Detach(grid, new RoutedEventArgs());
        }
    }

    private static void Attach(object sender, RoutedEventArgs args)
    {
        var grid = (DataGrid)sender;
        if (grid.DataContext is IOfficeWatchGrid page) { page.RealtimeGrid = grid; }
    }

    private static void Detach(object sender, RoutedEventArgs args)
    {
        var grid = (DataGrid)sender;
        if (grid.DataContext is IOfficeWatchGrid page && page.RealtimeGrid == grid) { page.RealtimeGrid = null; }
    }

    private static void ContextChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        var grid = (DataGrid)sender;
        if (args.OldValue is IOfficeWatchGrid oldPage && oldPage.RealtimeGrid == grid) { oldPage.RealtimeGrid = null; }
        if (grid.IsLoaded) { Attach(grid, new RoutedEventArgs()); }
    }

    internal static bool IsEditing(DataGrid? grid) => grid is not null
        && (grid.Items is System.ComponentModel.IEditableCollectionView { IsEditingItem: true }
            || Find<DataGridCell>(grid, cell => cell.IsEditing) is not null || DateTextHasFocus());

    private static bool DateTextHasFocus() => Keyboard.FocusedElement is DatePickerTextBox;

    internal static Action CaptureScroll(DataGrid? grid)
    {
        if (grid is null || Find<ScrollViewer>(grid, _ => true) is not { } scroll) { return static () => { }; }

        double vertical = scroll.VerticalOffset;
        double horizontal = scroll.HorizontalOffset;
        return () => grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!grid.IsLoaded) { return; }
            scroll.ScrollToVerticalOffset(vertical);
            scroll.ScrollToHorizontalOffset(horizontal);
        });
    }

    private static T? Find<T>(DependencyObject parent, Func<T, bool> matches) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match && matches(match)) { return match; }
            if (Find(child, matches) is { } descendant) { return descendant; }
        }

        return null;
    }
}
