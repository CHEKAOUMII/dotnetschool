using System.Windows;
using System.Windows.Controls;

namespace Pencil2.UI.Controls;

/// <summary>Label above an input (Content), with a required marker, a hint and an inline error.</summary>
public class FormField : ContentControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(FormField), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty LabelStyleProperty = DependencyProperty.Register(
        nameof(LabelStyle), typeof(Style), typeof(FormField), new PropertyMetadata(null));

    public static readonly DependencyProperty IsRequiredProperty = DependencyProperty.Register(
        nameof(IsRequired), typeof(bool), typeof(FormField), new PropertyMetadata(false));

    public static readonly DependencyProperty HintProperty = DependencyProperty.Register(
        nameof(Hint), typeof(string), typeof(FormField), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ErrorProperty = DependencyProperty.Register(
        nameof(Error), typeof(string), typeof(FormField), new PropertyMetadata(string.Empty, OnErrorChanged));

    private static readonly DependencyPropertyKey HasErrorPropertyKey = DependencyProperty.RegisterAttachedReadOnly(
        nameof(HasError),
        typeof(bool),
        typeof(FormField),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static readonly DependencyProperty HasErrorProperty = HasErrorPropertyKey.DependencyProperty;

    static FormField() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(FormField), new FrameworkPropertyMetadata(typeof(FormField)));

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public Style? LabelStyle
    {
        get => (Style?)GetValue(LabelStyleProperty);
        set => SetValue(LabelStyleProperty, value);
    }

    public bool IsRequired
    {
        get => (bool)GetValue(IsRequiredProperty);
        set => SetValue(IsRequiredProperty, value);
    }

    public string Hint
    {
        get => (string)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    /// <summary>Validation message shown under the input (replaces the hint while set).</summary>
    public string Error
    {
        get => (string)GetValue(ErrorProperty);
        set => SetValue(ErrorProperty, value);
    }

    /// <summary>True while <see cref="Error"/> is not empty.</summary>
    public bool HasError => (bool)GetValue(HasErrorProperty);

    public static bool GetHasError(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(HasErrorProperty);
    }

    private static void OnErrorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        d.SetValue(HasErrorPropertyKey, !string.IsNullOrEmpty((string?)e.NewValue));
}
