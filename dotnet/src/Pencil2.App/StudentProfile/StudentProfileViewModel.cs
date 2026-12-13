// M5 student-profile view models: tab load/save + risk + BM + snapshot.
// Conventions: async-only, cancellation tokens, busy states, dirty-guard via
// HasUnsavedChanges (mirrored to IsDirty for the navigation guard).

using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.StudentProfile.Tabs;
using Pencil2.Application.Auth;
using Pencil2.Application.Absences;
using Pencil2.Application.Issuance;
using Pencil2.Application.Profile;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Domain.Common;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;

namespace Pencil2.App.StudentProfile;

public sealed record StudentProfileRequest(string StudentCode);

public sealed partial class StudentProfileViewModel : PageViewModel, IDirtyAware, IPageActivation, INavigationTarget
{
    private readonly ProfileTabService _tabs;
    private readonly Dictionary<string, ProfileTabViewModel> _tabViewModels;
    private readonly Dictionary<string, DateTime?> _tabUpdatedAts = new(StringComparer.Ordinal);
    private long _profileEditVersion;
    private readonly HashSet<string> _dirtyTabs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _invalidTabs = new(StringComparer.Ordinal);
    private readonly IActorProvider _actor;
    private readonly IAcademicWriteGuard? _writeGuard;
    private readonly DispatcherTimer _riskTimer;
    private readonly IStudentProfileQuery? _profileQuery;
    private readonly IStudentProfileRemoteSource? _remoteProfile;
    private readonly PilotProfileRepository? _pilotProfile;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly StudentQueryService? _students;
    private readonly INavigationService? _navigation;
    private readonly IStudentProfilePrintService? _printer;
    private readonly ICalculationIssuanceStore? _issuanceStore;
    private readonly AmbientDbScope? _readScope;
    private readonly DatabaseLifecycle? _databaseLifecycle;
    private Func<CancellationToken, Task>? _returnToRoster;
    private IReadOnlyList<StudentDto> _pickerStudents = [];
    private (string Year, string Cycle)? _pickerScope;
    private string _searchTerm = string.Empty;
    private StudentDto? _selectedStudent;
    private string? _pickerMessage;
    private StudentProfileRequest? _request;
    private StudentProfileDto? _guidanceProfile;
    private string? _loadedStudentCode;
    private string? _loadedSchoolYear;
    private string? _loadedCycle;
    private long _profileLoadGeneration;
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
    private readonly IAsyncRelayCommand _changeStudentCommand;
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
        TimeProvider? clock = null,
        AmbientDbScope? readScope = null,
        DatabaseLifecycle? databaseLifecycle = null,
        IStudentProfileRemoteSource? remoteProfile = null,
        PilotProfileRepository? pilotProfile = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(actor);
        _actor = actor;
        _tabs = tabs;
        _profileQuery = profileQuery;
        _remoteProfile = remoteProfile;
        _pilotProfile = pilotProfile;
        _writeGuard = writeGuard;
        _schoolYears = schoolYears;
        _students = students;
        _navigation = navigation;
        _printer = printer;
        _readScope = readScope;
        _databaseLifecycle = databaseLifecycle;
        Economic = new(errors);
        Social = new(errors);
        Health = new(errors);
        Followup = new(errors);
        Guidance = new(errors);
        _riskTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _riskTimer.Tick += (_, _) =>
        {
            _riskTimer.Stop();
            try
            {
                RecomputeRisk();
            }
            catch (Exception ex)
            {
                ReportError(ex);
            }
        };
        _tabViewModels = new Dictionary<string, ProfileTabViewModel>(StringComparer.Ordinal)
        {
            ["economic"] = Economic, ["social"] = Social, ["health"] = Health,
            ["followup"] = Followup, ["guidance"] = Guidance,
        };
        foreach ((string tabKey, ProfileTabViewModel tab) in _tabViewModels)
        {
            tab.Changed += (_, _) =>
            {
                _profileEditVersion++;
                MarkDirty();
                _dirtyTabs.Add(tabKey);
                HasUnsavedChanges = true;
                NotifyDirtyTabsChanged();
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
            if (_returnToRoster is not null)
            {
                await _returnToRoster(ct).ConfigureAwait(true);
            }
            else if (_navigation is not null)
            {
                await _navigation.GoBackAsync(ct).ConfigureAwait(true);
            }
        }, () => _returnToRoster is not null || _navigation?.CanGoBack == true);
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
        _changeStudentCommand = GuardedCommand(ct => ChangeStudentAsync(ct), () => !IsBusy && CanChangeStudent);
        ChangeStudentCommand = _changeStudentCommand;
        _reloadTabCommand = GuardedCommand<object?>(
            (parameter, ct) => ReloadTabAsync(parameter as string ?? ConflictedTabKey ?? string.Empty, ct),
            _ => !IsBusy && HasConflict);
        ReloadTabCommand = _reloadTabCommand;
        _overwriteTabCommand = GuardedCommand<object?>(
            (parameter, ct) => OverwriteTabAsync(parameter as string ?? ConflictedTabKey ?? string.Empty, ct),
            _ => !IsBusy && HasConflict && CanWriteProfile);
        OverwriteTabCommand = _overwriteTabCommand;
        _printPreviewCommand = GuardedCommand(ct => PrintAsync(false, ct),
            () => !IsServerProfile && _printer is not null && HasProfile && !IsBusy);
        _blankTrackingCommand = GuardedCommand(ct => PrintAsync(true, ct), () => _printer is not null && !IsBusy);
        PrintPreviewCommand = _printPreviewCommand;
        BlankTrackingCommand = _blankTrackingCommand;

