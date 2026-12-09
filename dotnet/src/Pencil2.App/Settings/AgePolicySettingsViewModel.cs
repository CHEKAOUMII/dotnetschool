using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;

namespace Pencil2.App.Settings;

public sealed class ExpectedAgeSettingRow(string level, int age)
    : ObservableObject
{
    public string Level { get; } = level;
    public string DisplayLabel { get; } = LevelDisplayName(level);
    private int _age = age;
    public int Age
    {
        get => _age;
        set => SetProperty(ref _age, value);
    }

    private static string LevelDisplayName(string code) => code.ToUpperInvariant() switch
    {
        "1AP" => "الأولى ابتدائي (1AP)",
        "2AP" => "الثانية ابتدائي (2AP)",
        "3AP" => "الثالثة ابتدائي (3AP)",
        "4AP" => "الرابعة ابتدائي (4AP)",
        "5AP" => "الخامسة ابتدائي (5AP)",
        "6AP" => "السادسة ابتدائي (6AP)",
        "1AC" => "الأولى إعدادي (1AC)",
        "2AC" => "الثانية إعدادي (2AC)",
        "3AC" => "الثالثة إعدادي (3AC)",
        "TC" => "الجذع المشترك (TC)",
        "1BAC" => "الأولى باكالوريا (1BAC)",
        "2BAC" => "الثانية باكالوريا (2BAC)",
        _ => code,
    };
}

public sealed class AgePolicySettingsViewModel : PageViewModel
{
    private readonly LevelAgePolicyService _service;
    private readonly IActorProvider _actor;
    private string _cycleCode = string.Empty;
    private int _compulsoryCutoff = LevelAgePolicy.DefaultCompulsorySchoolingMaxAge;
    private int _riskGapYears = 2;
    private int _criticalGapYears = 3;
    private int _repetitionRiskCount = 2;
    private int _repetitionCriticalCount = 3;
    private int _currentLevelCriticalRepetitions = 2;
    private string _status = string.Empty;
    private bool _applyingPolicy;

    public AgePolicySettingsViewModel(
        LevelAgePolicyService service,
        IActorProvider actor,
        ICommandErrorSink errors)
        : base(errors)
    {
        _service = service;
        _actor = actor;
        SaveCommand = GuardedCommand(ct => SaveAsync(ct), () => CanWrite && !IsBusy);
        ResetCommand = GuardedCommand(ct => ResetAsync(ct), () => CanWrite && !IsBusy);
    }

    public ObservableCollection<ExpectedAgeSettingRow> ExpectedAges { get; } = [];
    public IAsyncRelayCommand SaveCommand { get; }
    public IAsyncRelayCommand ResetCommand { get; }
    public bool CanWrite => _cycleCode.Length > 0
        && AccessPolicy.IsAllowed(_actor.Current, Capability.SchoolSettingsWrite);
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public int CompulsoryCutoff
    {
        get => _compulsoryCutoff;
        set
        {
            if (SetProperty(ref _compulsoryCutoff, value))
            {
                OnPropertyChanged(nameof(LegalExplanation));
            }
        }
    }
    public int RiskGapYears
    {
        get => _riskGapYears;
        set => SetProperty(ref _riskGapYears, value);
    }
    public int CriticalGapYears
    {
        get => _criticalGapYears;
        set => SetProperty(ref _criticalGapYears, value);
    }
    public int RepetitionRiskCount
    {
        get => _repetitionRiskCount;
        set => SetProperty(ref _repetitionRiskCount, value);
    }
    public int RepetitionCriticalCount
    {
        get => _repetitionCriticalCount;
        set => SetProperty(ref _repetitionCriticalCount, value);
    }
    public int CurrentLevelCriticalRepetitions
    {
        get => _currentLevelCriticalRepetitions;
        set => SetProperty(ref _currentLevelCriticalRepetitions, value);
    }

    public string LegalExplanation =>
        "القانون 59.21، المادة 6، الجريدة الرسمية 7485: التمدرس الإجباري من 4 إلى 16 سنة. "
        + $"القيمة {CompulsoryCutoff} هنا حد مبلّغ مضبوط لسياق التقرير";

    public Task LoadAsync(string cycleCode, CancellationToken ct = default) =>
        LoadAsync(cycleCode, _service.GetForCycleAsync, ct);

