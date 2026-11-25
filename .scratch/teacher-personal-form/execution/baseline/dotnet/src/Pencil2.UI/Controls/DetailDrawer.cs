using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pencil2.UI.Controls;

/// <summary>
/// Slide-over detail panel. Content is the page body; <see cref="DrawerContent"/> is shown in a
/// drawer at the start edge over a scrim. Esc, the close button and a scrim click close it.
/// </summary>
[TemplatePart(Name = "PART_Scrim", Type = typeof(UIElement))]
[TemplatePart(Name = "PART_Close", Type = typeof(Button))]
public class DetailDrawer : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(DetailDrawer), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DrawerContentProperty = DependencyProperty.Register(
        nameof(DrawerContent), typeof(object), typeof(DetailDrawer), new PropertyMetadata(null));

    public static readonly DependencyProperty DrawerWidthProperty = DependencyProperty.Register(
        nameof(DrawerWidth), typeof(double), typeof(DetailDrawer), new PropertyMetadata(420.0));

    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen), typeof(bool), typeof(DetailDrawer),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsOpenChanged));

    private UIElement? _scrim;
    private Button? _close;

    static DetailDrawer() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(DetailDrawer), new FrameworkPropertyMetadata(typeof(DetailDrawer)));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Detail content shown inside the drawer.</summary>
    public object? DrawerContent
    {
        get => GetValue(DrawerContentProperty);
        set => SetValue(DrawerContentProperty, value);
    }

    public double DrawerWidth
    {
        get => (double)GetValue(DrawerWidthProperty);
        set => SetValue(DrawerWidthProperty, value);
    }

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (_scrim is not null)
        {
            _scrim.MouseLeftButtonDown -= OnScrimMouseDown;
        }

        if (_close is not null)
        {
            _close.Click -= OnCloseClick;
        }

        _scrim = GetTemplateChild("PART_Scrim") as UIElement;
        _close = GetTemplateChild("PART_Close") as Button;
        if (_scrim is not null)
        {
            _scrim.MouseLeftButtonDown += OnScrimMouseDown;
        }

        if (_close is not null)
        {
            _close.Click += OnCloseClick;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsOpen)
        {
            IsOpen = false;
            e.Handled = true;
        }

        base.OnPreviewKeyDown(e);
    }

    private static void OnIsOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var drawer = (DetailDrawer)d;
        if ((bool)e.NewValue)
        {
            // Move focus into the drawer once it is visible.
            drawer.Dispatcher.BeginInvoke(
                new Action(() => drawer._close?.Focus()),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => IsOpen = false;

    private void OnScrimMouseDown(object sender, MouseButtonEventArgs e) => IsOpen = false;
}
