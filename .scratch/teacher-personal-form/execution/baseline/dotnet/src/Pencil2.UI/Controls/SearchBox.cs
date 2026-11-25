using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace Pencil2.UI.Controls;

/// <summary>
/// Search field: search icon at the start, debounced Text (two-way), clear button when not empty.
/// Wraps <see cref="DebouncedSearchBox"/>; bind <see cref="Text"/>, not the inner TextBox.
/// </summary>
[TemplatePart(Name = "PART_Input", Type = typeof(DebouncedSearchBox))]
[TemplatePart(Name = "PART_Clear", Type = typeof(Button))]
public class SearchBox : Control
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(SearchBox),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
        nameof(Placeholder), typeof(string), typeof(SearchBox), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DelayMsProperty = DependencyProperty.Register(
        nameof(DelayMs), typeof(int), typeof(SearchBox), new PropertyMetadata(300, OnDelayChanged));

    private DebouncedSearchBox? _input;
    private Button? _clear;

    static SearchBox() =>
        DefaultStyleKeyProperty.OverrideMetadata(typeof(SearchBox), new FrameworkPropertyMetadata(typeof(SearchBox)));

    /// <summary>The committed (debounced) query.</summary>
    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    /// <summary>Quiet period before <see cref="Text"/> updates (default 300 ms).</summary>
    public int DelayMs
    {
        get => (int)GetValue(DelayMsProperty);
        set => SetValue(DelayMsProperty, value);
    }

    /// <summary>Moves keyboard focus to the editable text box inside the template.</summary>
    public bool FocusInput() => _input?.Focus() ?? false;

    /// <summary>Selects the current query in the editable text box.</summary>
    public void SelectAll() => _input?.SelectAll();

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (_clear is not null)
        {
            _clear.Click -= OnClearClick;
        }

        _input = GetTemplateChild("PART_Input") as DebouncedSearchBox;
        _clear = GetTemplateChild("PART_Clear") as Button;
        if (_input is not null)
        {
            _input.Delay = TimeSpan.FromMilliseconds(DelayMs);
            _input.Text = Text;
            _input.SetBinding(
                DebouncedSearchBox.SearchTextProperty,
                new Binding(nameof(Text)) { Source = this, Mode = BindingMode.TwoWay });

            // The inner TextBox is the focusable automation element, so the accessible
            // name set by the page must follow it rather than staying on this custom control.
            string name = AutomationProperties.GetName(this);
            AutomationProperties.SetName(_input,
                string.IsNullOrEmpty(name) ? Placeholder : name);
            AutomationProperties.SetHelpText(_input, AutomationProperties.GetHelpText(this));
        }

        if (_clear is not null)
        {
            _clear.Click += OnClearClick;
        }
    }

    private static void OnDelayChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SearchBox { _input: { } input })
        {
            input.Delay = TimeSpan.FromMilliseconds((int)e.NewValue);
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (_input is null)
        {
            Text = string.Empty;
            return;
        }

        _input.Text = string.Empty;
        _input.SearchText = string.Empty;
        _input.Focus();
    }
}
