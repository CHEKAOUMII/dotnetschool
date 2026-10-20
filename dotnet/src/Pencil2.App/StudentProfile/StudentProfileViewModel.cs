// M5 student-profile view models: tab load/save + risk + BM + snapshot.
// Conventions: async-only, cancellation tokens, busy states, dirty-guard via
// HasUnsavedChanges. Shell services (navigation, messaging) resolve from the
// shell-foundation package (RelayCommand, IDirtyAware dirty-guard).

using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;
using Pencil2.App.Navigation;
using Pencil2.App.Shell;
using Pencil2.Application.Profile;
using Pencil2.Domain.Profile;

namespace Pencil2.App.StudentProfile;

public sealed class StudentProfileViewModel : INotifyPropertyChanged, IDirtyAware
{
    private readonly ProfileTabService _tabs;
    private bool _isBusy;
    private string? _statusMessage;
    private bool _hasUnsavedChanges;
    private string _studentCode = string.Empty;
    private string _schoolYear = string.Empty;
    private string _cycleCode = string.Empty;

    public StudentProfileViewModel(ProfileTabService tabs)
    {
        _tabs = tabs;
        LoadCommand = new RelayCommand(_ => _ = LoadAsync(), _ => !IsBusy);
        SaveTabCommand = new RelayCommand(parameter => _ = SaveTabAsync(parameter as string ?? string.Empty), _ => !IsBusy);
        SaveAllTabsCommand = new RelayCommand(_ => _ = SaveAllTabsAsync(), _ => !IsBusy);
        SaveRiskSnapshotCommand = new RelayCommand(_ => _ = SaveRiskSnapshotAsync(), _ => !IsBusy && Risk is not null);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string StudentCode
    {
        get => _studentCode;
        set => SetProperty(ref _studentCode, value);
    }

    public string SchoolYear
    {
        get => _schoolYear;
        set => SetProperty(ref _schoolYear, value);
    }

    public string CycleCode
    {
        get => _cycleCode;
        set => SetProperty(ref _cycleCode, value);
    }

    public Dictionary<string, string> TabJson { get; } = new(StringComparer.Ordinal);

    public RiskAssessment? Risk { get; private set; }
    public Dictionary<BmAxis, BmScore> BmScores { get; } = new();

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool HasUnsavedChanges
    {
        get => _hasUnsavedChanges;
        set => SetProperty(ref _hasUnsavedChanges, value);
    }

    /// <inheritdoc />
    public bool IsDirty => HasUnsavedChanges;

    /// <inheritdoc />
    public string DirtyMessageKey => "Nav.UnsavedMessage";

    public ICommand LoadCommand { get; }

    /// <summary>CommandParameter is the tab key (economic/social/health/followup/guidance).</summary>
    public ICommand SaveTabCommand { get; }

    public ICommand SaveAllTabsCommand { get; }

    public ICommand SaveRiskSnapshotCommand { get; }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        StatusMessage = null;
        try
        {
            var rows = await Task.Run(
                () => _tabs.GetAllTabs(StudentCode, SchoolYear, CycleCode, ct), ct).ConfigureAwait(true);
            TabJson.Clear();
            foreach (var row in rows)
            {
                TabJson[row.TabKey] = row.DataJson;
            }

            HasUnsavedChanges = false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> SaveTabAsync(string tabKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tabKey))
        {
            StatusMessage = "مفتاح التبويب مطلوب";
            return false;
        }

        IsBusy = true;
        try
        {
            TabJson.TryGetValue(tabKey, out string? json);
            var result = await Task.Run(() => _tabs.SaveTab(new SaveTabRequest(
                StudentCode, SchoolYear, CycleCode, tabKey, json ?? "{}", UpdatedBy: null), ct), ct)
                .ConfigureAwait(true);
            StatusMessage = result.Ok ? "تم الحفظ" : result.Error;
            if (result.Ok)
            {
                HasUnsavedChanges = false;
            }

            return result.Ok;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Saves every profile tab (economic/social/health/followup/guidance),
    /// mirroring saveAllTabs in student-profile.js: per-tab results with a
    /// saved/failed summary. The dirty flag clears only when all tabs save.
    /// </summary>
    public async Task SaveAllTabsAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            int saved = 0;
            int failed = 0;
            string? firstError = null;
            foreach (string tabKey in ProfileTabs.Keys)
            {
                TabJson.TryGetValue(tabKey, out string? json);
                SaveTabResult result = await Task.Run(() => _tabs.SaveTab(new SaveTabRequest(
                    StudentCode, SchoolYear, CycleCode, tabKey, json ?? "{}", UpdatedBy: null), ct), ct)
                    .ConfigureAwait(true);
                if (result.Ok)
                {
                    saved++;
                }
                else
                {
                    failed++;
                    firstError ??= result.Error;
                }
            }

            if (failed == 0)
            {
                HasUnsavedChanges = false;
                StatusMessage = string.Format(
                    CultureInfo.InvariantCulture,
                    "تم حفظ جميع البيانات ({0} تبويبات)",
                    saved);
            }
            else
            {
                StatusMessage = string.Format(
                    CultureInfo.InvariantCulture,
                    "تم حفظ {0}، فشل {1}{2}",
                    saved,
                    failed,
                    firstError is null ? string.Empty : " — " + firstError);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Recomputes risk from caller-supplied inputs (averages/absences come from
    /// the grades/absences slices; profile axes come from the saved tabs).
    /// </summary>
    public void ComputeRisk(RiskInputs inputs)
    {
        Risk = StudentRiskEngine.Compute(inputs);
        OnPropertyChanged(nameof(Risk));
    }

    public void ComputeBmScores()
    {
        BmScores.Clear();
        foreach (var axis in new[] { BmAxis.Economic, BmAxis.Social, BmAxis.Health, BmAxis.Followup, BmAxis.Guidance })
        {
            string tabKey = axis.ToString().ToLowerInvariant();
            var data = ParseTab(TabJson.GetValueOrDefault(tabKey));
            BmScores[axis] = BmScoringEngine.Compute(axis, data);
        }

        BmScores[BmAxis.Socioeconomic] = BmScoringEngine.ComputeSocioeconomic(
            ParseTab(TabJson.GetValueOrDefault("economic")),
            ParseTab(TabJson.GetValueOrDefault("social")));
        OnPropertyChanged(nameof(BmScores));
    }

    public async Task SaveRiskSnapshotAsync(CancellationToken ct = default)
    {
        if (Risk is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var risk = Risk;
            await Task.Run(() => _tabs.SaveRiskSnapshot(new SaveRiskSnapshotRequest(
                StudentCode, SchoolYear, CycleCode, risk.Final.Score,
                risk.Final.Label, UpdatedBy: null), ct), ct).ConfigureAwait(true);
            StatusMessage = "تم حفظ لقطة المؤشر";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static Dictionary<string, object?> ParseTab(string? json)
    {
        var output = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
        {
            return output;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return output;
            }

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                output[prop.Name] = prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString(),
                    JsonValueKind.Number => prop.Value.TryGetInt64(out long l) ? (object)l : prop.Value.GetDouble(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Array => prop.Value.EnumerateArray()
                        .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : e.ToString())
                        .Where(s => s is not null).Cast<string>().ToList(),
                    _ => null
                };
            }
        }
        catch (JsonException)
        {
            // Corrupt tab JSON scores as empty; the save path re-validates.
        }

        return output;
    }

    private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        OnPropertyChanged(name);
    }

    private void OnPropertyChanged(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
