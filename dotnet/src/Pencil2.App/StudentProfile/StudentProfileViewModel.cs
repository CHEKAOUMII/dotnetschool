// M5 student-profile view models: tab load/save + risk + BM + snapshot.
// Conventions: async-only, cancellation tokens, busy states, dirty-guard via
// HasUnsavedChanges (mirrored to IsDirty for the navigation guard).

using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.StudentProfile.Tabs;
using Pencil2.Application.Auth;
using Pencil2.Application.Absences;
using Pencil2.Application.Issuance;
using Pencil2.Application.Profile;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Grading;

namespace Pencil2.App.StudentProfile;

public sealed record StudentProfileRequest(string StudentCode);

public sealed partial class StudentProfileViewModel : PageViewModel, IDirtyAware, IPageActivation, INavigationTarget
{
    private readonly ProfileTabService _tabs;
    private readonly Dictionary<string, ProfileTabViewModel> _tabViewModels;
    private readonly Dictionary<string, DateTime?> _tabUpdatedAts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dirtyTabs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _invalidTabs = new(StringComparer.Ordinal);
    private readonly IActorProvider _actor;
    private readonly IAcademicWriteGuard? _writeGuard;
    private readonly DispatcherTimer _riskTimer;
    private readonly IStudentProfileQuery? _profileQuery;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly StudentQueryService? _students;
    private readonly INavigationService? _navigation;
    private readonly IStudentProfilePrintService? _printer;
    private readonly ICalculationIssuanceStore? _issuanceStore;
    private IReadOnlyList<StudentDto> _pickerStudents = [];
    private string _searchTerm = string.Empty;
    private StudentDto? _selectedStudent;
    private string? _pickerMessage;
    private StudentProfileRequest? _request;
    private StudentProfileDto? _guidanceProfile;
    private string? _loadedStudentCode;
    private string? _loadedSchoolYear;
    private string? _loadedCycle;
    private GuidanceResult? _guidanceResult;
    private bool _updatingGuidance;
    private readonly IAsyncRelayCommand _loadCommand;
    private readonly IAsyncRelayCommand<object?> _saveTabCommand;
    private readonly IAsyncRelayCommand _saveAllTabsCommand;
    private readonly IAsyncRelayCommand<object?> _reloadTabCommand;
    private readonly IAsyncRelayCommand<object?> _overwriteTabCommand;
    private readonly IAsyncRelayCommand _printPreviewCommand;
    private readonly IAsyncRelayCommand _blankTrackingCommand;
    private readonly IAsyncRelayCommand _issuanceHistoryCommand;
    private string? _statusMessage;
    private string? _conflictedTabKey;
    private string? _conflictMessage;
    private bool _hasUnsavedChanges;
    private bool _hasValidationErrors;
    private string _studentCode = string.Empty;
    private string _schoolYear = string.Empty;
    private DateOnly? _referenceDate;
    private string? _referenceDateText;

