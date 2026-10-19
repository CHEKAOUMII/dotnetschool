// Shared staff/students reconstruction (§4): slide-over detail panel host.
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pencil2.App.Common;

public partial class DetailDrawer : UserControl, INotifyPropertyChanged
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(DetailDrawer),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty BodyProperty =
        DependencyProperty.Register(nameof(Body), typeof(object), typeof(DetailDrawer),
            new PropertyMetadata(null));

    public static readonly DependencyProperty DrawerContentProperty =
        DependencyProperty.Register(nameof(DrawerContent), typeof(object), typeof(DetailDrawer),
            new PropertyMetadata(null));

    public static readonly DependencyProperty DrawerWidthProperty =
        DependencyProperty.Register(nameof(DrawerWidth), typeof(double), typeof(DetailDrawer),
            new PropertyMetadata(420.0));

    public static readonly DependencyProperty DrawerSideProperty =
        DependencyProperty.Register(nameof(DrawerSide), typeof(HorizontalAlignment), typeof(DetailDrawer),
            new PropertyMetadata(HorizontalAlignment.Right));

    public static readonly DependencyProperty IsOpenProperty =
        DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(DetailDrawer),
            new FrameworkPropertyMetadata(
                false,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnIsOpenChanged));

    public DetailDrawer()
    {
        InitializeComponent();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Main page content behind the drawer.</summary>
    public object? Body
    {
        get => GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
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

    public HorizontalAlignment DrawerSide
    {
        get => (HorizontalAlignment)GetValue(DrawerSideProperty);
        set => SetValue(DrawerSideProperty, value);
    }

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public Visibility DrawerVisibility => IsOpen ? Visibility.Visible : Visibility.Collapsed;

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
        if (d is DetailDrawer drawer)
        {
            drawer.RaisePropertyChanged(nameof(DrawerVisibility));
            if ((bool)e.NewValue)
            {
                drawer.Dispatcher.BeginInvoke(
                    new Action(() => drawer.CloseButton.Focus()),
                    System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => IsOpen = false;

    private void OnScrimMouseDown(object sender, MouseButtonEventArgs e) => IsOpen = false;

    private void RaisePropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
