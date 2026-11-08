using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pencil2.UI.Controls;

/// <summary>
/// Pager: previous/next (RTL-aware icons), numbered page buttons and the "عرض 1–20 من N" range text.
/// Pages own the paging state; this control only displays it and forwards clicks.
/// Numbered buttons hide when <see cref="TotalPages"/> is 1 or less.
/// </summary>
[TemplatePart(Name = "PART_Pages", Type = typeof(Panel))]
[TemplatePart(Name = "PART_Range", Type = typeof(TextBlock))]
[TemplatePart(Name = "PART_Previous", Type = typeof(Button))]
[TemplatePart(Name = "PART_Next", Type = typeof(Button))]
public class PagerControl : Control
{
    private static readonly CompositeFormat RangeFormat = CompositeFormat.Parse(UiText.PagerRangeFormat);

    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(
        nameof(Page), typeof(int), typeof(PagerControl), new PropertyMetadata(1, OnPagingChanged));

    public static readonly DependencyProperty TotalPagesProperty = DependencyProperty.Register(
        nameof(TotalPages), typeof(int), typeof(PagerControl), new PropertyMetadata(1, OnPagingChanged));

    public static readonly DependencyProperty TotalProperty = DependencyProperty.Register(
        nameof(Total), typeof(int), typeof(PagerControl), new PropertyMetadata(0, OnPagingChanged));

    public static readonly DependencyProperty PageSizeProperty = DependencyProperty.Register(
        nameof(PageSize), typeof(int), typeof(PagerControl), new PropertyMetadata(20, OnPagingChanged));

    public static readonly DependencyProperty PrevCommandProperty = DependencyProperty.Register(
        nameof(PrevCommand), typeof(ICommand), typeof(PagerControl), new PropertyMetadata(null));

    public static readonly DependencyProperty NextCommandProperty = DependencyProperty.Register(
        nameof(NextCommand), typeof(ICommand), typeof(PagerControl), new PropertyMetadata(null));

    public static readonly DependencyProperty GoToPageCommandProperty = DependencyProperty.Register(
        nameof(GoToPageCommand), typeof(ICommand), typeof(PagerControl), new PropertyMetadata(null, OnPagingChanged));

    private Panel? _pages;
    private TextBlock? _range;
    private Button? _previous;
    private Button? _next;

    static PagerControl() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(PagerControl), new FrameworkPropertyMetadata(typeof(PagerControl)));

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

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _pages = GetTemplateChild("PART_Pages") as Panel;
        _range = GetTemplateChild("PART_Range") as TextBlock;
        _previous = GetTemplateChild("PART_Previous") as Button;
        _next = GetTemplateChild("PART_Next") as Button;
        Refresh();
    }

    private static void OnPagingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((PagerControl)d).Refresh();

    private void Refresh()
    {
        if (_pages is null || _range is null)
        {
            return;
        }

        CultureInfo culture = CultureInfo.CurrentCulture;
        PagerMath.PageRange range = PagerMath.ItemRange(Page, PageSize, Total);
        _range.Text = Total == 0
            ? UiText.NoResults
            : string.Format(culture, RangeFormat, range.Start, range.End, range.Total);

        int current = PagerMath.ClampPage(Page, TotalPages);
        if (_previous is not null)
        {
            _previous.IsEnabled = PrevCommand is not null && current > 1;
        }

        if (_next is not null)
        {
            _next.IsEnabled = NextCommand is not null && current < TotalPages;
        }

        _pages.Children.Clear();
        bool showNumbers = TotalPages > 1 && GoToPageCommand is not null;
        _pages.Visibility = showNumbers ? Visibility.Visible : Visibility.Collapsed;
        if (!showNumbers)
        {
            return;
        }

        foreach (int? entry in PagerMath.PageWindow(current, TotalPages))
        {
            if (entry is null)
            {
                var gap = new TextBlock { Text = "…", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
                gap.SetResourceReference(StyleProperty, "Ui.Text.Muted");
                _pages.Children.Add(gap);
                continue;
            }

            int target = entry.Value;
            var button = new Button
            {
                Content = target.ToString(culture),
                MinWidth = 32,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(0, 0, 4, 0),
                Command = GoToPageCommand,
                CommandParameter = target,
            };
            button.SetResourceReference(StyleProperty, target == current ? "Ui.Button.Primary" : "Ui.Button.Toolbar");
            button.SetResourceReference(MinHeightProperty, "Pencil.ControlHeightCompact");
            if (target == current)
            {
                button.IsHitTestVisible = false;
                button.Focusable = false;
            }

            _pages.Children.Add(button);
        }
    }
}
