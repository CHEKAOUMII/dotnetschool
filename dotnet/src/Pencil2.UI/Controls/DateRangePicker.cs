using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using CalendarControl = System.Windows.Controls.Calendar;

namespace Pencil2.UI.Controls;

/// <summary>
/// Unified date range selector: combines FromDate and ToDate inline inputs, an optional days-count badge,
/// and a calendar popup with two-click start/end selection and quick range presets.
/// When <see cref="IsRangeEnabled"/> is false, collapses the end-date segment and selects a single date.
/// </summary>
[TemplatePart(Name = "PART_FromInput", Type = typeof(TextBox))]
[TemplatePart(Name = "PART_ToInput", Type = typeof(TextBox))]
[TemplatePart(Name = "PART_Calendar", Type = typeof(CalendarControl))]
[TemplatePart(Name = "PART_Popup", Type = typeof(Popup))]
[TemplatePart(Name = "PART_TodayButton", Type = typeof(Button))]
[TemplatePart(Name = "PART_TwoDaysButton", Type = typeof(Button))]
[TemplatePart(Name = "PART_ThreeDaysButton", Type = typeof(Button))]
[TemplatePart(Name = "PART_WeekButton", Type = typeof(Button))]
public class DateRangePicker : Control
{
    private const string DisplayDateFormat = "dd/MM/yyyy";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly string[] AcceptedDateFormats = [DisplayDateFormat, "d/M/yyyy", "yyyy-MM-dd"];
    private static readonly CompositeFormat PickEndFormat = CompositeFormat.Parse(UiText.DateRangePickEndFormat);

