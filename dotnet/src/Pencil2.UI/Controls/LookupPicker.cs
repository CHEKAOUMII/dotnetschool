using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Pencil2.UI.Text;

namespace Pencil2.UI.Controls;

public sealed class LookupPickerMatch
{
    public LookupPickerMatch(
        object item,
        string primaryText,
        string? secondaryText,
        string? identifier,
        int score,
        MatchKind kind,
        IReadOnlyList<MatchRange> matchRanges)
    {
        Item = item;
        PrimaryText = primaryText;
        SecondaryText = secondaryText;
        Identifier = identifier;
        Score = score;
        Kind = kind;
        MatchRanges = matchRanges;
    }

    public object Item { get; }
    public string PrimaryText { get; }
    public string? SecondaryText { get; }
    public string? Identifier { get; }
    public int Score { get; }
    public MatchKind Kind { get; }
    public IReadOnlyList<MatchRange> MatchRanges { get; }
    public bool HasSecondaryText => !string.IsNullOrWhiteSpace(SecondaryText);
    public bool HasIdentifier => !string.IsNullOrWhiteSpace(Identifier);
}

public sealed class LookupPickerSelectionChangedEventArgs : EventArgs
{
    public LookupPickerSelectionChangedEventArgs(object? selectedItem, object? selectedValue)
    {
        SelectedItem = selectedItem;
        SelectedValue = selectedValue;
    }

    public object? SelectedItem { get; }
    public object? SelectedValue { get; }
}

[TemplatePart(Name = "PART_Trigger", Type = typeof(ToggleButton))]
[TemplatePart(Name = "PART_Clear", Type = typeof(Button))]
[TemplatePart(Name = "PART_SearchInput", Type = typeof(TextBox))]
[TemplatePart(Name = "PART_Popup", Type = typeof(Popup))]
[TemplatePart(Name = "PART_Matches", Type = typeof(ListBox))]
[TemplatePart(Name = "PART_Status", Type = typeof(TextBlock))]
[TemplatePart(Name = "PART_LiveRegion", Type = typeof(TextBlock))]
public class LookupPicker : Selector
{
    private readonly ObservableCollection<LookupPickerMatch> _matches = [];
    private ToggleButton? _trigger;
    private Button? _clear;
    private TextBox? _searchInput;
    private ListBox? _matchesList;
    private TextBlock? _status;
    private TextBlock? _liveRegion;
    private SelectionSnapshot? _selectionBeforeOpen;
    private bool _preserveSelectionOnClose = true;
    private bool _suppressSearchText;
    private bool _suppressSelectionSync;
    private bool _reconciliationPending;
    private string _lastAnnouncedStatus = string.Empty;