        _issuanceStore = issuanceStore;
        _issuanceHistoryCommand = GuardedCommand(_ =>
        {
            if (!IsServerProfile && _issuanceStore is not null && HasProfile && Profile?.Student is { } student)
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
        }, () => !IsServerProfile && _issuanceStore is not null && HasProfile && !IsBusy);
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
    public ICommand ChangeStudentCommand { get; }
    public ICommand PrintPreviewCommand { get; }
    public ICommand BlankTrackingCommand { get; }
    public ICommand IssuanceHistoryCommand { get; }
    public bool CanChangeStudent => _returnToRoster is null && _students is not null && HasProfile;

    private async Task ChangeStudentAsync(CancellationToken ct)
    {
        if (!CanChangeStudent)
        {
            return;
        }
        if (HasUnsavedChanges && _messages is not null)
        {
            var confirm = await _messages.ConfirmAsync(
                new Pencil2.App.Services.ConfirmRequest(
                    "تغييرات غير محفوظة",
                    "توجد تعديلات غير محفوظة على ملف التلميذ الحالي. هل تريد تجاهلها واختيار تلميذ آخر؟",
                    Pencil2.App.Services.ConfirmType.Warning,
                    ConfirmText: "تجاهل التغييرات"),
                ct).ConfigureAwait(true);
            if (!confirm.Confirmed)
            {
                return;
            }
        }
        long version = _profileEditVersion;
        if (!string.IsNullOrWhiteSpace(SchoolYear))
        {
            await LoadPickerStudentsAsync(ct).ConfigureAwait(true);
        }
        if (version != _profileEditVersion) { return; }
        CancelCorrection();
        _riskTimer.Stop();
        _request = null;
        _guidanceProfile = null;
        _profileLoadGeneration++;
        _loadedStudentCode = null;
        _loadedSchoolYear = null;
        _loadedCycle = null;
        StudentCode = string.Empty;
        SelectedStudent = null;
        PickerMessage = null;
        StatusMessage = null;
        ConflictedTabKey = null;
        ConflictMessage = null;
        _dirtyTabs.Clear();
        HasUnsavedChanges = false;
        NotifyDirtyTabsChanged();
        OnPropertyChanged(nameof(Profile));
        OnPropertyChanged(nameof(HasProfile));
        OnPropertyChanged(nameof(ProfileError));
    }

    private bool IsFullServerProfile => _pilotProfile?.SupportsFullProfile == true && _profileQuery is not null;
    private bool IsServerProfile => _remoteProfile?.IsRemote == true && !IsFullServerProfile;

