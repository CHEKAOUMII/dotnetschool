// Shared staff/students reconstruction (§4): consistent RTL page shell.
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pencil2.App.Common;

public partial class PageScaffold : UserControl, INotifyPropertyChanged
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(PageScaffold),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty BadgeProperty =
        DependencyProperty.Register(nameof(Badge), typeof(string), typeof(PageScaffold),
            new PropertyMetadata(string.Empty, OnBadgeChanged));

    public static readonly DependencyProperty BodyProperty =
        DependencyProperty.Register(nameof(Body), typeof(object), typeof(PageScaffold),
            new PropertyMetadata(null));

    public static readonly DependencyProperty ImportShortcutTextProperty =
        DependencyProperty.Register(nameof(ImportShortcutText), typeof(string), typeof(PageScaffold),
            new PropertyMetadata("استيراد"));

    public static readonly DependencyProperty ImportShortcutCommandProperty =
        DependencyProperty.Register(nameof(ImportShortcutCommand), typeof(ICommand), typeof(PageScaffold),
            new PropertyMetadata(null, OnImportShortcutChanged));

    public static readonly DependencyProperty ShowImportShortcutProperty =
        DependencyProperty.Register(nameof(ShowImportShortcut), typeof(bool), typeof(PageScaffold),
            new PropertyMetadata(false, OnImportShortcutChanged));

    public PageScaffold()
    {
        InitializeComponent();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>School-year/cycle badge text. Empty hides the badge.</summary>
    public string Badge
    {
        get => (string)GetValue(BadgeProperty);
        set => SetValue(BadgeProperty, value);
    }

    /// <summary>Page content below the header.</summary>
    public object? Body
    {
        get => GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    public string ImportShortcutText
    {
        get => (string)GetValue(ImportShortcutTextProperty);
        set => SetValue(ImportShortcutTextProperty, value);
    }

    public ICommand? ImportShortcutCommand
    {
        get => (ICommand?)GetValue(ImportShortcutCommandProperty);
        set => SetValue(ImportShortcutCommandProperty, value);
    }

    /// <summary>Shows the import shortcut button (with a command) when true.</summary>
    public bool ShowImportShortcut
    {
        get => (bool)GetValue(ShowImportShortcutProperty);
        set => SetValue(ShowImportShortcutProperty, value);
    }

    public Visibility BadgeVisibility =>
        string.IsNullOrWhiteSpace(Badge) ? Visibility.Collapsed : Visibility.Visible;

    public Visibility ImportShortcutVisibility =>
        ShowImportShortcut && ImportShortcutCommand is not null ? Visibility.Visible : Visibility.Collapsed;

    private static void OnBadgeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PageScaffold scaffold)
        {
            scaffold.RaisePropertyChanged(nameof(BadgeVisibility));
        }
    }

    private static void OnImportShortcutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PageScaffold scaffold)
        {
            scaffold.RaisePropertyChanged(nameof(ImportShortcutVisibility));
        }
    }

    private void RaisePropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