    public StudentProfileViewModel(
        ProfileTabService tabs,
        IActorProvider actor,
        ICommandErrorSink errors,
        IStudentProfileQuery? profileQuery = null,
        IAcademicWriteGuard? writeGuard = null,
        ISchoolYearProvider? schoolYears = null,
        StudentQueryService? students = null,
        INavigationService? navigation = null,
        IStudentProfilePrintService? printer = null,
        ICalculationIssuanceStore? issuanceStore = null,
        Pencil2.App.Services.IMessageService? messages = null,
        ICorrectionSession? correctionSession = null,
        CorrectionExecution? corrections = null,
        TimeProvider? clock = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(actor);
        _actor = actor;
        _tabs = tabs;
        _profileQuery = profileQuery;
        _writeGuard = writeGuard;
        _schoolYears = schoolYears;
        _students = students;
        _navigation = navigation;
        _printer = printer;
        _riskTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _riskTimer.Tick += (_, _) => { _riskTimer.Stop(); RecomputeRisk(); };
        _tabViewModels = new Dictionary<string, ProfileTabViewModel>(StringComparer.Ordinal)
        {
            ["economic"] = Economic, ["social"] = Social, ["health"] = Health,
            ["followup"] = Followup, ["guidance"] = Guidance,
        };
        foreach ((string tabKey, ProfileTabViewModel tab) in _tabViewModels)
        {
            tab.Changed += (_, _) =>
            {
                MarkDirty();
                _dirtyTabs.Add(tabKey);
                HasUnsavedChanges = true;
                OnPropertyChanged(nameof(DirtyTabSummary));
                if (ReferenceEquals(tab, Guidance))
                {
                    RecomputeGuidance();
                }
                ScheduleRiskRecompute();
            };
        }
        _loadCommand = GuardedCommand(ct => LoadAsync(ct), () => !IsBusy);
        LoadCommand = _loadCommand;
        _saveTabCommand = GuardedCommand<object?>(
            (parameter, ct) => SaveTabAsync(parameter as string ?? string.Empty, ct),
            _ => !IsBusy);
        SaveTabCommand = _saveTabCommand;
        _saveAllTabsCommand = GuardedCommand(ct => SaveAllTabsAsync(ct), () => !IsBusy && CanWriteProfile && !HasValidationErrors && (HasProfile || _profileQuery is null));
        SaveAllTabsCommand = _saveAllTabsCommand;
        RefreshGuidanceCommand = GuardedCommand(_ =>
        {
            RefreshGuidance();
            return Task.CompletedTask;
        });
        BackCommand = GuardedCommand(async ct =>
        {
            if (_navigation is not null)
            {
                await _navigation.GoBackAsync(ct).ConfigureAwait(true);
            }
        }, () => _navigation?.CanGoBack == true);
        SelectStudentCommand = GuardedCommand(async ct =>
        {
            if (SelectedStudent is not null)
            {
                _request = new StudentProfileRequest(SelectedStudent.Code);
                StudentCode = SelectedStudent.Code;
                PickerMessage = null;
                await LoadAsync(ct).ConfigureAwait(true);
                if (!HasProfile && ProfileError is null)
                {
                    PickerMessage = "التلميذ غير مسجل في السلك أو السنة المحددين";
                }
            }
        });
        _reloadTabCommand = GuardedCommand<object?>(
            (parameter, ct) => ReloadTabAsync(parameter as string ?? ConflictedTabKey ?? string.Empty, ct),
            _ => !IsBusy && HasConflict);
        ReloadTabCommand = _reloadTabCommand;
        _overwriteTabCommand = GuardedCommand<object?>(
            (parameter, ct) => OverwriteTabAsync(parameter as string ?? ConflictedTabKey ?? string.Empty, ct),
            _ => !IsBusy && HasConflict && CanWriteProfile);
        OverwriteTabCommand = _overwriteTabCommand;
        _printPreviewCommand = GuardedCommand(ct => PrintAsync(false, ct), () => _printer is not null && HasProfile && !IsBusy);
        _blankTrackingCommand = GuardedCommand(ct => PrintAsync(true, ct), () => _printer is not null && !IsBusy);
        PrintPreviewCommand = _printPreviewCommand;
        BlankTrackingCommand = _blankTrackingCommand;

        _issuanceStore = issuanceStore;
        _issuanceHistoryCommand = GuardedCommand(_ =>
        {
            if (_issuanceStore is not null && HasProfile && Profile?.Student is { } student)
            {
                var vm = new StudentProfileIssuanceHistoryViewModel(
                    _issuanceStore,
                    ErrorSink,
                    student.Code,
                    _loadedSchoolYear ?? SchoolYear,
                    student.FullName,
                    _actor.Current.CycleCode,
                    _actor);
                var dlg = new Views.StudentProfileIssuanceHistoryDialog
                {
                    DataContext = vm,
                    Owner = System.Windows.Application.Current?.MainWindow,
                };
                dlg.ShowDialog();
            }
            return Task.CompletedTask;
        }, () => _issuanceStore is not null && HasProfile && !IsBusy);
        IssuanceHistoryCommand = _issuanceHistoryCommand;

        InitializeCorrection(messages, correctionSession, corrections, clock);
    }

