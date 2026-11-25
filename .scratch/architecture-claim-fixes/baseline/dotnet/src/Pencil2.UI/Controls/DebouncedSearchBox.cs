// Shared staff/students reconstruction (§4): debounced search box for the
// FilterBar. Typing restarts a dispatcher timer; SearchText (the bindable
// query VMs filter on) updates only after Delay elapses. Enter commits
// immediately. Defaults: 300 ms (students), pages pass 150 ms for teachers.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Pencil2.UI.Controls;

public class DebouncedSearchBox : TextBox
{
    public static readonly DependencyProperty SearchTextProperty =
        DependencyProperty.Register(nameof(SearchText), typeof(string), typeof(DebouncedSearchBox),
            new FrameworkPropertyMetadata(
                string.Empty,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnSearchTextChanged));

    public static readonly DependencyProperty DelayProperty =
        DependencyProperty.Register(nameof(Delay), typeof(TimeSpan), typeof(DebouncedSearchBox),
            new PropertyMetadata(TimeSpan.FromMilliseconds(300), OnDelayChanged));

    private readonly DispatcherTimer _timer;
    private bool _suppressTimerRestart;

    public DebouncedSearchBox()
    {
        _timer = new DispatcherTimer { Interval = Delay };
        _timer.Tick += (_, _) => Commit();
        TextChanged += (_, _) =>
        {
            if (!_suppressTimerRestart)
            {
                RestartTimer();
            }
        };
    }

    /// <summary>Debounced query text. Bind the VM filter to this, not Text.</summary>
    public string SearchText
    {
        get => (string)GetValue(SearchTextProperty);
        set => SetValue(SearchTextProperty, value);
    }

    /// <summary>Quiet period before SearchText updates (default 300 ms).</summary>
    public TimeSpan Delay
    {
        get => (TimeSpan)GetValue(DelayProperty);
        set => SetValue(DelayProperty, value);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Commit();
            e.Handled = true;
        }

        base.OnPreviewKeyDown(e);
    }

    private static void OnSearchTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is DebouncedSearchBox box
            && !string.Equals(box.Text, (string)e.NewValue, StringComparison.Ordinal))
        {
            box._suppressTimerRestart = true;
            try
            {
                box.Text = (string)e.NewValue;
            }
            finally
            {
                box._suppressTimerRestart = false;
            }
        }
    }

    private static void OnDelayChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is DebouncedSearchBox box)
        {
            box._timer.Interval = (TimeSpan)e.NewValue;
        }
    }

    private void RestartTimer()
    {
        _timer.Stop();
        _timer.Start();
    }

    private void Commit()
    {
        _timer.Stop();
        SearchText = Text;
    }
}
