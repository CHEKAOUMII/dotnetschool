using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Pencil2.UI.Controls;

/// <summary>
/// Slide-over detail panel. Content is the page body; <see cref="DrawerContent"/> is shown in a
/// drawer at the start edge over a scrim. Esc, the close button and a scrim click close it.
/// </summary>
[TemplatePart(Name = "PART_Scrim", Type = typeof(UIElement))]
[TemplatePart(Name = "PART_Close", Type = typeof(Button))]
[TemplatePart(Name = "PART_PageBody", Type = typeof(ContentPresenter))]
public class DetailDrawer : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(DetailDrawer), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DrawerContentProperty = DependencyProperty.Register(
        nameof(DrawerContent), typeof(object), typeof(DetailDrawer),
        new PropertyMetadata(null, OnDrawerContentChanged));

    public static readonly DependencyProperty DrawerWidthProperty = DependencyProperty.Register(
        nameof(DrawerWidth), typeof(double), typeof(DetailDrawer), new PropertyMetadata(420.0));

    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen), typeof(bool), typeof(DetailDrawer),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsOpenChanged));

    public static readonly DependencyProperty CloseCommandProperty = DependencyProperty.Register(
        nameof(CloseCommand), typeof(ICommand), typeof(DetailDrawer), new PropertyMetadata(null));

    private UIElement? _scrim;
    private Button? _close;
    private ContentPresenter? _pageBody;
    private UIElement? _opener;

    static DetailDrawer() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(DetailDrawer), new FrameworkPropertyMetadata(typeof(DetailDrawer)));

    public DetailDrawer() => Unloaded += (_, _) => _opener = null;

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

    /// <summary>Allows the owner to handle dismissal and any associated cleanup.</summary>
    public ICommand? CloseCommand
    {
        get => (ICommand?)GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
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
        _pageBody = GetTemplateChild("PART_PageBody") as ContentPresenter;
        if (_scrim is not null)
        {
            _scrim.MouseLeftButtonDown += OnScrimMouseDown;
        }

        if (_close is not null)
        {
            _close.Click += OnCloseClick;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && IsOpen && !e.Handled)
        {
            RequestClose();
            e.Handled = true;
        }
    }

    private static void OnIsOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var drawer = (DetailDrawer)d;
        if ((bool)e.NewValue)
        {
            drawer._opener = drawer.IsKeyboardFocusWithin ? Keyboard.FocusedElement as UIElement : null;
            drawer.Dispatcher.BeginInvoke(drawer.FocusCloseButton, DispatcherPriority.Loaded);
        }
        else
        {
            drawer.ScheduleFocusRestoration();
        }
    }

    private void FocusCloseButton()
    {
        if (IsOpen && IsVisible && IsLoaded)
        {
            _close?.Focus();
        }
    }

    private void ScheduleFocusRestoration()
    {
        UIElement? opener = _opener;
        _opener = null;
        if (opener is null && !IsKeyboardFocusWithin)
        {
            return;
        }

        Dispatcher.BeginInvoke(() => RestoreFocus(opener), DispatcherPriority.Input);
    }

    private void RestoreFocus(UIElement? opener)
    {
        if (IsOpen || !IsVisible || !IsLoaded ||
            (!IsKeyboardFocusWithin && Keyboard.FocusedElement is not (null or Window)))
        {
            return;
        }

        if (opener is not { IsVisible: true, IsEnabled: true, Focusable: true } || !opener.Focus())
        {
            _pageBody?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => RequestClose();

    private void OnScrimMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        RequestClose();
    }

    private void RequestClose()
    {
        if (!IsOpen)
        {
            return;
        }

        if (CloseCommand is not { } command)
        {
            SetCurrentValue(IsOpenProperty, false);
        }
        else if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    protected override IEnumerator LogicalChildren
    {
        get
        {
            if (Content is null && DrawerContent is null)
            {
                return base.LogicalChildren;
            }

            List<object> children = new(2);
            if (Content is not null)
            {
                children.Add(Content);
            }

            if (DrawerContent is not null && !ReferenceEquals(DrawerContent, Content))
            {
                children.Add(DrawerContent);
            }

            return children.GetEnumerator();
        }
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (oldContent is not null && ReferenceEquals(oldContent, DrawerContent) && !ReferenceEquals(newContent, DrawerContent))
        {
            AddLogicalChild(DrawerContent);
        }
    }

    private static void OnDrawerContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var drawer = (DetailDrawer)d;
        if (e.OldValue is not null && !ReferenceEquals(e.OldValue, drawer.Content))
        {
            drawer.RemoveLogicalChild(e.OldValue);
        }

        if (e.NewValue is not null && !ReferenceEquals(e.NewValue, drawer.Content))
        {
            drawer.AddLogicalChild(e.NewValue);
        }
    }
}