    public string StudentCode
    {
        get => _studentCode;
        set => SetProperty(ref _studentCode, value);
    }

    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value))
            {
                OnPropertyChanged(nameof(CanWriteProfile));
                OnPropertyChanged(nameof(ReadOnlyReason));
                _saveAllTabsCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public DateOnly? ReferenceDate
    {
        get => _referenceDate;
        set
        {
            if (SetProperty(ref _referenceDate, value))
            {
                _referenceDateText = value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                OnPropertyChanged(nameof(ReferenceDateText));
            }
        }
    }

    public string? ReferenceDateText
    {
        get => _referenceDateText;
        set
        {
            if (SetProperty(ref _referenceDateText, value))
            {
                DateOnly? parsed = CalculationReferenceDate.TryParseDate(value);
                if (parsed != _referenceDate)
                {
                    _referenceDate = parsed;
                    OnPropertyChanged(nameof(ReferenceDate));
                }
            }
        }
    }

    public object? NavigationParameter => _request;
    public void SetNavigationParameter(object? parameter) => _request = parameter as StudentProfileRequest;
    public ICommand BackCommand { get; }
    public ICommand SelectStudentCommand { get; }
    public ICommand PrintPreviewCommand { get; }
    public ICommand BlankTrackingCommand { get; }
    public ICommand IssuanceHistoryCommand { get; }

    private async Task PrintAsync(bool blank, CancellationToken ct)
    {
        if (_printer is null || (!blank && !HasProfile))
        {
            return;
        }
        var tabs = _tabViewModels.ToDictionary(pair => pair.Key, pair => pair.Value.ToJson(), StringComparer.Ordinal);
        await _printer.PreviewAsync(new StudentProfilePrintRequest(Profile, _loadedSchoolYear ?? SchoolYear, tabs, RiskTab, GuidanceResult, blank, CycleLabel: CycleLabel), ct).ConfigureAwait(true);
    }
    public string? PickerMessage { get => _pickerMessage; private set => SetProperty(ref _pickerMessage, value); }
    public StudentDto? SelectedStudent { get => _selectedStudent; set => SetProperty(ref _selectedStudent, value); }
    public string SearchTerm
    {
        get => _searchTerm;
        set
        {
            if (SetProperty(ref _searchTerm, value))
            {
                OnPropertyChanged(nameof(FilteredStudents));
            }
        }
    }
    public IReadOnlyList<StudentDto> FilteredStudents => _pickerStudents.Where(s =>
        string.IsNullOrWhiteSpace(SearchTerm) || s.FullName.Contains(SearchTerm, StringComparison.CurrentCultureIgnoreCase)
        || s.Code.Contains(SearchTerm, StringComparison.OrdinalIgnoreCase)).ToList();

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears is not null)
        {
            SchoolYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }
        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            PickerMessage = "السنة الدراسية غير محددة";
            return;
        }
        if (_students is not null)
        {
            _pickerStudents = await _students.ListByYearAsync(SchoolYear, ct).ConfigureAwait(true);
            OnPropertyChanged(nameof(FilteredStudents));
        }
        if (_request is not null)
        {
            StudentCode = _request.StudentCode;
            await LoadAsync(ct).ConfigureAwait(true);
            if (!HasProfile && ProfileError is null)
            {
                PickerMessage = "التلميذ غير مسجل في السلك أو السنة المحددين";
            }
        }
    }

    public StudentProfileDto? Profile => _guidanceProfile;
    public bool HasProfile => Profile?.Student is not null;
    public bool ShowPicker => !HasProfile && !IsBusy && ProfileError is null;
    public bool ShowProfileState => HasProfile || IsBusy || ProfileError is not null;
    public string? ProfileError => Profile is { IdentityAvailable: false } ? "تعذر تحميل بيانات التلميذ." : null;
    public bool HasValidationErrors
    {
        get => _hasValidationErrors;
        set
        {
            if (SetProperty(ref _hasValidationErrors, value))
            {
                _saveAllTabsCommand.NotifyCanExecuteChanged();
            }
        }
    }
    public bool IsQualifiant => _actor.Current.CycleCode == CycleCodes.Qualifiant;
    public string CycleLabel => _actor.Current.CycleCode switch
    {
        CycleCodes.Primary => "التعليم الابتدائي",
        CycleCodes.Collegial => "التعليم الثانوي الإعدادي",
        CycleCodes.Qualifiant => "التعليم الثانوي التأهيلي",
        _ => "السلك غير محدد",
    };
    public IReadOnlyList<ProfileFieldOption> StreamOptions { get; } = ProfileFieldOptions.Groups["current_stream"];
    public IReadOnlyList<ProfileScaleOption> ScaleOptions { get; } =
        ProfileFieldOptions.ScaleLabels.Select((label, index) => new ProfileScaleOption(index + 1, label)).ToArray();

    public EconomicTabViewModel Economic { get; } = new();
    public SocialTabViewModel Social { get; } = new();
    public HealthTabViewModel Health { get; } = new();
    public FollowupTabViewModel Followup { get; } = new();
    public GuidanceTabViewModel Guidance { get; } = new();
    public RiskTabViewModel RiskTab { get; } = new();

    private AcademicWriteDecision? WriteDecision => _writeGuard is null || string.IsNullOrWhiteSpace(SchoolYear)
        ? null : _writeGuard.Evaluate(AcademicWriteIntent.ForYear(Capability.ProfileWrite, SchoolYear));
    public bool CanWriteProfile => !string.IsNullOrWhiteSpace(SchoolYear) && (WriteDecision?.IsAllowed ?? true);
    public string? ReadOnlyReason => WriteDecision?.Reason;

    public GuidanceResult? GuidanceResult
    {
        get => _guidanceResult;
        private set => SetProperty(ref _guidanceResult, value);
    }

    public ICommand RefreshGuidanceCommand { get; }

    public RiskAssessment? Risk { get; private set; }
    public Dictionary<BmAxis, BmScore> BmScores { get; } = new();

    public bool IsEmpty => BmScores.Count == 0;

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool HasUnsavedChanges
    {
        get => _hasUnsavedChanges;
        set
        {
            if (SetProperty(ref _hasUnsavedChanges, value))
            {
                IsDirty = value;
            }
        }
    }

    public string DirtyTabSummary => _dirtyTabs.Count == 0
        ? string.Empty
        : string.Join("، ", ProfileTabs.Keys
            .Where(_dirtyTabs.Contains)
            .Select(ProfileCorrection.GetTabLabel));

    public string? ConflictedTabKey
    {
        get => _conflictedTabKey;
        private set
        {
            if (SetProperty(ref _conflictedTabKey, value))
            {
                OnPropertyChanged(nameof(HasConflict));
                _reloadTabCommand.NotifyCanExecuteChanged();
                _overwriteTabCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasConflict => !string.IsNullOrEmpty(_conflictedTabKey);

    public string? ConflictMessage
    {
        get => _conflictMessage;
        private set => SetProperty(ref _conflictMessage, value);
    }

    public ICommand LoadCommand { get; }

    /// <summary>CommandParameter is the tab key (economic/social/health/followup/guidance).</summary>
    public ICommand SaveTabCommand { get; }

    public ICommand SaveAllTabsCommand { get; }

    public ICommand ReloadTabCommand { get; }

    public ICommand OverwriteTabCommand { get; }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsBusy) or nameof(HasProfile) or nameof(ProfileError))
        {
            OnPropertyChanged(nameof(ShowPicker));
            OnPropertyChanged(nameof(ShowProfileState));
        }
        if (e.PropertyName is null or nameof(IsBusy) or nameof(Risk) or nameof(HasProfile) or nameof(HasConflict) or nameof(CanWriteProfile) or nameof(SchoolYear))
        {
            _loadCommand.NotifyCanExecuteChanged();
            _saveTabCommand.NotifyCanExecuteChanged();
            _saveAllTabsCommand.NotifyCanExecuteChanged();
            _printPreviewCommand.NotifyCanExecuteChanged();
            _blankTrackingCommand.NotifyCanExecuteChanged();
            _issuanceHistoryCommand.NotifyCanExecuteChanged();
            _reloadTabCommand.NotifyCanExecuteChanged();
            _overwriteTabCommand.NotifyCanExecuteChanged();
            RaiseCorrectionState();
        }
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        StatusMessage = null;
        _loadedStudentCode = null;
        _loadedSchoolYear = null;
        _loadedCycle = null;
        _riskTimer.Stop();
        _guidanceProfile = null;
        OnPropertyChanged(nameof(Profile));
        OnPropertyChanged(nameof(HasProfile));
        OnPropertyChanged(nameof(ProfileError));
        OnPropertyChanged(nameof(CycleLabel));
        OnPropertyChanged(nameof(IsQualifiant));
        string studentCode = StudentCode;
        string schoolYear = SchoolYear;
        string cycleCode = _actor.Current.CycleCode ?? string.Empty;
        string? actorCycle = _actor.Current.CycleCode;
        _guidanceProfile = _profileQuery is null ? null
            : await _profileQuery.BuildAsync(studentCode, schoolYear, ReferenceDate, ct).ConfigureAwait(true);
        if (studentCode != StudentCode || schoolYear != SchoolYear || actorCycle != _actor.Current.CycleCode)
        {
            _guidanceProfile = null;
            StatusMessage = "تغير سياق التلميذ أثناء التحميل؛ يرجى إعادة التحميل.";
            return;
        }
        if (_guidanceProfile is { Student: null })
        {
            OnPropertyChanged(nameof(Profile));
            OnPropertyChanged(nameof(HasProfile));
            OnPropertyChanged(nameof(ProfileError));
            _dirtyTabs.Clear();
            HasUnsavedChanges = false;
            OnPropertyChanged(nameof(DirtyTabSummary));
            return;
        }
        var rows = await _tabs.GetAllTabsAsync(studentCode, schoolYear, cycleCode, ct).ConfigureAwait(true);
        _invalidTabs.Clear();
        _tabUpdatedAts.Clear();
        ConflictedTabKey = null;
        ConflictMessage = null;
        var tabs = _tabViewModels;
        foreach ((string key, ProfileTabViewModel tab) in tabs)
        {
            var matching = rows.FirstOrDefault(row => row.TabKey == key);
            _tabUpdatedAts[key] = matching?.UpdatedAt;
            try
            {
                tab.Load(matching?.DataJson ?? "{}");
            }
            catch (InvalidDataException)
            {
                _invalidTabs.Add(key);
                tab.Load("{}");
            }
        }

        if (studentCode != StudentCode || schoolYear != SchoolYear || actorCycle != _actor.Current.CycleCode)
        {
            _guidanceProfile = null;
            StatusMessage = "تغير سياق التلميذ أثناء التحميل؛ يرجى إعادة التحميل.";
            return;
        }
        OnPropertyChanged(nameof(Profile));
        OnPropertyChanged(nameof(HasProfile));
        OnPropertyChanged(nameof(ProfileError));
        if (_guidanceProfile is { GradesAvailable: true })
        {
            Guidance.FillFromGrades(_guidanceProfile.SubjectAverages, _guidanceProfile.Student?.Section, overwrite: false);
        }
        RecomputeGuidance();
        _riskTimer.Stop();
        RecomputeRisk();
        _loadedStudentCode = studentCode;
        _loadedSchoolYear = schoolYear;
        _loadedCycle = actorCycle;
        _dirtyTabs.Clear();
        HasUnsavedChanges = false;
        OnPropertyChanged(nameof(DirtyTabSummary));
        if (_invalidTabs.Count > 0)
        {
            StatusMessage = "تعذر قراءة بعض بيانات الملف؛ الحفظ متوقف لحماية البيانات الأصلية.";
        }
    }

    private void RefreshGuidance()
    {
        if (_guidanceProfile is { GradesAvailable: true })
        {
            Guidance.FillFromGrades(_guidanceProfile.SubjectAverages, _guidanceProfile.Student?.Section, overwrite: true);
            RecomputeGuidance();
        }
    }

    private void RecomputeGuidance()
    {
        if (_updatingGuidance)
        {
            return;
        }
        _updatingGuidance = true;
        try
        {
            GuidanceResult = Guidance.UpdateAnalysis(_actor.Current.CycleCode);
        }
        finally
        {
            _updatingGuidance = false;
        }
    }

    private void ScheduleRiskRecompute()
    {
        _riskTimer.Stop();
        _riskTimer.Start();
    }

    private void RecomputeRisk()
    {
        var social = new RiskSocialInputs
        {
            Risks = Social.SelectedValues("social_risks"), FamilyStatus = Social.FamilyStatus,
            DistanceKm = Economic.DistanceKm,
        };
        var economic = new RiskEconomicInputs
        {
            Status = Economic.EcoStatus, IncomeSource = Economic.IncomeSource,
            SupportPrograms = Economic.SelectedValues("support_programs"), UnmetNeeds = Economic.SelectedValues("unmet_needs"),
        };
        var health = new RiskHealthInputs
        {
            HealthGen = Health.HealthGen, Disability = Health.Disability,
            LearningDisorders = Health.SelectedValues("learning_disorders"), PsychSymptoms = Health.SelectedValues("psych_symptoms"),
            Substances = Health.SelectedValues("substances"), Treatment = Health.Treatment,
            PsychSupport = Health.PsychSupport, PsychReferral = Health.PsychReferral,
        };
        RiskInputs inputs = RiskInputsBuilder.Build(_guidanceProfile, social, economic, health, GuidanceResult);
        ComputeRisk(inputs);
        ComputeBmScores();
        RiskTab.Update(inputs, Risk!, _guidanceProfile?.Preliminary == true);
    }

    public async Task<bool> SaveTabAsync(string tabKey, CancellationToken ct = default)
    {
        if (_invalidTabs.Count > 0)
        {
            StatusMessage = "تعذر قراءة بعض بيانات الملف؛ الحفظ متوقف لحماية البيانات الأصلية.";
            return false;
        }
        if (!CanWriteProfile)
        {
            StatusMessage = ReadOnlyReason;
            return false;
        }
        if (string.IsNullOrWhiteSpace(tabKey))
        {
            StatusMessage = "مفتاح التبويب مطلوب";
            return false;
        }

        using IDisposable busy = BeginBusy();
        string? json = _tabViewModels.TryGetValue(tabKey, out ProfileTabViewModel? tab) ? tab.ToJson() : null;
        var result = await _tabs.SaveTabAsync(new SaveTabRequest(
            StudentCode, SchoolYear, tabKey, json ?? "{}", UpdatedBy: ActorUserId,
            ExpectedUpdatedAt: _tabUpdatedAts.GetValueOrDefault(tabKey)), ct)
            .ConfigureAwait(true);
        if (result.Ok)
        {
            _tabUpdatedAts[tabKey] = result.UpdatedAt;
            if (ConflictedTabKey == tabKey)
            {
                ConflictedTabKey = null;
                ConflictMessage = null;
            }
            StatusMessage = "تم الحفظ";
            if (tab is not null && tab.ToJson() == json)
            {
                _dirtyTabs.Remove(tabKey);
                HasUnsavedChanges = _dirtyTabs.Count > 0;
                OnPropertyChanged(nameof(DirtyTabSummary));
            }
            return true;
        }

        if (string.Equals(result.Code, "CONCURRENT_CHANGE", StringComparison.Ordinal))
        {
            ConflictedTabKey = tabKey;
            ConflictMessage = "تم تعديل هذه البيانات في جلسة أخرى.";
            StatusMessage = "تعذر الحفظ لوجود تعارض في البيانات؛ يمكنك إعادة تحميل التبويب أو استبدال التغييرات.";
            return false;
        }

        StatusMessage = result.Error;
        return false;
    }

    /// <summary>
    /// Saves every profile tab (economic/social/health/followup/guidance),
    /// mirroring saveAllTabs in student-profile.js: per-tab results with a
    /// saved/failed summary. The dirty flag clears only when all tabs save.
    /// </summary>
    public async Task SaveAllTabsAsync(CancellationToken ct = default)
    {
        if (_invalidTabs.Count > 0)
        {
            StatusMessage = "تعذر قراءة بعض بيانات الملف؛ الحفظ متوقف لحماية البيانات الأصلية.";
            return;
        }
        if (!CanWriteProfile)
        {
            StatusMessage = ReadOnlyReason;
            return;
        }
        if (HasValidationErrors)
        {
            StatusMessage = "يرجى تصحيح القيم غير الصالحة قبل الحفظ.";
            return;
        }
        if (_loadedStudentCode != StudentCode || _loadedSchoolYear != SchoolYear || _loadedCycle != _actor.Current.CycleCode)
        {
            StatusMessage = "حمّل ملف التلميذ في السنة والسلك المحددين قبل الحفظ.";
            return;
        }
        _riskTimer.Stop();
        RecomputeRisk();
        using IDisposable busy = BeginBusy();
        int saved = 0;
        int failed = 0;
        var failedTabLabels = new List<string>();
        string? firstError = null;
        string studentCode = StudentCode;
        string schoolYear = SchoolYear;
        string? actorCycle = _actor.Current.CycleCode;
        var savedContent = _tabViewModels.ToDictionary(pair => pair.Key, pair => pair.Value.ToJson(), StringComparer.Ordinal);
        foreach (string tabKey in ProfileTabs.Keys)
        {
            SaveTabResult result = await _tabs.SaveTabAsync(new SaveTabRequest(
                studentCode, schoolYear, tabKey, savedContent[tabKey], UpdatedBy: ActorUserId,
                ExpectedUpdatedAt: _tabUpdatedAts.GetValueOrDefault(tabKey)), ct)
                .ConfigureAwait(true);
            if (result.Ok)
            {
                _tabUpdatedAts[tabKey] = result.UpdatedAt;
                if (ConflictedTabKey == tabKey)
                {
                    ConflictedTabKey = null;
                    ConflictMessage = null;
                }
                if (studentCode == StudentCode && schoolYear == SchoolYear && actorCycle == _actor.Current.CycleCode
                    && _tabViewModels[tabKey].ToJson() == savedContent[tabKey])
                {
                    _dirtyTabs.Remove(tabKey);
                }
                saved++;
            }
            else
            {
                failed++;
                if (studentCode == StudentCode && schoolYear == SchoolYear && actorCycle == _actor.Current.CycleCode)
                {
                    _dirtyTabs.Add(tabKey);
                }
                failedTabLabels.Add(ProfileCorrection.GetTabLabel(tabKey));
                firstError ??= result.Error;
                if (string.Equals(result.Code, "CONCURRENT_CHANGE", StringComparison.Ordinal))
                {
                    ConflictedTabKey = tabKey;
                    ConflictMessage = "تم تعديل هذه البيانات في جلسة أخرى.";
                }
            }
        }

        HasUnsavedChanges = _dirtyTabs.Count > 0;
        OnPropertyChanged(nameof(DirtyTabSummary));

        if (failed == 0 && (studentCode != StudentCode || schoolYear != SchoolYear || actorCycle != _actor.Current.CycleCode
            || _tabViewModels.Any(pair => pair.Value.ToJson() != savedContent[pair.Key])))
        {
            HasUnsavedChanges = true;
            OnPropertyChanged(nameof(DirtyTabSummary));
            StatusMessage = "تغيرت البيانات أثناء الحفظ؛ يرجى حفظها مجدداً.";
            return;
        }
        if (failed == 0)
        {
            RiskTab.SnapshotError = null;
            try
            {
                await _tabs.SaveRiskSnapshotAsync(new SaveRiskSnapshotRequest(
                    studentCode, schoolYear, Risk!.Final.Score, Risk.Final.Label, ActorUserId), ct).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                RiskTab.SnapshotError = "تعذر حفظ مؤشر الخطر";
            }
            if (_tabViewModels.Any(pair => pair.Value.ToJson() != savedContent[pair.Key]))
            {
                HasUnsavedChanges = _dirtyTabs.Count > 0;
                OnPropertyChanged(nameof(DirtyTabSummary));
                StatusMessage = "تغيرت البيانات أثناء الحفظ؛ يرجى حفظها مجدداً.";
                return;
            }
            _dirtyTabs.Clear();
            HasUnsavedChanges = false;
            OnPropertyChanged(nameof(DirtyTabSummary));
            StatusMessage = string.Format(
                CultureInfo.InvariantCulture,
                "تم حفظ جميع البيانات ({0} تبويبات)",
                saved);
        }
        else
        {
            string failedSummary = string.Join("، ", failedTabLabels);
            StatusMessage = string.Format(
                CultureInfo.InvariantCulture,
                "تم حفظ {0}، فشل {1} ({2}){3}",
                saved,
                failed,
                failedSummary,
                firstError is null ? string.Empty : " — " + firstError);
        }
    }

    public async Task ReloadTabAsync(string tabKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tabKey) || !_tabViewModels.TryGetValue(tabKey, out ProfileTabViewModel? tab))
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        string studentCode = StudentCode;
        string schoolYear = SchoolYear;
        string cycleCode = _actor.Current.CycleCode ?? string.Empty;
        var rows = await _tabs.GetAllTabsAsync(studentCode, schoolYear, cycleCode, ct).ConfigureAwait(true);
        ProfileTabRow? matching = rows.FirstOrDefault(r => r.TabKey == tabKey);
        tab.Load(matching?.DataJson ?? "{}");
        _tabUpdatedAts[tabKey] = matching?.UpdatedAt;
        _dirtyTabs.Remove(tabKey);
        HasUnsavedChanges = _dirtyTabs.Count > 0;
        OnPropertyChanged(nameof(DirtyTabSummary));
        if (ConflictedTabKey == tabKey)
        {
            ConflictedTabKey = null;
            ConflictMessage = null;
        }
        StatusMessage = "تمت إعادة تحميل التبويب من الخادم.";
    }

    public async Task<bool> OverwriteTabAsync(string tabKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tabKey) || !_tabViewModels.TryGetValue(tabKey, out ProfileTabViewModel? tab))
        {
            return false;
        }

        using IDisposable busy = BeginBusy();
        string studentCode = StudentCode;
        string schoolYear = SchoolYear;
        string cycleCode = _actor.Current.CycleCode ?? string.Empty;
        var rows = await _tabs.GetAllTabsAsync(studentCode, schoolYear, cycleCode, ct).ConfigureAwait(true);
        ProfileTabRow? matching = rows.FirstOrDefault(r => r.TabKey == tabKey);
        _tabUpdatedAts[tabKey] = matching?.UpdatedAt;

        return await SaveTabAsync(tabKey, ct).ConfigureAwait(true);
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
            var data = ParseTab(_tabViewModels.GetValueOrDefault(tabKey)?.ToJson());
            BmScores[axis] = BmScoringEngine.Compute(axis, data);
        }

        BmScores[BmAxis.Socioeconomic] = BmScoringEngine.ComputeSocioeconomic(
            ParseTab(Economic.ToJson()),
            ParseTab(Social.ToJson()));
        OnPropertyChanged(nameof(BmScores));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private string ActorUserId => _actor.Current.UserId.ToString(CultureInfo.InvariantCulture);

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

    public override void Dispose()
    {
        DisposeCorrection();
        base.Dispose();
    }
}

public sealed record ProfileScaleOption(int Value, string Label);