    private async Task PrintAsync(bool blank, CancellationToken ct)
    {
        if (_printer is null || (!blank && (IsServerProfile || !HasProfile)))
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
    public IReadOnlyList<StudentDto> FilteredStudents =>
        _pickerScope != (SchoolYear, _actor.Current.CycleCode) ? [] : _pickerStudents.Where(s =>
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
        if (_request is null)
        {
            // No direct student: the picker is the first useful action, so the
            // roster is loaded now.
            await LoadPickerStudentsAsync(ct).ConfigureAwait(true);
            return;
        }

        // Phase 3 (page-data-loading): a direct profile request's first useful
        // action is the student's own file. The full year roster was previously
        // read before that load even though the picker stays hidden while a
        // profile is shown; load it only if the picker fallback is reached.
        StudentCode = _request.StudentCode;
        await LoadAsync(ct).ConfigureAwait(true);
        if (!HasProfile && ProfileError is null)
        {
            PickerMessage = "التلميذ غير مسجل في السلك أو السنة المحددين";
            await LoadPickerStudentsAsync(ct).ConfigureAwait(true);
        }
    }

    private async Task LoadPickerStudentsAsync(CancellationToken ct)
    {
        var scope = (Year: SchoolYear, Cycle: _actor.Current.CycleCode);
        if (_students is null || _pickerScope == scope)
        {
            return;
        }

        IReadOnlyList<StudentDto> students = await _students.ListByYearAsync(scope.Year, ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        if (scope != (SchoolYear, _actor.Current.CycleCode))
        {
            return;
        }

        _pickerStudents = students;
        _pickerScope = scope;
        OnPropertyChanged(nameof(FilteredStudents));
    }

    private bool _archivedRosterRecord;

    internal Task LoadFromRosterAsync(
        string code, string name, string schoolYear, bool archived,
        Func<CancellationToken, Task> returnToRoster, CancellationToken ct)
    {
        _returnToRoster = returnToRoster;
        _archivedRosterRecord = archived;
        StudentCode = code;
        SchoolYear = schoolYear;
        LoadingMessage = $"جارٍ تحميل ملف {name}…";
        OnPropertyChanged(nameof(CanWriteProfile));
        return LoadAsync(ct);
    }

    public string LoadingMessage { get; private set; } = "جارٍ تحميل الملف التربوي…";
    public StudentProfileDto? Profile => _guidanceProfile;
    public bool HasProfile => Profile?.Student is not null;
    public bool ShowPicker => _returnToRoster is null && !HasProfile && !IsBusy && ProfileError is null;
    public bool ShowProfileState => HasProfile || IsBusy || ProfileError is not null;
    public string? ProfileError => Profile switch
    {
        { IdentityAvailable: false } => "تعذر تحميل بيانات التلميذ.",
        null or { Student: null } when _returnToRoster is not null =>
            "التلميذ غير مسجل في السلك أو السنة المحددين",
        _ => null,
    };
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

    public EconomicTabViewModel Economic { get; }
    public SocialTabViewModel Social { get; }
    public HealthTabViewModel Health { get; }
    public FollowupTabViewModel Followup { get; }
    public GuidanceTabViewModel Guidance { get; }
    public RiskTabViewModel RiskTab { get; } = new();

    private AcademicWriteDecision? WriteDecision => _writeGuard is null || string.IsNullOrWhiteSpace(SchoolYear)
        ? null : _writeGuard.Evaluate(AcademicWriteIntent.ForYear(Capability.ProfileWrite, SchoolYear));
    public bool CanWriteProfile =>
        !IsServerProfile
        && !_archivedRosterRecord
        && !string.IsNullOrWhiteSpace(SchoolYear)
        && (WriteDecision?.IsAllowed ?? true);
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

    public bool IsGuidanceDirty => _dirtyTabs.Contains("guidance");
    public bool IsSocioEconomicDirty => _dirtyTabs.Contains("economic") || _dirtyTabs.Contains("social");
    public bool IsHealthDirty => _dirtyTabs.Contains("health");
    public bool IsFollowupDirty => _dirtyTabs.Contains("followup");

    public string DirtyTabSummary => _dirtyTabs.Count == 0
        ? string.Empty
        : string.Join("، ", ProfileTabs.Keys
            .Where(_dirtyTabs.Contains)
            .Select(ProfileCorrection.GetTabLabel));

    private void NotifyDirtyTabsChanged()
    {
        OnPropertyChanged(nameof(DirtyTabSummary));
        OnPropertyChanged(nameof(IsGuidanceDirty));
        OnPropertyChanged(nameof(IsSocioEconomicDirty));
        OnPropertyChanged(nameof(IsHealthDirty));
        OnPropertyChanged(nameof(IsFollowupDirty));
    }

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
            OnPropertyChanged(nameof(CanChangeStudent));
        }
        if (e.PropertyName is null or nameof(IsBusy) or nameof(Risk) or nameof(HasProfile) or nameof(HasConflict) or nameof(CanWriteProfile) or nameof(SchoolYear))
        {
            _loadCommand.NotifyCanExecuteChanged();
            _saveTabCommand.NotifyCanExecuteChanged();
            _saveAllTabsCommand.NotifyCanExecuteChanged();
            _printPreviewCommand.NotifyCanExecuteChanged();
            _blankTrackingCommand.NotifyCanExecuteChanged();
            _issuanceHistoryCommand.NotifyCanExecuteChanged();
            _changeStudentCommand.NotifyCanExecuteChanged();
            _reloadTabCommand.NotifyCanExecuteChanged();
            _overwriteTabCommand.NotifyCanExecuteChanged();
            RaiseCorrectionState();
        }
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (HasUnsavedChanges && _messages is not null
            && !(await _messages.ConfirmAsync(new("تغييرات غير محفوظة",
                "هل تريد تجاهل تعديلات الملف وإعادة تحميله؟", Pencil2.App.Services.ConfirmType.Warning), ct)).Confirmed)
        {
            return;
        }
        long openedVersion = _profileEditVersion;
        long loadGeneration = ++_profileLoadGeneration;
        using var loading = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        using IDisposable busy = BeginBusy();
        StatusMessage = null;
        _riskTimer.Stop();
        // Keep the open record and its revisions usable if a same-record refresh fails
        // or the user types during the read. Never carry them across a destination.
        if (!IsLoadedForSave(CaptureSaveContext()))
        {
            _loadedStudentCode = null;
            _loadedSchoolYear = null;
            _loadedCycle = null;
            _guidanceProfile = null;
        }
        OnPropertyChanged(nameof(Profile));
        OnPropertyChanged(nameof(HasProfile));
        OnPropertyChanged(nameof(ProfileError));
        OnPropertyChanged(nameof(CycleLabel));
        OnPropertyChanged(nameof(IsQualifiant));
        bool remoteOverview = IsServerProfile;
        ProfileLoadContext context = new(StudentCode, SchoolYear, _actor.Current.CycleCode, ReferenceDate);
        var (profile, rows) = await ReadDetailsAsync(context, remoteOverview, loading.Token).ConfigureAwait(true);
        loading.Token.ThrowIfCancellationRequested();
        if (loadGeneration != _profileLoadGeneration)
        {
            return;
        }

        if (openedVersion != _profileEditVersion)
        {
            StatusMessage = "تغيّر الملف أثناء التحميل. بقيت التعديلات في الذاكرة.";
            return;
        }
        if (context != new ProfileLoadContext(StudentCode, SchoolYear, _actor.Current.CycleCode, ReferenceDate))
        {
            StatusMessage = "تغير سياق التلميذ أثناء التحميل؛ يرجى إعادة التحميل.";
            return;
        }
        _guidanceProfile = profile;
        if (_guidanceProfile is { Student: null })
        {
            _loadedStudentCode = null;
            _loadedSchoolYear = null;
            _loadedCycle = null;
            OnPropertyChanged(nameof(Profile));
            OnPropertyChanged(nameof(HasProfile));
            OnPropertyChanged(nameof(ProfileError));
            _dirtyTabs.Clear();
            HasUnsavedChanges = false;
            NotifyDirtyTabsChanged();
            return;
        }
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

        OnPropertyChanged(nameof(Profile));
        OnPropertyChanged(nameof(HasProfile));
        OnPropertyChanged(nameof(ProfileError));
        if (!remoteOverview && _guidanceProfile is { GradesAvailable: true })
        {
            Guidance.FillFromGrades(_guidanceProfile.SubjectAverages, _guidanceProfile.Student?.Section, overwrite: false);
        }
        if (remoteOverview)
        {
            _riskTimer.Stop();
            Risk = null;
            OnPropertyChanged(nameof(Risk));
        }
        else
        {
            RecomputeGuidance();
            _riskTimer.Stop();
            RecomputeRisk();
        }
        _loadedStudentCode = context.StudentCode;
        _loadedSchoolYear = context.SchoolYear;
        _loadedCycle = context.CycleCode;
        _dirtyTabs.Clear();
        HasUnsavedChanges = false;
        NotifyDirtyTabsChanged();
        if (_invalidTabs.Count > 0)
        {
            StatusMessage = "تعذر قراءة بعض بيانات الملف؛ الحفظ متوقف لحماية البيانات الأصلية.";
        }
    }

