using System.Windows;
using System.Windows.Controls;

namespace Pencil2.UI.Controls;

/// <summary>
/// Page shell: title (one per page), optional subtitle and badge, actions at the end edge,
/// an optional filter panel, the body (Content) and an optional footer.
/// </summary>
public class PageScaffold : ContentControl
{
    private const double CompactWidth = 760;
    private const double DashboardCompactWidth = 1080;

    private static readonly DependencyPropertyKey IsCompactPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsCompact), typeof(bool), typeof(PageScaffold), new PropertyMetadata(false));

    public static readonly DependencyProperty IsCompactProperty = IsCompactPropertyKey.DependencyProperty;

    public static readonly DependencyProperty IsDashboardProperty = DependencyProperty.Register(
        nameof(IsDashboard), typeof(bool), typeof(PageScaffold), new PropertyMetadata(false));

    public bool IsDashboard
    {
        get => (bool)GetValue(IsDashboardProperty);
        set => SetValue(IsDashboardProperty, value);
    }

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(PageScaffold), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(PageScaffold), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty BadgeProperty = DependencyProperty.Register(
        nameof(Badge), typeof(string), typeof(PageScaffold), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ActionsProperty = DependencyProperty.Register(
        nameof(Actions), typeof(object), typeof(PageScaffold), new PropertyMetadata(null));

    public static readonly DependencyProperty FiltersProperty = DependencyProperty.Register(
        nameof(Filters), typeof(object), typeof(PageScaffold), new PropertyMetadata(null));

    public static readonly DependencyProperty InlineFiltersProperty = DependencyProperty.Register(
        nameof(InlineFilters), typeof(object), typeof(PageScaffold), new PropertyMetadata(null));

    public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(
        nameof(Footer), typeof(object), typeof(PageScaffold), new PropertyMetadata(null));

    static PageScaffold() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(PageScaffold), new FrameworkPropertyMetadata(typeof(PageScaffold)));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    /// <summary>Short chip next to the title (school year, count). Empty hides it.</summary>
    public string Badge
    {
        get => (string)GetValue(BadgeProperty);
        set => SetValue(BadgeProperty, value);
    }

    /// <summary>Header actions at the end edge (a single element, usually a horizontal StackPanel).</summary>
    public object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    /// <summary>Filter bar content; rendered inside a Ui.FilterPanel when not null.</summary>
    public object? Filters
    {
        get => GetValue(FiltersProperty);
        set => SetValue(FiltersProperty, value);
    }

    /// <summary>Optional compact filters rendered inline in the header row alongside Title and Actions.</summary>
    public object? InlineFilters
    {
        get => GetValue(InlineFiltersProperty);
        set => SetValue(InlineFiltersProperty, value);
    }

    public object? Footer
    {
        get => GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }

    public bool IsCompact => (bool)GetValue(IsCompactProperty);

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (ActualWidth > 0)
        {
            bool isCompact = ActualWidth < (IsDashboard ? DashboardCompactWidth : CompactWidth);
            if (IsCompact != isCompact)
            {
                SetValue(IsCompactPropertyKey, isCompact);
            }
        }
    }
}