    public static readonly DependencyProperty FromDateProperty = DependencyProperty.Register(
        nameof(FromDate),
        typeof(string),
        typeof(DateRangePicker),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnDatePropertyChanged));

    public static readonly DependencyProperty ToDateProperty = DependencyProperty.Register(
        nameof(ToDate),
        typeof(string),
        typeof(DateRangePicker),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnDatePropertyChanged));

    public static readonly DependencyProperty IsRangeEnabledProperty = DependencyProperty.Register(
        nameof(IsRangeEnabled),
        typeof(bool),
        typeof(DateRangePicker),
        new PropertyMetadata(true, OnIsRangeEnabledChanged));

    public static readonly DependencyProperty BadgeTextProperty = DependencyProperty.Register(
        nameof(BadgeText),
        typeof(string),
        typeof(DateRangePicker),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IsDropDownOpenProperty = DependencyProperty.Register(
        nameof(IsDropDownOpen),
        typeof(bool),
        typeof(DateRangePicker),
        new FrameworkPropertyMetadata(
            false,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnIsDropDownOpenChanged));

    private static readonly DependencyPropertyKey StatusTextPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(StatusText),
        typeof(string),
        typeof(DateRangePicker),
        new PropertyMetadata(UiText.DateRangePickStart));

    public static readonly DependencyProperty StatusTextProperty = StatusTextPropertyKey.DependencyProperty;

    private CalendarControl? _calendar;
    private Popup? _popup;
    private Button? _todayButton;
    private Button? _twoDaysButton;
    private Button? _threeDaysButton;
    private Button? _weekButton;

    private bool _isSyncingCalendar;
    private bool _awaitingEndDate;
    private DateOnly? _rangeStart;

    static DateRangePicker() =>
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(DateRangePicker),
            new FrameworkPropertyMetadata(typeof(DateRangePicker)));

    public string FromDate
    {
        get => (string)GetValue(FromDateProperty);
        set => SetValue(FromDateProperty, value);
    }

    public string ToDate
    {
        get => (string)GetValue(ToDateProperty);
        set => SetValue(ToDateProperty, value);
    }

    public bool IsRangeEnabled
    {
        get => (bool)GetValue(IsRangeEnabledProperty);
        set => SetValue(IsRangeEnabledProperty, value);
    }

    public string BadgeText
    {
        get => (string)GetValue(BadgeTextProperty);
        set => SetValue(BadgeTextProperty, value);
    }

    public bool IsDropDownOpen
    {
        get => (bool)GetValue(IsDropDownOpenProperty);
        set => SetValue(IsDropDownOpenProperty, value);
    }

    public string StatusText
    {
        get => (string)GetValue(StatusTextProperty);
        private set => SetValue(StatusTextPropertyKey, value);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        if (_calendar is not null)
        {
            _calendar.SelectedDatesChanged -= OnCalendarSelectedDatesChanged;
            _calendar.PreviewMouseUp -= OnCalendarPreviewMouseUp;
        }

        if (_popup is not null)
        {
            _popup.Closed -= OnPopupClosed;
        }

        if (_todayButton is not null)
        {
            _todayButton.Click -= OnTodayPresetClick;
        }

        if (_twoDaysButton is not null)
        {
            _twoDaysButton.Click -= OnTwoDaysPresetClick;
        }

        if (_threeDaysButton is not null)
        {
            _threeDaysButton.Click -= OnThreeDaysPresetClick;
        }

        if (_weekButton is not null)
        {
            _weekButton.Click -= OnWeekPresetClick;
        }

        _calendar = GetTemplateChild("PART_Calendar") as CalendarControl;
        _popup = GetTemplateChild("PART_Popup") as Popup;
        _todayButton = GetTemplateChild("PART_TodayButton") as Button;
        _twoDaysButton = GetTemplateChild("PART_TwoDaysButton") as Button;
        _threeDaysButton = GetTemplateChild("PART_ThreeDaysButton") as Button;
        _weekButton = GetTemplateChild("PART_WeekButton") as Button;

        if (_calendar is not null)
        {
            _calendar.SelectedDatesChanged += OnCalendarSelectedDatesChanged;
            _calendar.PreviewMouseUp += OnCalendarPreviewMouseUp;
        }

        if (_popup is not null)
        {
            _popup.Closed += OnPopupClosed;
        }

        if (_todayButton is not null)
        {
            _todayButton.Click += OnTodayPresetClick;
        }

        if (_twoDaysButton is not null)
        {
            _twoDaysButton.Click += OnTwoDaysPresetClick;
        }

        if (_threeDaysButton is not null)
        {
            _threeDaysButton.Click += OnThreeDaysPresetClick;
        }

        if (_weekButton is not null)
        {
            _weekButton.Click += OnWeekPresetClick;
        }

        UpdateStatusText();
        SyncCalendarFromProperties();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e is { Key: Key.Escape, Handled: false } && IsDropDownOpen)
        {
            IsDropDownOpen = false;
            e.Handled = true;
        }
    }

    private static void OnDatePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (DateRangePicker)d;
        if (!picker._isSyncingCalendar && !picker._awaitingEndDate)
        {
            picker.SyncCalendarFromProperties();
        }
    }

    private static void OnIsRangeEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (DateRangePicker)d;
        picker._awaitingEndDate = false;
        picker._rangeStart = null;
        picker.UpdateStatusText();
        picker.SyncCalendarFromProperties();
    }

    private static void OnIsDropDownOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (DateRangePicker)d;
        if ((bool)e.NewValue)
        {
            picker._awaitingEndDate = false;
            picker._rangeStart = null;
            picker.UpdateStatusText();
            picker.SyncCalendarFromProperties();
        }
    }

    private static void OnCalendarPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (Mouse.Captured is CalendarItem)
        {
            Mouse.Capture(null);
        }
    }

    private void OnPopupClosed(object? sender, EventArgs e)
    {
        _awaitingEndDate = false;
        _rangeStart = null;
        if (IsDropDownOpen)
        {
            IsDropDownOpen = false;
        }
    }

    private void OnCalendarSelectedDatesChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingCalendar || _calendar is null || _calendar.SelectedDates.Count == 0)
        {
            return;
        }

        _isSyncingCalendar = true;
        try
        {
            if (!IsRangeEnabled)
            {
                DateOnly single = DateOnly.FromDateTime(_calendar.SelectedDate ?? _calendar.SelectedDates[0]);
                string formatted = FormatDate(single);
                FromDate = formatted;
                ToDate = formatted;
                _awaitingEndDate = false;
                IsDropDownOpen = false;
                return;
            }

            if (_calendar.SelectedDates.Count > 1)
            {
                DateOnly min = DateOnly.FromDateTime(_calendar.SelectedDates.Min());
                DateOnly max = DateOnly.FromDateTime(_calendar.SelectedDates.Max());
                FromDate = FormatDate(min);
                ToDate = FormatDate(max);
                _awaitingEndDate = false;
                _rangeStart = null;
                UpdateStatusText();
                IsDropDownOpen = false;
                return;
            }

            DateOnly picked = DateOnly.FromDateTime(_calendar.SelectedDates[0]);
            if (!_awaitingEndDate)
            {
                _rangeStart = picked;
                _awaitingEndDate = true;
                string formatted = FormatDate(picked);
                FromDate = formatted;
                ToDate = formatted;
                UpdateStatusText();
            }
            else
            {
                DateOnly start = _rangeStart ?? picked;
                DateOnly end = picked;
                if (end < start)
                {
                    (start, end) = (end, start);
                }

                FromDate = FormatDate(start);
                ToDate = FormatDate(end);
                _calendar.SelectedDates.AddRange(
                    start.ToDateTime(TimeOnly.MinValue),
                    end.ToDateTime(TimeOnly.MinValue));
                _awaitingEndDate = false;
                _rangeStart = null;
                UpdateStatusText();
                IsDropDownOpen = false;
            }
        }
        finally
        {
            _isSyncingCalendar = false;
        }
    }

    private void OnTodayPresetClick(object sender, RoutedEventArgs e) =>
        ApplyPreset(daysCount: 1, forceAnchorToday: true);

    private void OnTwoDaysPresetClick(object sender, RoutedEventArgs e) =>
        ApplyPreset(daysCount: 2, forceAnchorToday: false);

    private void OnThreeDaysPresetClick(object sender, RoutedEventArgs e) =>
        ApplyPreset(daysCount: 3, forceAnchorToday: false);

    private void OnWeekPresetClick(object sender, RoutedEventArgs e) =>
        ApplyPreset(daysCount: 7, forceAnchorToday: false);

    private void ApplyPreset(int daysCount, bool forceAnchorToday)
    {
        DateOnly start = !forceAnchorToday && TryParseDate(FromDate, out DateOnly parsedFrom)
            ? parsedFrom
            : DateOnly.FromDateTime(TimeProvider.System.GetLocalNow().DateTime);
        DateOnly end = IsRangeEnabled ? start.AddDays(Math.Max(0, daysCount - 1)) : start;

        _awaitingEndDate = false;
        _rangeStart = null;
        FromDate = FormatDate(start);
        ToDate = FormatDate(end);
        SyncCalendarFromProperties();
        IsDropDownOpen = false;
    }

    private void SyncCalendarFromProperties()
    {
        if (_calendar is null)
        {
            return;
        }

        _isSyncingCalendar = true;
        try
        {
            _calendar.SelectedDates.Clear();
            if (!TryParseDate(FromDate, out DateOnly from))
            {
                return;
            }

            DateOnly to = IsRangeEnabled && TryParseDate(ToDate, out DateOnly parsedTo) && parsedTo >= from
                ? parsedTo
                : from;

            DateTime startDt = from.ToDateTime(TimeOnly.MinValue);
            DateTime endDt = to.ToDateTime(TimeOnly.MinValue);
            _calendar.DisplayDate = startDt;
            if (startDt == endDt)
            {
                _calendar.SelectedDate = startDt;
            }
            else
            {
                _calendar.SelectedDates.AddRange(startDt, endDt);
            }
        }
        finally
        {
            _isSyncingCalendar = false;
        }
    }

    private void UpdateStatusText()
    {
        if (!IsRangeEnabled)
        {
            StatusText = UiText.DateRangePickSingle;
            return;
        }

        if (_awaitingEndDate && _rangeStart is { } start)
        {
            StatusText = string.Format(Invariant, PickEndFormat, FormatDate(start));
            return;
        }

        StatusText = UiText.DateRangePickStart;
    }

    internal static bool TryParseDate(string? value, out DateOnly date)
    {
        ReadOnlySpan<char> text = value.AsSpan().Trim();
        if (text.IsEmpty)
        {
            date = default;
            return false;
        }

        return DateOnly.TryParseExact(text, AcceptedDateFormats, Invariant, DateTimeStyles.None, out date);
    }

    internal static string FormatDate(DateOnly date) =>
        date.ToString(DisplayDateFormat, Invariant);
}