    private Task<(StudentProfileDto? Profile, IReadOnlyList<ProfileTabRow> Tabs)> ReadDetailsAsync(
        ProfileLoadContext context, bool remoteOverview, CancellationToken ct)
    {
        if (remoteOverview)
        {
            return ReadRemoteOverviewAsync(context, ct);
        }

        if (IsFullServerProfile)
        {
            return ReadFromStoresAsync(ct);
        }

        // SQLite's async provider can run queries synchronously on the calling thread.
        return Task.Run(() => _databaseLifecycle?.RunSharedAsync(ReadWithConnectionAsync, ct)
            ?? ReadWithConnectionAsync(ct), ct);

        Task<(StudentProfileDto?, IReadOnlyList<ProfileTabRow>)> ReadWithConnectionAsync(CancellationToken token) =>
            _readScope?.ReadAsync(ReadFromStoresAsync, token) ?? ReadFromStoresAsync(token);

        async Task<(StudentProfileDto?, IReadOnlyList<ProfileTabRow>)> ReadFromStoresAsync(CancellationToken token)
        {
            StudentProfileDto? profile = _profileQuery is null ? null
                : await _profileQuery.BuildAsync(context.StudentCode, context.SchoolYear, context.ReferenceDate, token)
                    .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (profile is { Student: null } || context.CycleCode != _actor.Current.CycleCode)
            {
                return (profile, []);
            }

            var tabs = await _tabs.GetAllTabsAsync(
                context.StudentCode, context.SchoolYear, context.CycleCode ?? string.Empty, token).ConfigureAwait(false);
            return (profile, tabs);
        }
    }

