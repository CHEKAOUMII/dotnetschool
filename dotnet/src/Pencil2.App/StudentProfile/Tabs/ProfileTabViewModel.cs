using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Profile;
using Pencil2.Domain.Profile;

namespace Pencil2.App.StudentProfile.Tabs;

public sealed class OptionToggle(ProfileFieldOption option) : ObservableObject
{
    private bool _isSelected;
    public ProfileFieldOption Option { get; } = option;
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
}

public abstract class ProfileTabViewModel : ObservableObject
{
    private readonly string _tab;
    private readonly Dictionary<string, JsonElement> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ObservableCollection<OptionToggle>> _selections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ObservableCollection<OptionToggle>> _radioGroups = new(StringComparer.Ordinal);
    private bool _loading;

    protected ProfileTabViewModel(string tab, ICommandErrorSink? errorSink = null, params string[] selections)
    {
        _tab = tab;
        ClearRadioGroupCommand = PageViewModel.CreateGuardedSyncCommand<string>(
            errorSink,
            ClearRadioGroup,
            CanClearRadioGroup);
        foreach (string key in selections)
        {
            ObservableCollection<OptionToggle> options = new(ProfileFieldOptions.Groups[key].Select(x => new OptionToggle(x)));
            foreach (OptionToggle option in options)
            {
                option.PropertyChanged += (_, e) => SelectionChanged(key, e);
            }
            _selections.Add(key, options);
        }
        foreach (string key in ProfileTabs.Allowlist[tab].Where(key => ProfileFieldOptions.Groups.ContainsKey(key)
            && !_selections.ContainsKey(key) && key != "current_stream"))
        {
            ObservableCollection<OptionToggle> options = new(ProfileFieldOptions.Groups[key].Select(x => new OptionToggle(x)));
            foreach (OptionToggle option in options)
            {
                option.PropertyChanged += (_, e) => RadioChanged(key, option, e);
            }
            _radioGroups.Add(key, options);
        }
    }

    public IReadOnlyDictionary<string, ObservableCollection<OptionToggle>> RadioGroups => _radioGroups;
    public IReadOnlyDictionary<string, string> RadioSelectionLabels =>
        _radioGroups.Keys.ToDictionary(key => key, GetRadioSelectionLabel, StringComparer.Ordinal);
    public IRelayCommand<string> ClearRadioGroupCommand { get; }
    public event EventHandler? Changed;

    private void ClearRadioGroup(string? key)
    {
        if (string.IsNullOrEmpty(key) || !_radioGroups.ContainsKey(key) || Text(key) is null)
        {
            return;
        }

        string property = string.Concat(key.Split('_').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
        SetText(key, null, property);
    }

    private bool CanClearRadioGroup(string? key) =>
        !string.IsNullOrEmpty(key) && _radioGroups.ContainsKey(key) && Text(key) is not null;

    protected string GetRadioSelectionLabel(string key)
    {
        string? value = Text(key);
        if (string.IsNullOrEmpty(value))
        {
            return "لم تسجل المعلومة بعد";
        }

        if (_radioGroups.TryGetValue(key, out var options))
        {
            var match = options.FirstOrDefault(o => o.Option.Value == value);
            if (match is not null)
            {
                return match.Option.LabelAr;
            }
        }

        return $"غير معروف ({value})";
    }

    public void Load(string json)
    {
        SaveTabResult result = ProfileTabSanitizer.Sanitize(_tab, json, out string sanitized);
        if (!result.Ok)
        {
            throw new InvalidDataException("Stored profile data is invalid.");
        }
        using JsonDocument doc = JsonDocument.Parse(sanitized);
        _loading = true;
        try
        {
            _values.Clear();
            foreach (JsonProperty property in doc.RootElement.EnumerateObject())
            {
                _values[property.Name] = property.Value.Clone();
            }
            foreach ((string key, ObservableCollection<OptionToggle> options) in _radioGroups)
            {
                string? selected = Text(key);
                foreach (OptionToggle option in options)
                {
                    option.IsSelected = option.Option.Value == selected;
                }
            }
            foreach ((string key, ObservableCollection<OptionToggle> options) in _selections)
            {
                HashSet<string> selected = _values.TryGetValue(key, out JsonElement element) && element.ValueKind == JsonValueKind.Array
                    ? element.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToHashSet(StringComparer.Ordinal)
                    : [];
                foreach (OptionToggle option in options)
                {
                    option.IsSelected = selected.Contains(option.Option.Value);
                }
            }
        }
        finally
        {
            _loading = false;
        }
        ClearRadioGroupCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(RadioSelectionLabels));
        OnPropertyChanged(string.Empty);
    }

