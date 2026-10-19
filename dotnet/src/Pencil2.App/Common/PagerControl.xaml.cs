// Shared staff/students reconstruction (§4): pager for PagedDataGrid.
// Pages own the paging state; this control only displays it (range text,
// totals, numbered window via Pagination.PageWindow) and forwards clicks.
// Numbered buttons hide when TotalPages <= 1, like the legacy pagers.
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Pencil2.Application.Staff;

namespace Pencil2.App.Common;

public partial class PagerControl : UserControl
{
    public static readonly DependencyProperty PageProperty =
        DependencyProperty.Register(nameof(Page), typeof(int), typeof(PagerControl),
            new PropertyMetadata(1, OnPagingChanged));

    public static readonly DependencyProperty TotalPagesProperty =
        DependencyProperty.Register(nameof(TotalPages), typeof(int), typeof(PagerControl),
            new PropertyMetadata(1, OnPagingChanged));

    public static readonly DependencyProperty TotalProperty =
        DependencyProperty.Register(nameof(Total), typeof(int), typeof(PagerControl),
            new PropertyMetadata(0, OnPagingChanged));

    public static readonly DependencyProperty PageSizeProperty =
        DependencyProperty.Register(nameof(PageSize), typeof(int), typeof(PagerControl),
            new PropertyMetadata(20, OnPagingChanged));

    public static readonly DependencyProperty PrevCommandProperty =
        DependencyProperty.Register(nameof(PrevCommand), typeof(ICommand), typeof(PagerControl),
            new PropertyMetadata(null));

    public static readonly DependencyProperty NextCommandProperty =
        DependencyProperty.Register(nameof(NextCommand), typeof(ICommand), typeof(PagerControl),
            new PropertyMetadata(null));

    public static readonly DependencyProperty GoToPageCommandProperty =
        DependencyProperty.Register(nameof(GoToPageCommand), typeof(ICommand), typeof(PagerControl),
            new PropertyMetadata(null, OnPagingChanged));

    public PagerControl()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();
    }

    public int Page
    {
        get => (int)GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    public int TotalPages
    {
        get => (int)GetValue(TotalPagesProperty);
        set => SetValue(TotalPagesProperty, value);
    }

    public int Total
    {
        get => (int)GetValue(TotalProperty);
        set => SetValue(TotalProperty, value);
    }

    public int PageSize
    {
        get => (int)GetValue(PageSizeProperty);
        set => SetValue(PageSizeProperty, value);
    }

    public ICommand? PrevCommand
    {
        get => (ICommand?)GetValue(PrevCommandProperty);
        set => SetValue(PrevCommandProperty, value);
    }

    public ICommand? NextCommand
    {
        get => (ICommand?)GetValue(NextCommandProperty);
        set => SetValue(NextCommandProperty, value);
    }

    /// <summary>Invoked with the 1-based page number (int) for numbered buttons.</summary>
    public ICommand? GoToPageCommand
    {
        get => (ICommand?)GetValue(GoToPageCommandProperty);
        set => SetValue(GoToPageCommandProperty, value);
    }

    private static void OnPagingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PagerControl pager && pager.IsLoaded)
        {
            pager.Refresh();
        }
    }

    private void Refresh()
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        Pencil2.Application.Staff.PageRange range = Pagination.ItemRange(Page, PageSize, Total);
        PageText.Text = Total == 0
            ? string.Empty
            : string.Format(culture, "عرض {0}–{1} من {2} · صفحة {3} / {4}",
                range.Start, range.End, range.Total,
                Pagination.ClampPage(Page, TotalPages), Math.Max(TotalPages, 1));
        TotalText.Text = Total == 0 ? "لا توجد نتائج" : string.Empty;

        PageButtons.Children.Clear();
        bool showNumbers = TotalPages > 1 && GoToPageCommand is not null;
        PageButtons.Visibility = showNumbers ? Visibility.Visible : Visibility.Collapsed;
        if (!showNumbers)
        {
            return;
        }

        int current = Pagination.ClampPage(Page, TotalPages);
        foreach (int? entry in Pagination.PageWindow(current, TotalPages))
        {
            if (entry is null)
            {
                PageButtons.Children.Add(new TextBlock
                {
                    Text = "…",
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 4, 0),
                });
                continue;
            }

            int target = entry.Value;
            var button = new Button
            {
                Content = target.ToString(culture),
                MinWidth = 32,
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 0, 4, 0),
                Command = GoToPageCommand,
                CommandParameter = target,
                IsEnabled = target != current,
            };
            button.SetResourceReference(BackgroundProperty,
                target == current ? "Pencil.PrimaryMist" : "Pencil.Secondary");
            PageButtons.Children.Add(button);
        }
    }
}