    private async Task<(StudentProfileDto? Profile, IReadOnlyList<ProfileTabRow> Tabs)> ReadRemoteOverviewAsync(
        ProfileLoadContext context, CancellationToken ct)
    {
        StudentProfileOverviewResponse overview = await _remoteProfile!
            .GetOverviewAsync(context.StudentCode, context.SchoolYear, context.CycleCode ?? string.Empty, ct)
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (context.CycleCode != _actor.Current.CycleCode
            || !string.Equals(overview.CycleCode, context.CycleCode, StringComparison.Ordinal)
            || !string.Equals(overview.SchoolYear, context.SchoolYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("نطاق سنة الجلسة أو السلك التعليمي لا يطابق الطلب.");
        }

        return (StudentProfileOverviewMapper.ToDto(overview), []);
    }

    private readonly record struct ProfileLoadContext(
        string StudentCode, string SchoolYear, string? CycleCode, DateOnly? ReferenceDate);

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
        if (_guidanceProfile?.AgeEvaluation is { FinalRiskLevel: { } ageLevel } age)
        {
            inputs = inputs with
            {
                AgeOverLevel = new(
                    age.Age,
                    age.ExpectedAge,
                    age.AgeGap,
                    age.CompulsoryStatus,
                    age.HistoryAvailable,
                    age.CurrentLevelRepetitions,
                    age.TotalObservedRepetitions,
                    ageLevel,
                    age.ReasonText),
            };
        }
        ComputeRisk(inputs);
        ComputeBmScores();
        RiskTab.Update(inputs, Risk!, _guidanceProfile?.Preliminary == true);
    }