    public string ToJson() => JsonSerializer.Serialize(_values);
    public IReadOnlyList<string> SelectedValues(string key) => StringList(key);
    protected ObservableCollection<OptionToggle> Options(string key) => _selections[key];
    protected string? Text(string key) => _values.TryGetValue(key, out JsonElement value) && value.ValueKind is not JsonValueKind.Null
        ? value.ToString() : null;
    protected double? Number(string key) => double.TryParse(Text(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : null;
    protected int? Scale(string key) => int.TryParse(Text(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;
    protected IReadOnlyList<string> StringList(string key) =>
        _values.TryGetValue(key, out JsonElement value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray()
            : [];
    protected void SetStringList(string key, IReadOnlyList<string> value, string property) => SetValue(key, value, property);
    protected void SetText(string key, string? value, string property) => SetValue(key, value, property);
    protected void SetDate(string key, string? value, string property)
    {
        if (!string.IsNullOrEmpty(value) && !DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            throw new ArgumentException("Date must use yyyy-MM-dd.", nameof(value));
        }
        SetValue(key, value, property);
    }
    protected void SetNumber(string key, double? value, string property)
    {
        if (value is { } number && (number < 0 || !double.IsFinite(number)))
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }
        SetValue(key, value, property);
    }
    protected void SetScale(string key, int? value, string property)
    {
        if (value is < 1 or > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }
        SetValue(key, value, property);
    }
    private void SetValue<T>(string key, T value, string property)
    {
        JsonElement element = JsonSerializer.SerializeToElement(value);
        if (_values.TryGetValue(key, out JsonElement current))
        {
            if (element.ValueKind == JsonValueKind.Null && current.ValueKind == JsonValueKind.Null)
            {
                return;
            }
            if (element.ValueKind != JsonValueKind.Null && current.ValueKind != JsonValueKind.Null && current.ToString() == element.ToString())
            {
                return;
            }
        }
        else if (element.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        _values[key] = element;
        if (_radioGroups.TryGetValue(key, out ObservableCollection<OptionToggle>? radioOptions))
        {
            bool wasLoading = _loading;
            _loading = true;
            try
            {
                string? targetValue = element.ValueKind == JsonValueKind.String ? element.GetString() : null;
                foreach (OptionToggle option in radioOptions)
                {
                    option.IsSelected = targetValue is not null && option.Option.Value == targetValue;
                }
            }
            finally
            {
                _loading = wasLoading;
            }
        }
        OnPropertyChanged(property);
        OnPropertyChanged(nameof(RadioSelectionLabels));
        ClearRadioGroupCommand.NotifyCanExecuteChanged();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RadioChanged(string key, OptionToggle option, PropertyChangedEventArgs e)
    {
        if (!_loading && e.PropertyName == nameof(OptionToggle.IsSelected) && option.IsSelected)
        {
            string property = string.Concat(key.Split('_').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
            SetText(key, option.Option.Value, property);
        }
    }

    private void SelectionChanged(string key, PropertyChangedEventArgs e)
    {
        if (!_loading && e.PropertyName == nameof(OptionToggle.IsSelected))
        {
            HashSet<string> known = _selections[key].Select(x => x.Option.Value).ToHashSet(StringComparer.Ordinal);
            string[] selected = _selections[key].Where(x => x.IsSelected).Select(x => x.Option.Value)
                .Concat(StringList(key).Where(value => !known.Contains(value))).ToArray();
            SetValue(key, selected, key);
        }
    }
}
