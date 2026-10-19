// Shared staff/students reconstruction (§4): clickable stat tile.
// Replaces the legacy .staff-stat-card / .att-stat-card / .comp-stat-card /
// .report-stat-card tiles. Accent resolves through the theme dictionary so
// dark mode keeps working; IsSelected highlights click-to-filter cards.
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pencil2.App.Common;

public partial class StatCard : UserControl, INotifyPropertyChanged
{
    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(StatCard),
            new PropertyMetadata("\uE8A5"));

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(string), typeof(StatCard),
            new PropertyMetadata(string.Empty, OnAutomationTextChanged));

    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(StatCard),
            new PropertyMetadata(string.Empty, OnAutomationTextChanged));

    public static readonly DependencyProperty AccentProperty =
        DependencyProperty.Register(nameof(Accent), typeof(string), typeof(StatCard),
            new PropertyMetadata("Pencil.Primary", OnAccentChanged));

    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.Register(nameof(Command), typeof(ICommand), typeof(StatCard),
            new PropertyMetadata(null, OnCommandChanged));

    public static readonly DependencyProperty IsSelectedProperty =
        DependencyProperty.Register(nameof(IsSelected), typeof(bool), typeof(StatCard),
            new PropertyMetadata(false, OnIsSelectedChanged));

    public StatCard()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyAccent();
        Loaded += (_, _) => ApplySelection();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public string Value
    {
        get => (string)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>Theme resource key for the glyph badge (default Pencil.Primary).</summary>
    public string Accent
    {
        get => (string)GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    /// <summary>Optional click-to-filter command. Without one the card is inert.</summary>
    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    public string AutomationName => string.Concat(Label, ": ", Value);

    public Cursor CardCursor => Command is null ? Cursors.Arrow : Cursors.Hand;

    private static void OnAutomationTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is StatCard card)
        {
            card.RaisePropertyChanged(nameof(AutomationName));
        }
    }

    private static void OnAccentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is StatCard card && card.IsLoaded)
        {
            card.ApplyAccent();
        }
    }

    private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is StatCard card)
        {
            card.RaisePropertyChanged(nameof(CardCursor));
        }
    }

    private static void OnIsSelectedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is StatCard card && card.IsLoaded)
        {
            card.ApplySelection();
        }
    }

    private void RaisePropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void ApplyAccent()
    {
        if (CardButton.Template.FindName("GlyphBadge", CardButton) is Border badge)
        {
            badge.SetResourceReference(BackgroundProperty, Accent);
        }
    }

    private void ApplySelection()
    {
        if (CardButton.Template.FindName("CardBorder", CardButton) is Border border)
        {
            if (IsSelected)
            {
                border.SetResourceReference(Border.BorderBrushProperty, "Pencil.Primary");
                border.BorderThickness = new Thickness(2);
            }
            else
            {
                border.SetResourceReference(Border.BorderBrushProperty, "Pencil.Accent");
                border.BorderThickness = new Thickness(1);
            }
        }
    }
}