    /// <summary>
    /// Captures the write scope (data school year, education cycle, authenticated
    /// user and session generations) at the moment a save begins.
    /// </summary>
    private ProfileWriteScope CaptureWriteScope(string schoolYear)
    {
        ActorContext actor = _actor.Current;
        CorrectionSessionStamp stamp = _correctionSession?.CorrectionStamp
            ?? new CorrectionSessionStamp(0, 0, null);
        return new ProfileWriteScope(
            schoolYear,
            actor.CycleCode,
            actor.UserId,
            stamp.LoginGeneration,
            stamp.ContextGeneration);
    }

    private readonly record struct ProfileSaveContext(long LoadGeneration, string StudentCode, ProfileWriteScope Scope)
    {
        public string SchoolYear => Scope.SchoolYear;
        public string UpdatedBy => Scope.UserId.ToString(CultureInfo.InvariantCulture);
    }

    private ProfileSaveContext CaptureSaveContext() =>
        new(_profileLoadGeneration, StudentCode, CaptureWriteScope(SchoolYear));

    private bool IsLoadedForSave(ProfileSaveContext context) =>
        _loadedStudentCode == context.StudentCode
        && _loadedSchoolYear == context.SchoolYear
        && _loadedCycle == context.Scope.CycleCode;

    private bool IsSameProfile(ProfileSaveContext context) =>
        context.LoadGeneration == _profileLoadGeneration
        && StudentCode == context.StudentCode
        && SchoolYear == context.SchoolYear;

    private bool CanApplySaveResult(ProfileSaveContext context)
    {
        if (!IsSameProfile(context))
        {
            return false;
        }

        CorrectionSessionStamp? stamp = _correctionSession?.CorrectionStamp;
        if ((stamp is { } liveStamp
                && (liveStamp.LoginGeneration != context.Scope.LoginGeneration
                    || liveStamp.ContextGeneration != context.Scope.ContextGeneration))
            || CaptureWriteScope(context.SchoolYear) != context.Scope)
        {
            StatusMessage = "فشل استكمال الحفظ بسبب تغير السياق؛ أعد تحميل الملف.";
            return false;
        }

        return true;
    }