    private static readonly DependencyPropertyKey MatchesPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(Matches),
            typeof(IReadOnlyList<LookupPickerMatch>),
            typeof(LookupPicker),
            new PropertyMetadata(Array.Empty<LookupPickerMatch>()));

    public static readonly DependencyProperty MatchesProperty = MatchesPropertyKey.DependencyProperty;

    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(
            nameof(Text),
            typeof(string),
            typeof(LookupPicker),
            new FrameworkPropertyMetadata(
                string.Empty,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnTextChanged));

    public static readonly DependencyProperty IsDropDownOpenProperty =
        DependencyProperty.Register(
            nameof(IsDropDownOpen),
            typeof(bool),
            typeof(LookupPicker),
            new FrameworkPropertyMetadata(
                false,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnIsDropDownOpenChanged));

    public static readonly DependencyProperty PlaceholderProperty =
        DependencyProperty.Register(
            nameof(Placeholder),
            typeof(string),
            typeof(LookupPicker),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SecondaryMemberPathProperty =
        DependencyProperty.Register(
            nameof(SecondaryMemberPath),
            typeof(string),
            typeof(LookupPicker),
            new PropertyMetadata(null, OnLookupShapeChanged));

    public static readonly DependencyProperty IdentifierMemberPathProperty =
        DependencyProperty.Register(
            nameof(IdentifierMemberPath),
            typeof(string),
            typeof(LookupPicker),
            new PropertyMetadata(null, OnLookupShapeChanged));

    public static readonly DependencyProperty ShowDetailsProperty =
        DependencyProperty.Register(
            nameof(ShowDetails),
            typeof(bool),
            typeof(LookupPicker),
            new PropertyMetadata(true, OnLookupShapeChanged));

    public static readonly DependencyProperty HighlightedMatchProperty =
        DependencyProperty.Register(
            nameof(HighlightedMatch),
            typeof(LookupPickerMatch),
            typeof(LookupPicker),
            new PropertyMetadata(null, OnHighlightedMatchChanged));

    private static readonly DependencyPropertyKey SelectedTextPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(SelectedText),
            typeof(string),
            typeof(LookupPicker),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SelectedTextProperty = SelectedTextPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey SelectedCodePropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(SelectedCode),
            typeof(string),
            typeof(LookupPicker),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty SelectedCodeProperty = SelectedCodePropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey ClearVisibilityPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(ClearVisibility),
            typeof(Visibility),
            typeof(LookupPicker),
            new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty ClearVisibilityProperty = ClearVisibilityPropertyKey.DependencyProperty;

    public static readonly DependencyProperty MatchStatusTextProperty =
        DependencyProperty.Register(
            nameof(MatchStatusText),
            typeof(string),
            typeof(LookupPicker),
            new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty PopupHeightProperty =
        DependencyProperty.Register(
            nameof(PopupHeight),
            typeof(double),
            typeof(LookupPicker),
            new PropertyMetadata(320d));

    static LookupPicker()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(LookupPicker),
            new FrameworkPropertyMetadata(typeof(LookupPicker)));

        ItemsSourceProperty.OverrideMetadata(
            typeof(LookupPicker),
            new FrameworkPropertyMetadata(OnLookupItemsSourceChanged));
        DisplayMemberPathProperty.OverrideMetadata(
            typeof(LookupPicker),
            new FrameworkPropertyMetadata(OnLookupShapeChanged));
        SelectedValuePathProperty.OverrideMetadata(
            typeof(LookupPicker),
            new FrameworkPropertyMetadata(OnLookupShapeChanged));
        SelectedItemProperty.OverrideMetadata(
            typeof(LookupPicker),
            new FrameworkPropertyMetadata(OnSelectedItemChanged));
        SelectedValueProperty.OverrideMetadata(
            typeof(LookupPicker),
            new FrameworkPropertyMetadata(OnSelectedValueChanged));
    }

    public LookupPicker()
    {
        SetValue(MatchesPropertyKey, _matches);
        IsTabStop = false;
    }

    public IReadOnlyList<LookupPickerMatch> Matches => _matches;

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value ?? string.Empty);
    }

    public bool IsDropDownOpen
    {
        get => (bool)GetValue(IsDropDownOpenProperty);
        set => SetValue(IsDropDownOpenProperty, value);
    }

    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value ?? string.Empty);
    }

    public string? SecondaryMemberPath
    {
        get => (string?)GetValue(SecondaryMemberPathProperty);
        set => SetValue(SecondaryMemberPathProperty, value);
    }

    public string? IdentifierMemberPath
    {
        get => (string?)GetValue(IdentifierMemberPathProperty);
        set => SetValue(IdentifierMemberPathProperty, value);
    }

    public bool ShowDetails
    {
        get => (bool)GetValue(ShowDetailsProperty);
        set => SetValue(ShowDetailsProperty, value);
    }

    public LookupPickerMatch? HighlightedMatch
    {
        get => (LookupPickerMatch?)GetValue(HighlightedMatchProperty);
        set => SetValue(HighlightedMatchProperty, value);
    }

    public string SelectedText => (string)GetValue(SelectedTextProperty);
    public string SelectedCode => (string)GetValue(SelectedCodeProperty);
    public Visibility ClearVisibility => (Visibility)GetValue(ClearVisibilityProperty);

    public string MatchStatusText
    {
        get => (string)GetValue(MatchStatusTextProperty);
        set => SetValue(MatchStatusTextProperty, value ?? string.Empty);
    }

    public double PopupHeight
    {
        get => (double)GetValue(PopupHeightProperty);
        set => SetValue(PopupHeightProperty, value);
    }

    public event EventHandler<LookupPickerSelectionChangedEventArgs>? SelectionCommitted;

    public void Open()
    {
        if (IsDropDownOpen)
        {
            return;
        }

        _selectionBeforeOpen = CaptureSelection();
        _preserveSelectionOnClose = true;
        IsDropDownOpen = true;
    }

    public void Close(bool preserveSelection = true, bool restoreFocus = true)
    {
        if (!IsDropDownOpen)
        {
            if (preserveSelection)
            {
                RestoreSelectionSnapshot();
            }

            if (restoreFocus)
            {
                RestoreTriggerFocus();
            }
            return;
        }

        _preserveSelectionOnClose = preserveSelection;
        if (!preserveSelection)
        {
            _selectionBeforeOpen = null;
        }

        IsDropDownOpen = false;
        if (restoreFocus)
        {
            RestoreTriggerFocus();
        }
    }

    public void ClearSelection()
    {
        _preserveSelectionOnClose = false;
        _selectionBeforeOpen = null;
        _suppressSelectionSync = true;
        try
        {
            SelectedItem = null;
            SelectedValue = null;
        }
        finally
        {
            _suppressSelectionSync = false;
        }

        Text = string.Empty;
        HighlightedMatch = null;
        IsDropDownOpen = false;
        SyncSelectedDisplay();
        Announce("تم إلغاء الاختيار");
        RestoreTriggerFocus();
    }

    public bool CommitHighlightedMatch()
    {
        LookupPickerMatch? match = HighlightedMatch;
        if (match is null || !_matches.Contains(match))
        {
            return false;
        }

        _preserveSelectionOnClose = false;
        _selectionBeforeOpen = null;
        _suppressSelectionSync = true;
        try
        {
            SelectedItem = match.Item;
            if (!string.IsNullOrWhiteSpace(SelectedValuePath))
            {
                SelectedValue = GetValueForPath(match.Item, SelectedValuePath);
            }
            else
            {
                SelectedValue = match.Item;
            }
        }
        finally
        {
            _suppressSelectionSync = false;
        }

        Text = string.Empty;
        IsDropDownOpen = false;
        SyncSelectedDisplay();
        SelectionCommitted?.Invoke(
            this,
            new LookupPickerSelectionChangedEventArgs(SelectedItem, SelectedValue));
        Announce(string.IsNullOrWhiteSpace(SelectedText)
            ? "تم تحديد عنصر"
            : $"تم تحديد {SelectedText}");
        RestoreTriggerFocus();
        return true;
    }

    public void MoveHighlight(int offset)
    {
        if (_matches.Count == 0)
        {
            HighlightedMatch = null;
            return;
        }

        int index = HighlightedMatch is null ? -1 : _matches.IndexOf(HighlightedMatch);
        if (index < 0)
        {
            index = offset > 0 ? 0 : _matches.Count - 1;
        }
        else
        {
            index = Math.Clamp(index + offset, 0, _matches.Count - 1);
        }

        HighlightedMatch = _matches[index];
        if (_matchesList is not null)
        {
            _matchesList.SelectedItem = HighlightedMatch;
            _matchesList.ScrollIntoView(HighlightedMatch);
        }
    }

    public void RefreshMatches()
    {
        IEnumerable source =
            ItemsSource as IEnumerable ??
            Items.Cast<object>();

        List<object> items = source.Cast<object>().ToList();
        string query = Text ?? string.Empty;

        IReadOnlyList<RankedMatch<object>> ranked =
            ArabicTextMatcher.Rank(
                items,
                query,
                item => GetDisplayText(item),
                item => GetSecondaryText(item),
                item => GetIdentifier(item));

        _matches.Clear();
        foreach (RankedMatch<object> match in ranked)
        {
            if (!string.IsNullOrWhiteSpace(query) && match.Score <= 0)
            {
                continue;
            }

            string primary = GetDisplayText(match.Item);
            string? secondary = ShowDetails ? GetSecondaryText(match.Item) : null;
            string? identifier = ShowDetails ? GetIdentifier(match.Item) : null;
            _matches.Add(new LookupPickerMatch(
                match.Item,
                primary,
                string.IsNullOrWhiteSpace(secondary) ? null : secondary,
                string.IsNullOrWhiteSpace(identifier) ? null : identifier,
                match.Score,
                match.Kind,
                match.MatchRanges));
        }

        LookupPickerMatch? selectedMatch = null;
        if (SelectedItem is not null)
        {
            selectedMatch = _matches.FirstOrDefault(match =>
                ReferenceEquals(match.Item, SelectedItem) ||
                Equals(match.Item, SelectedItem));
        }

        if (_matches.Count == 0)
        {
            HighlightedMatch = null;
        }
        else
        {
            HighlightedMatch = selectedMatch ?? _matches[0];
        }

        if (_matchesList is not null)
        {
            _matchesList.ItemsSource = _matches;
            _matchesList.SelectedItem = HighlightedMatch;
        }

        MatchStatusText = _matches.Count == 0
            ? "لا توجد نتائج"
            : string.Format(CultureInfo.CurrentCulture, "{0} نتائج", _matches.Count);

        if (IsDropDownOpen)
        {
            AnnounceMatchStatus();
        }

        SyncSelectedDisplay();
    }

    public override void OnApplyTemplate()
    {
        if (_clear is not null)
        {
            _clear.Click -= OnClearClick;
        }

        if (_searchInput is not null)
        {
            _searchInput.TextChanged -= OnSearchTextChanged;
        }

        if (_matchesList is not null)
        {
            _matchesList.SelectionChanged -= OnMatchesSelectionChanged;
            _matchesList.PreviewMouseLeftButtonUp -= OnMatchesMouseUp;
        }

        base.OnApplyTemplate();
        _trigger = GetTemplateChild("PART_Trigger") as ToggleButton;
        _clear = GetTemplateChild("PART_Clear") as Button;
        _searchInput = GetTemplateChild("PART_SearchInput") as TextBox;
        _matchesList = GetTemplateChild("PART_Matches") as ListBox;
        _status = GetTemplateChild("PART_Status") as TextBlock;
        _liveRegion = GetTemplateChild("PART_LiveRegion") as TextBlock;

        if (_clear is not null)
        {
            _clear.Click += OnClearClick;
        }

        if (_searchInput is not null)
        {
            _searchInput.Text = Text;
            _searchInput.TextChanged += OnSearchTextChanged;
            string accessibleName = AutomationProperties.GetName(this);
            AutomationProperties.SetName(
                _searchInput,
                string.IsNullOrWhiteSpace(accessibleName) ? Placeholder : accessibleName);
        }

        if (_matchesList is not null)
        {
            _matchesList.ItemsSource = _matches;
            _matchesList.SelectionChanged += OnMatchesSelectionChanged;
            _matchesList.PreviewMouseLeftButtonUp += OnMatchesMouseUp;
        }

        RefreshMatches();
    }

    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(e);
        RefreshMatches();
        ScheduleSelectionReconciliation();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsDropDownOpen)
        {
            e.Handled = true;
            Close(preserveSelection: true);
            return;
        }

        if ((e.Key == Key.Down && (Keyboard.Modifiers & ModifierKeys.Alt) != 0)
            || (e.Key == Key.Enter && !IsDropDownOpen)
            || (e.Key == Key.Down && !IsDropDownOpen))
        {
            e.Handled = true;
            Open();
            if (e.Key == Key.Down)
            {
                MoveHighlight(1);
            }
            return;
        }

        if (!IsDropDownOpen)
        {
            base.OnPreviewKeyDown(e);
            return;
        }

        switch (e.Key)
        {
            case Key.Up:
                e.Handled = true;
                MoveHighlight(-1);
                break;
            case Key.Down:
                e.Handled = true;
                MoveHighlight(1);
                break;
            case Key.Enter:
                e.Handled = true;
                CommitHighlightedMatch();
                break;
            case Key.Tab:
                Close(preserveSelection: true, restoreFocus: false);
                break;
        }

        base.OnPreviewKeyDown(e);
    }

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.Text) && !char.IsControl(e.Text[0]))
        {
            if (!IsDropDownOpen)
            {
                Open();
            }

            Text = (Text ?? string.Empty) + e.Text;
            if (_searchInput is not null)
            {
                _searchInput.Focus();
                _searchInput.CaretIndex = _searchInput.Text.Length;
            }

            e.Handled = true;
            return;
        }

        base.OnPreviewTextInput(e);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (LookupPicker)d;
        picker.OnTextChanged((string?)e.NewValue);
    }

    private void OnTextChanged(string? text)
    {
        if (!_suppressSearchText)
        {
            if (_searchInput is not null)
            {
                _searchInput.Text = text ?? string.Empty;
            }
        }

        RefreshMatches();
    }

    private static void OnIsDropDownOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (LookupPicker)d;
        picker.OnIsDropDownOpenChanged((bool)e.NewValue);
    }

    private void OnIsDropDownOpenChanged(bool isOpen)
    {
        if (isOpen)
        {
            _preserveSelectionOnClose = true;
            if (_selectionBeforeOpen is null)
            {
                _selectionBeforeOpen = CaptureSelection();
            }

            RefreshMatches();
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Input,
                () =>
                {
                    if (_searchInput is not null)
                    {
                        _searchInput.Focus();
                        _searchInput.SelectAll();
                    }
                });
            return;
        }

        if (_selectionBeforeOpen is not null)
        {
            if (_preserveSelectionOnClose)
            {
                RestoreSelectionSnapshot();
            }

            _selectionBeforeOpen = null;
        }

        HighlightedMatch = null;
    }

    private static void OnLookupItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (LookupPicker)d;
        picker.RefreshMatches();
        picker.ScheduleSelectionReconciliation();
    }

    private static void OnLookupShapeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((LookupPicker)d).RefreshMatches();
        ((LookupPicker)d).SyncSelectedDisplay();
    }

    private static void OnSelectedItemChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (LookupPicker)d;
        if (!picker._suppressSelectionSync)
        {
            picker.SyncSelectedDisplay();
        }
    }

    private static void OnSelectedValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (LookupPicker)d;
        picker.OnSelectedValueChanged(e.NewValue);
    }

    private void OnSelectedValueChanged(object? selectedValue)
    {
        if (_suppressSelectionSync)
        {
            SyncSelectedDisplay();
            return;
        }

        if (selectedValue is null)
        {
            if (SelectedItem is not null)
            {
                _suppressSelectionSync = true;
                try
                {
                    SelectedItem = null;
                }
                finally
                {
                    _suppressSelectionSync = false;
                }
            }

            SyncSelectedDisplay();
            return;
        }

        if (!string.IsNullOrWhiteSpace(SelectedValuePath))
        {
            bool matched = false;
            List<object> candidates = (
                ItemsSource as IEnumerable ??
                Items.Cast<object>()).Cast<object>().ToList();
            foreach (object item in candidates)
            {
                object? value = GetValueForPath(item, SelectedValuePath);
                if (ValuesEqual(value, selectedValue))
                {
                    _suppressSelectionSync = true;
                    try
                    {
                        SelectedItem = item;
                    }
                    finally
                    {
                        _suppressSelectionSync = false;
                    }

                    matched = true;
                    break;
                }
            }

            if (!matched && candidates.Count > 0)
            {
                _suppressSelectionSync = true;
                try
                {
                    SelectedItem = null;
                }
                finally
                {
                    _suppressSelectionSync = false;
                }
            }
        }

        SyncSelectedDisplay();
    }

    private static void OnHighlightedMatchChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var picker = (LookupPicker)d;
        if (picker._matchesList is not null)
        {
            picker._matchesList.SelectedItem = e.NewValue;
            if (e.NewValue is LookupPickerMatch match)
            {
                picker._matchesList.ScrollIntoView(match);
            }
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        ClearSelection();
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_searchInput is null)
        {
            return;
        }

        _suppressSearchText = true;
        try
        {
            Text = _searchInput.Text;
        }
        finally
        {
            _suppressSearchText = false;
        }
    }

    private void OnMatchesSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_matchesList?.SelectedItem is LookupPickerMatch match)
        {
            HighlightedMatch = match;
        }
    }

    private void OnMatchesMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left
            && e.OriginalSource is DependencyObject source
            && _matchesList?.ContainerFromElement(source) is ListBoxItem container
            && container.Content is LookupPickerMatch match)
        {
            HighlightedMatch = match;
            CommitHighlightedMatch();
            e.Handled = true;
        }
    }

    private SelectionSnapshot CaptureSelection() =>
        new(SelectedItem, SelectedValue, Text);

    private void RestoreSelectionSnapshot()
    {
        SelectionSnapshot? snapshot = _selectionBeforeOpen;
        if (snapshot is null)
        {
            return;
        }

        _suppressSelectionSync = true;
        try
        {
            SelectedItem = snapshot.Item;
            SelectedValue = snapshot.Value;
            Text = snapshot.Text;
        }
        finally
        {
            _suppressSelectionSync = false;
        }

        SyncSelectedDisplay();
    }

    private void SyncSelectedDisplay()
    {
        object? item = SelectedItem;
        if (item is null && SelectedValue is not null && !string.IsNullOrWhiteSpace(SelectedValuePath))
        {
            IEnumerable source =
                ItemsSource as IEnumerable ??
                Items.Cast<object>();
            foreach (object candidate in source)
            {
                object? value = GetValueForPath(candidate, SelectedValuePath);
                if (ValuesEqual(value, SelectedValue))
                {
                    item = candidate;
                    break;
                }
            }
        }

        string selectedText;
        string selectedCode;
        if (item is LookupPickerMatch match)
        {
            selectedText = match.PrimaryText;
            selectedCode = match.Identifier ?? string.Empty;
        }
        else if (item is not null)
        {
            selectedText = GetDisplayText(item);
            selectedCode = GetIdentifier(item) ?? string.Empty;
        }
        else
        {
            selectedText = string.Empty;
            selectedCode = string.Empty;
        }

        SetValue(SelectedTextPropertyKey, selectedText);
        SetValue(SelectedCodePropertyKey, ShowDetails ? selectedCode : string.Empty);
        SetValue(
            ClearVisibilityPropertyKey,
            item is null && SelectedValue is null ? Visibility.Collapsed : Visibility.Visible);

        string fieldName = AutomationProperties.GetName(this);
        if (string.IsNullOrWhiteSpace(fieldName))
        {
            fieldName = Placeholder;
        }

        string selectionName = string.IsNullOrWhiteSpace(selectedText)
            ? fieldName
            : $"{fieldName}: {selectedText}";
        if (_trigger is not null)
        {
            AutomationProperties.SetName(_trigger, selectionName);
        }

        if (_searchInput is not null)
        {
            AutomationProperties.SetName(
                _searchInput,
                string.IsNullOrWhiteSpace(fieldName) ? Placeholder : fieldName);
        }
    }

    private string GetDisplayText(object item)
    {
        if (item is LookupPickerMatch match)
        {
            return match.PrimaryText;
        }

        if (item is string text)
        {
            return text;
        }

        if (!string.IsNullOrWhiteSpace(DisplayMemberPath))
        {
            object? value = GetValueForPath(item, DisplayMemberPath);
            if (value is not null)
            {
                return value.ToString()?.Trim() ?? string.Empty;
            }
        }

        foreach (string propertyName in new[]
                 {
                     "LabelAr", "Label", "NameAr", "Name", "FullName", "Text",
                     "PrimaryText", "DisplayText", "Title",
                 })
        {
            object? value = GetValueForProperty(item, propertyName);
            if (value is not null)
            {
                string? resolved = value.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    return resolved;
                }
            }
        }

        return item.ToString()?.Trim() ?? string.Empty;
    }

    private string? GetSecondaryText(object item)
    {
        if (item is LookupPickerMatch match)
        {
            return match.SecondaryText;
        }

        if (!string.IsNullOrWhiteSpace(SecondaryMemberPath))
        {
            object? value = GetValueForPath(item, SecondaryMemberPath);
            return value?.ToString()?.Trim();
        }

        foreach (string propertyName in new[]
                 {
                     "LabelFr", "NameFr", "FrenchLabel", "FrenchName",
                     "SecondaryText", "SecondaryLabel",
                 })
        {
            object? value = GetValueForProperty(item, propertyName);
            if (value is not null)
            {
                string? resolved = value.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    return resolved;
                }
            }
        }

        return null;
    }

    private string? GetIdentifier(object item)
    {
        if (item is LookupPickerMatch match)
        {
            return match.Identifier;
        }

        if (item is string text)
        {
            return text;
        }

        if (!string.IsNullOrWhiteSpace(IdentifierMemberPath))
        {
            object? value = GetValueForPath(item, IdentifierMemberPath);
            return value?.ToString()?.Trim();
        }

        foreach (string propertyName in new[]
                 {
                     "Code", "Ppr", "Massar", "CIN", "StudentCode", "SubjectCode",
                     "SectionCode", "Key", "Id", "Value",
                 })
        {
            object? value = GetValueForProperty(item, propertyName);
            if (value is not null)
            {
                string? resolved = value.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    return resolved;
                }
            }
        }

        return null;
    }

    private static object? GetValueForPath(object item, string path)
    {
        if (item is null)
        {
            return null;
        }

        object? current = item;
        foreach (string segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current is null)
            {
                return null;
            }

            current = GetValueForProperty(current, segment.Trim());
            if (current is null)
            {
                return null;
            }
        }

        return current;
    }

    private static object? GetValueForProperty(object item, string propertyName)
    {
        if (item is null)
        {
            return null;
        }

        if (item is IDictionary dictionary)
        {
            foreach (DictionaryEntry entry in dictionary)
            {
                if (entry.Key is string key &&
                    string.Equals(key, propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    return entry.Value;
                }
            }
        }

        PropertyDescriptorCollection properties = TypeDescriptor.GetProperties(item);
        PropertyDescriptor? property = properties[propertyName];
        if (property is not null)
        {
            return property.GetValue(item);
        }

        Type type = item.GetType();
        System.Reflection.PropertyInfo? info = type.GetProperty(
            propertyName,
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.Public |
            System.Reflection.BindingFlags.IgnoreCase);
        if (info is not null)
        {
            return info.GetValue(item);
        }

        return null;
    }

    private static bool ValuesEqual(object? left, object? right)
    {
        if (left is null || right is null)
        {
            return ReferenceEquals(left, right);
        }

        if (left is string leftText && right is string rightText)
        {
            return string.Equals(leftText.Trim(), rightText.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        return Equals(left, right);
    }

    private void RestoreTriggerFocus()
    {
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Input,
            () => _trigger?.Focus());
    }

    private void ScheduleSelectionReconciliation()
    {
        if (_reconciliationPending || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        _reconciliationPending = true;
        Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            () =>
            {
                _reconciliationPending = false;
                if (SelectedValue is not null && !_suppressSelectionSync)
                {
                    OnSelectedValueChanged(SelectedValue);
                }
            });
    }

    private void AnnounceMatchStatus()
    {
        if (string.Equals(_lastAnnouncedStatus, MatchStatusText, StringComparison.Ordinal))
        {
            return;
        }

        Announce(MatchStatusText);
    }

    private void Announce(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        _lastAnnouncedStatus = message;
        UIElement liveTarget = (UIElement?)_liveRegion ?? (UIElement?)_status ?? this;
        if (!IsLoaded)
        {
            return;
        }

        if (_liveRegion is not null)
        {
            _liveRegion.Text = message;
        }

        if (!AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
        {
            return;
        }

        UIElementAutomationPeer.CreatePeerForElement(liveTarget)?
            .RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private sealed record SelectionSnapshot(object? Item, object? Value, string Text);
}
