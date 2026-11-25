using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pencil2.UI.Controls;

public enum StatSeverity
{
    Primary,
    Neutral,
    Success,
    Warning,
    Danger,
    Info,
}

/// <summary>One tile in a <see cref="StatCardRow"/> (value/label/hint/severity + click filter).</summary>
public sealed record StatCardData(
    string Glyph,
    string Value,
    string Label,
    string? Hint = null,
    StatSeverity Severity = StatSeverity.Primary,
    ICommand? Command = null,
    bool IsSelected = false,
    string? BadgeText = null,
    string? SecondaryHint = null);

/// <summary>
/// Stat tile: glyph badge, big value, label and hint. Clickable (filter) when a Command is set;
/// the whole card is one focusable button. Severity picks the badge color.
/// </summary>
public class StatCard : Button
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(StatCard), new PropertyMetadata(Icons.Document));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(string), typeof(StatCard), new PropertyMetadata(string.Empty, OnTextChanged));

    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(StatCard), new PropertyMetadata(string.Empty, OnTextChanged));

    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(
        nameof(Hint), typeof(string), typeof(StatCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty BadgeTextProperty = DependencyProperty.Register(
        nameof(BadgeText), typeof(string), typeof(StatCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SecondaryHintProperty = DependencyProperty.Register(
        nameof(SecondaryHint), typeof(string), typeof(StatCard), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(
        nameof(Severity), typeof(StatSeverity), typeof(StatCard), new PropertyMetadata(StatSeverity.Primary));

    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool), typeof(StatCard), new PropertyMetadata(false));

    static StatCard() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(StatCard), new FrameworkPropertyMetadata(typeof(StatCard)));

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

    public string Hint
    {
        get => (string)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    public string BadgeText
    {
        get => (string)GetValue(BadgeTextProperty);
        set => SetValue(BadgeTextProperty, value);
    }

    public string SecondaryHint
    {
        get => (string)GetValue(SecondaryHintProperty);
        set => SetValue(SecondaryHintProperty, value);
    }

    public StatSeverity Severity
    {
        get => (StatSeverity)GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var card = (StatCard)d;
        AutomationProperties.SetName(card, string.Concat(card.Label, ": ", card.Value));
    }
}