    private bool CanStartTabSave(ProfileSaveContext context)
    {
        if (IsLoadedForSave(context) || (_profileQuery is null && context.LoadGeneration == 0))
        {
            return true;
        }

        StatusMessage = "حمّل ملف التلميذ في السنة والسلك المحددين قبل الحفظ.";
        return false;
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

        ProfileSaveContext context = CaptureSaveContext();
        if (!CanStartTabSave(context))
        {
            return false;
        }

        using IDisposable busy = BeginBusy();
        string? json = _tabViewModels.TryGetValue(tabKey, out ProfileTabViewModel? tab) ? tab.ToJson() : null;
        var result = await _tabs.SaveTabAsync(new SaveTabRequest(
            context.StudentCode, context.SchoolYear, tabKey, json ?? "{}", UpdatedBy: context.UpdatedBy,
            ExpectedUpdatedAt: _tabUpdatedAts.GetValueOrDefault(tabKey), ExpectedScope: context.Scope), ct)
            .ConfigureAwait(true);
        if (!CanApplySaveResult(context))
        {
            return false;
        }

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
                NotifyDirtyTabsChanged();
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
        ProfileSaveContext context = CaptureSaveContext();
        if (!IsLoadedForSave(context))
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
        var savedContent = _tabViewModels.ToDictionary(pair => pair.Key, pair => pair.Value.ToJson(), StringComparer.Ordinal);
        foreach (string tabKey in ProfileTabs.Keys)
        {
            SaveTabResult result = await _tabs.SaveTabAsync(new SaveTabRequest(
                context.StudentCode, context.SchoolYear, tabKey, savedContent[tabKey], UpdatedBy: context.UpdatedBy,
                ExpectedUpdatedAt: _tabUpdatedAts.GetValueOrDefault(tabKey), ExpectedScope: context.Scope), ct)
                .ConfigureAwait(true);
            if (!CanApplySaveResult(context))
            {
                return;
            }

            if (result.Ok)
            {
                _tabUpdatedAts[tabKey] = result.UpdatedAt;
                if (ConflictedTabKey == tabKey)
                {
                    ConflictedTabKey = null;
                    ConflictMessage = null;
                }
                if (_tabViewModels[tabKey].ToJson() == savedContent[tabKey])
                {
                    _dirtyTabs.Remove(tabKey);
                }
                saved++;
            }
            else
            {
                failed++;
                _dirtyTabs.Add(tabKey);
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
        NotifyDirtyTabsChanged();

        if (failed == 0 && _tabViewModels.Any(pair => pair.Value.ToJson() != savedContent[pair.Key]))
        {
            HasUnsavedChanges = true;
            NotifyDirtyTabsChanged();
            StatusMessage = "تغيرت البيانات أثناء الحفظ؛ يرجى حفظها مجدداً.";
            return;
        }
        if (failed == 0)
        {
            RiskTab.SnapshotError = null;
            try
            {
                await _tabs.SaveRiskSnapshotAsync(new SaveRiskSnapshotRequest(
                    context.StudentCode, context.SchoolYear, Risk!.Final.Score, Risk.Final.Label, context.UpdatedBy,
                    ExpectedScope: context.Scope), ct).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                if (!CanApplySaveResult(context))
                {
                    return;
                }

                UserError err = DescribeError(ex);
                if (err.Kind != ErrorKind.Cancelled)
                {
                    RiskTab.SnapshotError = err.Kind is ErrorKind.Expected or ErrorKind.Known
                        ? err.Message
                        : "تعذر حفظ مؤشر الخطر" + err.ReferenceSuffix;
                }
            }
            if (!CanApplySaveResult(context))
            {
                return;
            }

            if (_tabViewModels.Any(pair => pair.Value.ToJson() != savedContent[pair.Key]))
            {
                HasUnsavedChanges = _dirtyTabs.Count > 0;
                NotifyDirtyTabsChanged();
                StatusMessage = "تغيرت البيانات أثناء الحفظ؛ يرجى حفظها مجدداً.";
                return;
            }
            _dirtyTabs.Clear();
            HasUnsavedChanges = false;
            NotifyDirtyTabsChanged();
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
        ProfileSaveContext context = CaptureSaveContext();
        string opened = tab.ToJson();
        var rows = await _tabs.GetAllTabsAsync(context.StudentCode, context.SchoolYear, context.Scope.CycleCode, ct)
            .ConfigureAwait(true);
        if (!CanApplySaveResult(context)) { return; }
        if (tab.ToJson() != opened)
        {
            StatusMessage = "تغيّر التبويب أثناء التحميل. بقيت التعديلات في الذاكرة.";
            return;
        }
        ProfileTabRow? matching = rows.FirstOrDefault(r => r.TabKey == tabKey);
        tab.Load(matching?.DataJson ?? "{}");
        _tabUpdatedAts[tabKey] = matching?.UpdatedAt;
        _dirtyTabs.Remove(tabKey);
        HasUnsavedChanges = _dirtyTabs.Count > 0;
        NotifyDirtyTabsChanged();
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

        ProfileSaveContext context = CaptureSaveContext();
        if (!CanStartTabSave(context))
        {
            return false;
        }

        using IDisposable busy = BeginBusy();
        string reviewed = tab.ToJson();
        var rows = await _tabs.GetAllTabsAsync(
            context.StudentCode, context.SchoolYear, context.Scope.CycleCode, ct).ConfigureAwait(true);
        if (!CanApplySaveResult(context)) { return false; }
        if (tab.ToJson() != reviewed)
        {
            StatusMessage = "تغيّر التبويب أثناء مراجعة التعارض. راجع التعديلات قبل الحفظ.";
            return false;
        }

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
        _riskTimer.Stop();
        DisposeCorrection();
        base.Dispose();
    }
}

public sealed record ProfileScaleOption(int Value, string Label);