    internal async Task LoadAsync(
        string cycleCode, Func<string, CancellationToken, Task<LevelAgePolicy>> read, CancellationToken ct)
    {
        string normalizedCycle = (cycleCode ?? string.Empty).Trim();
        if (normalizedCycle.Length == 0)
        {
            Clear();
            return;
        }

        using IDisposable busy = BeginBusy();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        LevelAgePolicy policy = await read(normalizedCycle, operation.Token).ConfigureAwait(true);
        operation.Token.ThrowIfCancellationRequested();
        _cycleCode = normalizedCycle;
        Apply(policy);
        OnPropertyChanged(nameof(CanWrite));
        OnPropertyChanged(nameof(LegalExplanation));
    }

    internal Task<LevelAgePolicy> ReadPolicyAsync(string cycleCode, CancellationToken ct) =>
        _service.GetForCycleAsync(cycleCode, ct);

    public void Clear()
    {
        _applyingPolicy = true;
        try
        {
            _cycleCode = string.Empty;
            DetachExpectedAges();
            ExpectedAges.Clear();
            Status = string.Empty;
            MarkClean();
        }
        finally
        {
            _applyingPolicy = false;
        }

        OnPropertyChanged(nameof(CanWrite));
        OnPropertyChanged(nameof(LegalExplanation));
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        var policy = new LevelAgePolicy
        {
            CompulsorySchoolingMaxAge = CompulsoryCutoff,
            RiskGapYears = RiskGapYears,
            CriticalGapYears = CriticalGapYears,
            RepetitionRiskCount = RepetitionRiskCount,
            RepetitionCriticalCount = RepetitionCriticalCount,
            CurrentLevelCriticalRepetitions = CurrentLevelCriticalRepetitions,
            ExpectedAgesByLevel = ExpectedAges.ToDictionary(row => row.Level, row => row.Age),
        };
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        await _service.SaveForCycleAsync(_cycleCode, policy, operation.Token).ConfigureAwait(true);
        MarkClean();
        Status = "تم حفظ سياسة الأعمار والتكرار.";
        OnPropertyChanged(nameof(LegalExplanation));
    }

    private async Task ResetAsync(CancellationToken ct)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        await _service.ResetForCycleAsync(_cycleCode, operation.Token).ConfigureAwait(true);
        Apply(LevelAgePolicy.DefaultForCycle(_cycleCode));
        Status = "تمت استعادة القيم الافتراضية.";
        OnPropertyChanged(nameof(LegalExplanation));
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsBusy) or nameof(CanWrite))
        {
            SaveCommand.NotifyCanExecuteChanged();
            ResetCommand.NotifyCanExecuteChanged();
        }

        if (!_applyingPolicy && e.PropertyName is nameof(CompulsoryCutoff) or nameof(RiskGapYears)
            or nameof(CriticalGapYears) or nameof(RepetitionRiskCount)
            or nameof(RepetitionCriticalCount) or nameof(CurrentLevelCriticalRepetitions))
        {
            MarkDirty();
        }
    }

    private void Apply(LevelAgePolicy policy)
    {
        _applyingPolicy = true;
        try
        {
            CompulsoryCutoff = policy.CompulsorySchoolingMaxAge;
            RiskGapYears = policy.RiskGapYears;
            CriticalGapYears = policy.CriticalGapYears;
            RepetitionRiskCount = policy.RepetitionRiskCount;
            RepetitionCriticalCount = policy.RepetitionCriticalCount;
            CurrentLevelCriticalRepetitions = policy.CurrentLevelCriticalRepetitions;
            DetachExpectedAges();
            ExpectedAges.Clear();
            foreach (string level in LevelsForCycle(_cycleCode))
            {
                var row = new ExpectedAgeSettingRow(
                    level,
                    policy.ExpectedAgesByLevel.TryGetValue(level, out int age)
                        ? age
                        : LevelAgePolicy.DefaultExpectedAges[level]);
                row.PropertyChanged += OnExpectedAgeChanged;
                ExpectedAges.Add(row);
            }
            MarkClean();
        }
        finally
        {
            _applyingPolicy = false;
        }
    }

    private void OnExpectedAgeChanged(object? sender, PropertyChangedEventArgs e) => MarkDirty();

    private void DetachExpectedAges()
    {
        foreach (ExpectedAgeSettingRow row in ExpectedAges)
        {
            row.PropertyChanged -= OnExpectedAgeChanged;
        }
    }

    public override void Dispose()
    {
        DetachExpectedAges();
        base.Dispose();
    }

    private static IEnumerable<string> LevelsForCycle(string cycle) =>
        LevelAgePolicy.LevelKeysForCycle(cycle);
}
