// Task 8: «المعطيات المرجعية» page (settings-defaults). Reads the catalogs and
// rule rows from IReferenceDataService, lets a Directeur correct a value
// locally with a mandatory reason (custom over official), reset it back to the
// official value, correct catalog labels, inspect missing rules and read the
// change log. Writes are role-gated by IRuleEditAuthorizer; every successful
// write reloads the edited section and, when this visit already opened them,
// the missing-rule and change-log sections. The active year and
// cycle come from their providers, never from a constructor argument.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;

namespace Pencil2.App.StageRules;

public sealed partial class StageRulesViewModel : PageViewModel, IDisposable, IPageActivation, IDirtyAware
{
    private const int HistoryLimit = 200;
    private const string AllLevelsLabel = "كل المستويات";
    private const string AllStreamsLabel = "كل المسالك";
    private const string WildcardCode = "*";
    private const string EveryLevelRuleLabel = "* — كل المستويات";
    private const string EveryStreamRuleLabel = "* — كل المسالك";
    private const string NoActiveContextMessage =
        "لا توجد سنة دراسية أو سلك نشط. اختر السنة الدراسية والسلك من شريط التطبيق ثم أعد التحميل.";

    private readonly IReferenceDataService referenceData;
    private readonly IReferenceDataReader referenceReads;
    private readonly bool serverReadOnly;
    private readonly IRuleEditAuthorizer authorizer;
    private readonly ISchoolYearProvider schoolYears;
    private readonly ICycleProvider cycles;
    private readonly HistoricalRuleEditor? historicalRules;

    private readonly IAsyncRelayCommand loadCommand;
    private readonly IAsyncRelayCommand refreshCommand;
    private readonly IAsyncRelayCommand editCoefficientCommand;
    private readonly IAsyncRelayCommand editExamCountCommand;
    private readonly IAsyncRelayCommand editWeightCommand;
    private readonly IAsyncRelayCommand editLabelCommand;
    private readonly IAsyncRelayCommand saveCommand;
    private readonly IAsyncRelayCommand cancelCommand;
    private readonly IAsyncRelayCommand resetCommand;
    private readonly IAsyncRelayCommand addCoefficientCommand;
    private readonly IAsyncRelayCommand addExamCountCommand;
    private readonly IAsyncRelayCommand addWeightCommand;
    private readonly IAsyncRelayCommand resolveMissingCommand;
    private readonly IAsyncRelayCommand retrySectionCommand;

    private bool isInitialized;
    private string schoolYear = string.Empty;
    private string cycleCode = string.Empty;
    private string cycleLabel = string.Empty;
    private string? statusMessage;
    private string? errorCode;
    private string? selectedLevelCode = string.Empty;
    private string? selectedStreamCode = string.Empty;
    private string? selectedExamCountLevelCode = string.Empty;
    private string? selectedWeightLevelCode = string.Empty;
    private IReadOnlyList<CoefficientRowViewModel> allCoefficients = [];
    private readonly List<ExamCountRowViewModel> allExamCounts = new();
    private readonly List<WeightRowViewModel> allWeights = new();
    private CoefficientRowViewModel? selectedCoefficient;
    private ExamCountRowViewModel? selectedExamCount;
    private WeightRowViewModel? selectedWeight;
    private LabelRowViewModel? selectedLabel;
    private MissingRuleRowViewModel? selectedMissingRule;
    private RuleEditViewModel? activeEdit;

    public StageRulesViewModel(
        IReferenceDataService referenceData,
        IRuleEditAuthorizer authorizer,
        ISchoolYearProvider schoolYears,
        ICycleProvider cycles,
        ICommandErrorSink errors,
        HistoricalRuleEditor? historicalRules = null,
        RulePackagePanelViewModel? packagePanel = null,
        Pencil2.App.Settings.AgePolicySettingsViewModel? agePolicy = null,
        DatabaseLifecycle? databaseLifecycle = null,
        IReferenceDataReader? serverReads = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(referenceData);
        ArgumentNullException.ThrowIfNull(authorizer);
        ArgumentNullException.ThrowIfNull(schoolYears);
        ArgumentNullException.ThrowIfNull(cycles);
        this.referenceData = referenceData;
        referenceReads = serverReads ?? referenceData;
        serverReadOnly = serverReads is not null;
        this.authorizer = authorizer;
        this.schoolYears = schoolYears;
        this.cycles = cycles;
        this.historicalRules = historicalRules;
        PackagePanel = packagePanel;
        AgePolicy = agePolicy;
        this.databaseLifecycle = databaseLifecycle;
        if (PackagePanel is not null)
        {
            PackagePanel.AfterPublicationAsync = RefreshAsync;
        }

        Coefficients = new BatchObservableCollection<CoefficientRowViewModel>();
        ExamCounts = new BatchObservableCollection<ExamCountRowViewModel>();
        Weights = new BatchObservableCollection<WeightRowViewModel>();
        Labels = new BatchObservableCollection<LabelRowViewModel>();
        MissingRules = new BatchObservableCollection<MissingRuleRowViewModel>();
        ChangeLog = new BatchObservableCollection<ChangeLogRowViewModel>();
        Cycles = new ObservableCollection<ReferenceDataOption>();
        Levels = new ObservableCollection<ReferenceDataOption>();
        Streams = new ObservableCollection<ReferenceDataOption>();
        Subjects = new ObservableCollection<ReferenceDataSubjectOption>();
        LevelFilterOptions = new BatchObservableCollection<ReferenceDataOption>();
        StreamFilterOptions = new BatchObservableCollection<ReferenceDataOption>();
        RuleLevelOptions = new ObservableCollection<ReferenceDataOption>();
        RuleStreamOptions = new ObservableCollection<ReferenceDataOption>();

        loadCommand = GuardedCommand(ct => LoadAsync(ct), () => !IsBusy);
        refreshCommand = GuardedCommand(ct => RefreshAsync(ct), () => !IsBusy && HasContext);
        editCoefficientCommand = GuardedCommand(
            _ =>
            {
                BeginEditCoefficient(SelectedCoefficient);
                return Task.CompletedTask;
            },
            () => CanEdit && !IsBusy && SelectedCoefficient is not null);
        editExamCountCommand = GuardedCommand(
            _ =>
            {
                BeginEditExamCount(SelectedExamCount);
                return Task.CompletedTask;
            },
            () => CanEdit && !IsBusy && SelectedExamCount is not null);
        editWeightCommand = GuardedCommand(
            _ =>
            {
                BeginEditWeight(SelectedWeight);
                return Task.CompletedTask;
            },
            () => CanEdit && !IsBusy && SelectedWeight is not null);
        editLabelCommand = GuardedCommand(
            _ =>
            {
                BeginEditLabel(SelectedLabel);
                return Task.CompletedTask;
            },
            () => CanEdit && !IsBusy && SelectedLabel is not null);
        saveCommand = GuardedCommand(
            ct => SaveEditAsync(ct), () => CanEdit && !IsBusy && ActiveEdit is not null);
        cancelCommand = GuardedCommand(
            _ =>
            {
                CancelEdit();
                return Task.CompletedTask;
            },
            () => ActiveEdit is not null);
        resetCommand = GuardedCommand(
            ct => ResetEditAsync(ct),
            () => CanEdit && !IsBusy && ActiveEdit is { CanReset: true });
        addCoefficientCommand = GuardedCommand(
            _ =>
            {
                BeginAddCoefficient(NullIfEmpty(SelectedLevelCode), NullIfEmpty(SelectedStreamCode));
                return Task.CompletedTask;
            },
            () => CanEdit && !IsBusy && HasContext);
        addExamCountCommand = GuardedCommand(
            _ =>
            {
                BeginAddExamCount(NullIfEmpty(SelectedExamCountLevelCode));
                return Task.CompletedTask;
            },
            () => CanEdit && !IsBusy && HasContext);
        addWeightCommand = GuardedCommand(
            _ =>
            {
                BeginAddWeight(NullIfEmpty(SelectedWeightLevelCode));
                return Task.CompletedTask;
            },
            () => CanEdit && !IsBusy && HasContext);
        resolveMissingCommand = GuardedCommand(
            _ =>
            {
                BeginResolveMissing(SelectedMissingRule);
                return Task.CompletedTask;
            },
            () => CanEdit && !IsBusy && HasContext && SelectedMissingRule is not null);
        retrySectionCommand = GuardedCommand(
            ct => RetrySelectedSectionAsync(ct),
            () => HasSectionError && !IsBusy);
    }

    bool IDirtyAware.IsDirty => IsDirty || AgePolicy?.IsDirty == true;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        NotifyCommands(e.PropertyName);
    }

    // ------------------------------------------------------------ page state

    public string SchoolYear => schoolYear;

    public RulePackagePanelViewModel? PackagePanel { get; }
    public Pencil2.App.Settings.AgePolicySettingsViewModel? AgePolicy { get; }

    public string CycleCode => cycleCode;

    public string CycleLabel => cycleLabel;

    public string ContextBadge => !HasContext
        ? string.Empty
        : string.IsNullOrWhiteSpace(CycleLabel)
            ? $"سنة البيانات: {SchoolYear}"
            : $"{CycleLabel} — سنة البيانات: {SchoolYear}";

    public bool HasContext => schoolYear.Length > 0 && cycleCode.Length > 0;

    public bool HasStreams => Streams.Count > 0;

    /// <summary>False until the first load attempt so the view loads the page once.</summary>
    public bool IsInitialized
    {
        get => isInitialized;
        private set => SetProperty(ref isInitialized, value);
    }

    /// <summary>H15: the edit panel is guarded on navigation (base IsDirty).</summary>
    public string? StatusMessage
    {
        get => statusMessage;
        private set => SetProperty(ref statusMessage, value);
    }

    public string? ErrorCode
    {
        get => errorCode;
        private set => SetProperty(ref errorCode, value);
    }

    /// <summary>Only a Directeur may write reference data.</summary>
    public bool CanEdit => !serverReadOnly && authorizer.CanEditRules;

    public bool CanUseAgePolicy => !serverReadOnly || AgePolicy is not null;

    public bool IsReadOnly => !CanEdit;

    public string SaveActionText => historicalRules?.IsHistorical(SchoolYear) == true
        ? "تأكيد تصحيح سنة سابقة" : "حفظ";

    public string ReadOnlyMessage => IsReadOnly
        ? "وضع القراءة فقط: لا تملك صلاحية تعديل المعطيات المرجعية."
        : string.Empty;

    // ------------------------------------------------------------- catalogs

    public ObservableCollection<ReferenceDataOption> Cycles { get; }

    /// <summary>Levels for the active cycle; the '*' sentinel row is never exposed.</summary>
    public ObservableCollection<ReferenceDataOption> Levels { get; }

    /// <summary>Streams for the active cycle; the '*' sentinel row is never exposed.</summary>
    public ObservableCollection<ReferenceDataOption> Streams { get; }

    public ObservableCollection<ReferenceDataSubjectOption> Subjects { get; }

    /// <summary>Filter combo items: the "all" row (empty code) followed by the levels.</summary>
    public ObservableCollection<ReferenceDataOption> LevelFilterOptions { get; }

    /// <summary>Filter combo items: the "all" row (empty code) followed by the streams.</summary>
    public ObservableCollection<ReferenceDataOption> StreamFilterOptions { get; }

    /// <summary>
    /// Level choices of the «إضافة قاعدة» panel: '*' (every level, the resolver's
    /// fallback row) followed by the cycle levels. Unlike the filters, '*' is a real
    /// rule key here, so it is offered explicitly.
    /// </summary>
    public ObservableCollection<ReferenceDataOption> RuleLevelOptions { get; }

    /// <summary>Stream choices of the «إضافة قاعدة» panel: '*' followed by the cycle streams.</summary>
    public ObservableCollection<ReferenceDataOption> RuleStreamOptions { get; }

    public string? SelectedLevelCode
    {
        get => selectedLevelCode;
        set
        {
            if (SetProperty(ref selectedLevelCode, value))
            {
                RebuildStreamFilterOptions();
                RebuildFilteredCoefficients();
            }
        }
    }

    public string? SelectedStreamCode
    {
        get => selectedStreamCode;
        set
        {
            if (SetProperty(ref selectedStreamCode, value))
            {
                RebuildFilteredCoefficients();
            }
        }
    }

    public string? SelectedExamCountLevelCode
    {
        get => selectedExamCountLevelCode;
        set
        {
            if (SetProperty(ref selectedExamCountLevelCode, value))
            {
                RebuildFilteredExamCounts();
            }
        }
    }

    public string? SelectedWeightLevelCode
    {
        get => selectedWeightLevelCode;
        set
        {
            if (SetProperty(ref selectedWeightLevelCode, value))
            {
                RebuildFilteredWeights();
            }
        }
    }

    public string CoefficientSumDisplay
    {
        get
        {
            if (Coefficients.Count == 0)
            {
                return string.Empty;
            }

            string? firstLevel = Coefficients[0].LevelCode;
            string? firstStream = Coefficients[0].StreamCode;
            bool singleContext = Coefficients.All(row =>
                string.Equals(row.LevelCode, firstLevel, StringComparison.Ordinal)
                && string.Equals(row.StreamCode, firstStream, StringComparison.Ordinal));
            if (!singleContext)
            {
                return string.Empty;
            }

            int sum = Coefficients.Sum(row => row.EffectiveCoefficient ?? 0);
            return $"مجموع المعاملات: {sum}";
        }
    }

    // ----------------------------------------------------------- row lists

    public ObservableCollection<CoefficientRowViewModel> Coefficients { get; }

    public ObservableCollection<ExamCountRowViewModel> ExamCounts { get; }

    public ObservableCollection<WeightRowViewModel> Weights { get; }

    public ObservableCollection<LabelRowViewModel> Labels { get; }

    public ObservableCollection<MissingRuleRowViewModel> MissingRules { get; }

    public ObservableCollection<ChangeLogRowViewModel> ChangeLog { get; }

    public CoefficientRowViewModel? SelectedCoefficient
    {
        get => selectedCoefficient;
        set => SetProperty(ref selectedCoefficient, value);
    }

    public ExamCountRowViewModel? SelectedExamCount
    {
        get => selectedExamCount;
        set => SetProperty(ref selectedExamCount, value);
    }

    public WeightRowViewModel? SelectedWeight
    {
        get => selectedWeight;
        set => SetProperty(ref selectedWeight, value);
    }

    public LabelRowViewModel? SelectedLabel
    {
        get => selectedLabel;
        set => SetProperty(ref selectedLabel, value);
    }

    public MissingRuleRowViewModel? SelectedMissingRule
    {
        get => selectedMissingRule;
        set => SetProperty(ref selectedMissingRule, value);
    }

    // ------------------------------------------------------------- editing

    public RuleEditViewModel? ActiveEdit
    {
        get => activeEdit;
        private set
        {
            if (ReferenceEquals(activeEdit, value))
            {
                return;
            }

            activeEdit = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsEditing));
            OnPropertyChanged(nameof(IsValueEdit));
            OnPropertyChanged(nameof(IsWeightEdit));
            OnPropertyChanged(nameof(IsLabelEdit));
            OnPropertyChanged(nameof(CanResetEdit));
            OnPropertyChanged(nameof(IsNewRule));
            OnPropertyChanged(nameof(ShowRuleLevelPicker));
            OnPropertyChanged(nameof(ShowRuleStreamPicker));
            OnPropertyChanged(nameof(ShowRuleSubjectPicker));
        }
    }

    public bool IsNewRule => ActiveEdit?.IsNew == true;

    public bool ShowRuleLevelPicker => ActiveEdit?.ShowLevelPicker == true;

    /// <summary>Only cycles with real streams (qualifiant) offer a stream choice.</summary>
    public bool ShowRuleStreamPicker => ActiveEdit?.ShowStreamPicker == true && Streams.Count > 0;

    public bool ShowRuleSubjectPicker => ActiveEdit?.ShowSubjectPicker == true;

    public bool IsEditing => ActiveEdit is not null;

    public bool IsValueEdit => ActiveEdit?.IsValueKind == true;

    public bool IsWeightEdit => ActiveEdit?.IsWeight == true;

    public bool IsLabelEdit => ActiveEdit?.IsLabel == true;

    public bool CanResetEdit => CanEdit && ActiveEdit is { CanReset: true };

    // ------------------------------------------------------------ commands

    public ICommand LoadCommand => loadCommand;

    public ICommand RefreshCommand => refreshCommand;

    public ICommand EditCoefficientCommand => editCoefficientCommand;

    public ICommand EditExamCountCommand => editExamCountCommand;

    public ICommand EditWeightCommand => editWeightCommand;

    public ICommand EditLabelCommand => editLabelCommand;

    public ICommand SaveCommand => saveCommand;

    public ICommand CancelCommand => cancelCommand;

    public ICommand ResetCommand => resetCommand;

    public ICommand AddCoefficientCommand => addCoefficientCommand;

    public ICommand AddExamCountCommand => addExamCountCommand;

    public ICommand AddWeightCommand => addWeightCommand;

    /// <summary>Opens «إضافة قاعدة» prefilled from the selected missing-rule gap.</summary>
    public ICommand ResolveMissingCommand => resolveMissingCommand;

    /// <summary>Retries the selected section after its last read failed.</summary>
    public ICommand RetrySectionCommand => retrySectionCommand;

    // ---------------------------------------------------------------- load

    /// <summary>
    /// Reads the active year and cycle, then the coefficient section.
    /// Other sections load when they are opened. A missing year or cycle reads nothing.
    /// </summary>
    /// <summary>Called by the shell each time the page is shown (first successful load only).</summary>
    public Task ActivateAsync(CancellationToken ct = default) =>
        OnUiAsync(() => IsInitialized || IsBusy ? Task.CompletedTask : LoadCoreAsync(ct), ct);

    public Task LoadAsync(CancellationToken ct = default) => OnUiAsync(() => LoadCoreAsync(ct), ct);

    /// <summary>Re-reads catalogs and every section this visit already opened.</summary>
    public Task RefreshAsync(CancellationToken ct = default) => RefreshCoreAsync(ct);

    // --------------------------------------------------------------- edits

    public void BeginEditCoefficient(CoefficientRowViewModel? row)
    {
        if (!CanEdit || row is null)
        {
            return;
        }

        OpenEdit(new RuleEditViewModel(
            RuleEditKind.Coefficient,
            "تعديل معامل مادة",
            Describe(row.SubjectLabel, row.LevelCode, row.StreamCode),
            row.HasCustom)
        {
            CycleCode = row.CycleCode,
            LevelCode = row.LevelCode,
            StreamCode = row.StreamCode,
            SubjectCode = row.SubjectCode,
            Value = row.EffectiveCoefficient ?? row.OfficialCoefficient ?? 0,
        });
    }

    public void BeginEditExamCount(ExamCountRowViewModel? row)
    {
        if (!CanEdit || row is null)
        {
            return;
        }

        OpenEdit(new RuleEditViewModel(
            RuleEditKind.ExamCount,
            "تعديل عدد الفروض",
            Describe(row.SubjectLabel, row.LevelCode, stream: null),
            row.HasCustom)
        {
            CycleCode = row.CycleCode,
            LevelCode = row.LevelCode,
            SubjectCode = row.SubjectCode,
            Value = row.EffectiveExamCount ?? row.OfficialExamCount ?? 0,
        });
    }

    public void BeginEditWeight(WeightRowViewModel? row)
    {
        if (!CanEdit || row is null)
        {
            return;
        }

        OpenEdit(new RuleEditViewModel(
            RuleEditKind.Weight,
            "تعديل نسبة مادة",
            Describe(row.SubjectLabel, row.LevelCode, stream: null),
            row.HasCustom)
        {
            CycleCode = row.CycleCode,
            LevelCode = row.LevelCode,
            SubjectCode = row.SubjectCode,
            ExamWeightPercent = WeightDisplay.ToPercent(row.EffectiveExamWeightBps),
            ActivityWeightPercent = WeightDisplay.ToPercent(row.EffectiveActivityWeightBps),
        });
    }

    public void BeginEditLabel(LabelRowViewModel? row)
    {
        if (!CanEdit || row is null || historicalRules?.IsHistorical(SchoolYear) == true)
        {
            return;
        }

        OpenEdit(new RuleEditViewModel(
            RuleEditKind.Label,
            "تصحيح اسم عربي",
            $"{row.TableLabel}: {row.Code}",
            row.IsCustom)
        {
            CycleCode = row.CycleCode ?? cycleCode,
            TableName = row.TableName,
            CatalogCode = row.Code,
            LabelCycleCode = row.CycleCode,
            LabelText = row.EffectiveLabel,
        });
    }

    /// <summary>
    /// Opens a new local coefficient rule. Level/stream default to the given codes
    /// (the active filters or a missing-rule gap); the subject is picked in the panel.
    /// </summary>
    public void BeginAddCoefficient(string? levelCode = null, string? streamCode = null, string? subjectCode = null)
    {
        if (!CanEdit || !HasContext)
        {
            return;
        }

        OpenEdit(new RuleEditViewModel(
            RuleEditKind.Coefficient, "إضافة معامل مادة", "قاعدة محلية جديدة", canReset: false, isNew: true)
        {
            CycleCode = CycleCode,
            LevelCode = levelCode ?? WildcardCode,
            StreamCode = streamCode ?? WildcardCode,
            SubjectCode = subjectCode,
            Value = 1,
        });
    }

    /// <summary>Opens a new local exam-count rule (level '*' = every level of the cycle).</summary>
    public void BeginAddExamCount(string? levelCode = null, string? subjectCode = null)
    {
        if (!CanEdit || !HasContext)
        {
            return;
        }

        OpenEdit(new RuleEditViewModel(
            RuleEditKind.ExamCount, "إضافة عدد فروض", "قاعدة محلية جديدة", canReset: false, isNew: true)
        {
            CycleCode = CycleCode,
            LevelCode = levelCode ?? WildcardCode,
            SubjectCode = subjectCode,
            Value = 1,
        });
    }

    /// <summary>
    /// Opens a new local subject weight. Both percentages start at 0 on purpose: no
    /// split is guessed, the user types it and the 100% rule is enforced on save.
    /// </summary>
    public void BeginAddWeight(string? levelCode = null, string? subjectCode = null)
    {
        if (!CanEdit || !HasContext)
        {
            return;
        }

        OpenEdit(new RuleEditViewModel(
            RuleEditKind.Weight, "إضافة نسبة مادة", "قاعدة محلية جديدة", canReset: false, isNew: true)
        {
            CycleCode = CycleCode,
            LevelCode = levelCode ?? WildcardCode,
            SubjectCode = subjectCode,
        });
    }

    /// <summary>Opens the matching «إضافة قاعدة» panel prefilled from a missing-rule gap.</summary>
    public void BeginResolveMissing(MissingRuleRowViewModel? gap)
    {
        if (gap is null)
        {
            return;
        }

        string? firstSubject = gap.Subjects.Count > 0 ? gap.Subjects[0].Code : null;
        switch (gap.Kind)
        {
            case MissingRuleKinds.Weight:
                BeginAddWeight(gap.LevelCode, firstSubject);
                break;
            case MissingRuleKinds.ExamCount:
                BeginAddExamCount(gap.LevelCode, firstSubject);
                break;
            default:
                BeginAddCoefficient(gap.LevelCode, gap.StreamCode, firstSubject);
                break;
        }
    }

    public void CancelEdit()
    {
        if (ActiveEdit is null)
        {
            return;
        }

        ActiveEdit.PropertyChanged -= OnEditPropertyChanged;
        ActiveEdit = null;
        ClearErrorStatus();
        MarkClean();
    }

    /// <summary>
    /// Saves the open edit as a local ('custom') rule row. The reason is
    /// mandatory and checked before any service call, so an empty reason
    /// surfaces REASON_REQUIRED with zero writes.
    /// </summary>
    public Task SaveEditAsync(CancellationToken ct = default) =>
        ExecuteWriteAsync(WriteAsync, "تم حفظ التصحيح المحلي وتحديث السجل.", RuleCorrectionAction.Edit, ct);

    /// <summary>Resets the open row back to its official value.</summary>
    public Task ResetEditAsync(CancellationToken ct = default) =>
        ExecuteWriteAsync(ResetToOfficialAsync, "تمت العودة إلى القيمة الرسمية وتحديث السجل.", RuleCorrectionAction.Reset, ct);

    private void RebuildFilteredCoefficients()
    {
        string? level = NullIfEmpty(SelectedLevelCode);
        string? stream = NullIfEmpty(SelectedStreamCode);
        CoefficientRowViewModel? selected = SelectedCoefficient;
        var visible = allCoefficients.Where(row =>
            MatchesFilter(row.LevelCode, level) && MatchesFilter(row.StreamCode, stream)).ToList();

        ReplaceAll(Coefficients, visible);
        if (selected is not null)
        {
            SelectedCoefficient = visible.FirstOrDefault(row =>
                string.Equals(row.LevelCode, selected.LevelCode, StringComparison.Ordinal)
                && string.Equals(row.StreamCode, selected.StreamCode, StringComparison.Ordinal)
                && string.Equals(row.SubjectCode, selected.SubjectCode, StringComparison.Ordinal));
        }

        OnPropertyChanged(nameof(CoefficientSumDisplay));
        UpdateContextStatusIfStillCounting();
    }

    private void RebuildFilteredExamCounts()
    {
        string? filter = NullIfEmpty(SelectedExamCountLevelCode);
        string? subject = SelectedExamCount?.SubjectCode;
        string? level = SelectedExamCount?.LevelCode;
        var visible = new List<ExamCountRowViewModel>();
        foreach (ExamCountRowViewModel row in allExamCounts)
        {
            if (MatchesFilter(row.LevelCode, filter))
            {
                visible.Add(row);
            }
        }

        ReplaceAll(ExamCounts, visible);
        if (subject is not null)
        {
            SelectedExamCount = ExamCounts.FirstOrDefault(row =>
                string.Equals(row.SubjectCode, subject, StringComparison.Ordinal)
                && string.Equals(row.LevelCode, level, StringComparison.Ordinal));
        }
    }

    private void RebuildFilteredWeights()
    {
        string? filter = NullIfEmpty(SelectedWeightLevelCode);
        string? subject = SelectedWeight?.SubjectCode;
        string? level = SelectedWeight?.LevelCode;
        var visible = new List<WeightRowViewModel>();
        foreach (WeightRowViewModel row in allWeights)
        {
            if (MatchesFilter(row.LevelCode, filter))
            {
                visible.Add(row);
            }
        }

        ReplaceAll(Weights, visible);
        if (subject is not null)
        {
            SelectedWeight = Weights.FirstOrDefault(row =>
                string.Equals(row.SubjectCode, subject, StringComparison.Ordinal)
                && string.Equals(row.LevelCode, level, StringComparison.Ordinal));
        }
    }

    private Dictionary<string, string> BuildLevelLabelsMap()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ReferenceDataOption level in Levels)
        {
            map[level.Code] = level.Label;
        }
        return map;
    }

    // --------------------------------------------------------------- writes

    private async Task ExecuteWriteAsync(
        Func<RuleEditViewModel, CancellationToken, Task<RuleEditResult>> write,
        string successMessage,
        RuleCorrectionAction action,
        CancellationToken ct)
    {
        RuleEditViewModel? edit = ActiveEdit;
        if (edit is null)
        {
            return;
        }

        if (!CanEdit)
        {
            SetError(StageRuleErrorCodes.Forbidden);
            return;
        }

        if (string.IsNullOrWhiteSpace(edit.Reason))
        {
            SetError(StageRuleErrorCodes.ReasonRequired);
            return;
        }

        if (!edit.HasCompleteKey)
        {
            SetError(StageRuleErrorCodes.RulesInputInvalid);
            StatusMessage = "اختر المادة (والمستوى والمسلك عند الحاجة) قبل الحفظ.";
            return;
        }

        if (!HasContext)
        {
            SetError(StageRuleErrorCodes.RulesUnavailable);
            return;
        }

        using IDisposable busy = BeginBusy();
        ErrorCode = null;
        try
        {
            RuleEditResult? result;
            if (historicalRules?.IsHistorical(SchoolYear) == true)
            {
                result = await historicalRules.ApplyAsync(CaptureRuleChange(edit, action), ct).ConfigureAwait(true);
            }
            else
            {
                result = await write(edit, ct).ConfigureAwait(true);
            }
            if (result is null)
            {
                return;
            }
            if (!result.Ok)
            {
                string code = result.ErrorCode ?? StageRuleErrorCodes.RulesInputInvalid;
                ErrorCode = code;
                StatusMessage = string.IsNullOrWhiteSpace(result.Message)
                    ? StageRuleErrorCodes.GetMessage(code)
                    : result.Message;
                return;
            }

            CancelEdit();
            await ReloadEditedAndDependentsAsync(edit.Kind, ct).ConfigureAwait(true);
            ErrorCode = null;
            StatusMessage = successMessage;
            MarkClean();
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind != ErrorKind.Cancelled)
            {
                StatusMessage = error.Message;
            }
        }
    }

    private RuleCorrectionChange CaptureRuleChange(RuleEditViewModel edit, RuleCorrectionAction action)
    {
        RuleCorrectionKind kind = edit.Kind switch
        {
            RuleEditKind.Coefficient => RuleCorrectionKind.Coefficient,
            RuleEditKind.ExamCount => RuleCorrectionKind.ExamCount,
            RuleEditKind.Weight => RuleCorrectionKind.Weight,
            _ => throw new InvalidOperationException("Catalog labels cannot be changed through annual rule correction."),
        };
        return new RuleCorrectionChange(kind, action == RuleCorrectionAction.Reset, SchoolYear, CycleCode,
            edit.LevelCode ?? WildcardCode, edit.StreamCode ?? WildcardCode, edit.SubjectCode ?? string.Empty,
            kind == RuleCorrectionKind.Weight ? WeightDisplay.ToBasisPoints(edit.ExamWeightPercent) : edit.Value,
            kind == RuleCorrectionKind.Weight ? WeightDisplay.ToBasisPoints(edit.ActivityWeightPercent) : 0,
            edit.Reason!.Trim(), edit.MemoRef);
    }

    private Task<RuleEditResult> WriteAsync(RuleEditViewModel edit, CancellationToken ct) => edit.Kind switch
    {
        RuleEditKind.Coefficient => referenceData.UpsertCustomCoefficientAsync(
            SchoolYear,
            new CoefficientEdit
            {
                CycleCode = CycleCode,
                LevelCode = edit.LevelCode,
                StreamCode = edit.StreamCode,
                SubjectCode = edit.SubjectCode,
                Coefficient = edit.Value,
            },
            edit.Reason,
            edit.MemoRef,
            ct),
        RuleEditKind.ExamCount => referenceData.UpsertCustomExamCountAsync(
            SchoolYear,
            new ExamCountEdit
            {
                CycleCode = CycleCode,
                LevelCode = edit.LevelCode,
                SubjectCode = edit.SubjectCode,
                ExamCount = edit.Value,
            },
            edit.Reason,
            edit.MemoRef,
            ct),
        RuleEditKind.Weight => referenceData.UpsertCustomWeightAsync(
            SchoolYear,
            new SubjectWeightEdit
            {
                CycleCode = CycleCode,
                LevelCode = edit.LevelCode,
                SubjectCode = edit.SubjectCode,
                ExamWeightBps = WeightDisplay.ToBasisPoints(edit.ExamWeightPercent),
                ActivityWeightBps = WeightDisplay.ToBasisPoints(edit.ActivityWeightPercent),
            },
            edit.Reason,
            edit.MemoRef,
            ct),
        _ => referenceData.UpdateLabelAsync(
            SchoolYear,
            edit.TableName,
            edit.CatalogCode,
            edit.LabelCycleCode,
            edit.LabelText,
            edit.Reason,
            edit.MemoRef,
            ct),
    };

    private Task<RuleEditResult> ResetToOfficialAsync(RuleEditViewModel edit, CancellationToken ct) =>
        edit.Kind switch
        {
            RuleEditKind.Coefficient => referenceData.ResetCoefficientToOfficialAsync(
                SchoolYear,
                CycleCode,
                edit.LevelCode ?? "*",
                edit.StreamCode ?? "*",
                edit.SubjectCode ?? string.Empty,
                edit.Reason,
                edit.MemoRef,
                ct),
            RuleEditKind.ExamCount => referenceData.ResetExamCountToOfficialAsync(
                SchoolYear,
                CycleCode,
                edit.LevelCode ?? "*",
                edit.SubjectCode ?? string.Empty,
                edit.Reason,
                edit.MemoRef,
                ct),
            RuleEditKind.Weight => referenceData.ResetWeightToOfficialAsync(
                SchoolYear,
                CycleCode,
                edit.LevelCode ?? "*",
                edit.SubjectCode ?? string.Empty,
                edit.Reason,
                edit.MemoRef,
                ct),
            _ => referenceData.ResetLabelAsync(
                SchoolYear,
                edit.TableName,
                edit.CatalogCode,
                edit.LabelCycleCode,
                edit.Reason,
                edit.MemoRef,
                ct),
        };

    // --------------------------------------------------------------- state

    private void OpenEdit(RuleEditViewModel edit)
    {
        ClearErrorStatus();
        if (ActiveEdit is not null)
        {
            ActiveEdit.PropertyChanged -= OnEditPropertyChanged;
        }

        if (edit.IsNew && edit.ShowStreamPicker)
        {
            RebuildRuleStreamOptions(edit.LevelCode);
            if (!string.IsNullOrWhiteSpace(edit.StreamCode)
                && !IsWildcard(edit.StreamCode)
                && !ReferenceDataCycleLevels.StreamBelongsToLevel(CycleCode, edit.LevelCode, edit.StreamCode))
            {
                edit.StreamCode = WildcardCode;
            }
        }

        MarkClean();
        ActiveEdit = edit;
        edit.PropertyChanged += OnEditPropertyChanged;
    }

    private void OnEditPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RuleEditViewModel.LevelCode)
            && ActiveEdit is { IsNew: true, ShowStreamPicker: true } edit)
        {
            RebuildRuleStreamOptions(edit.LevelCode);
            if (!string.IsNullOrWhiteSpace(edit.StreamCode)
                && !IsWildcard(edit.StreamCode)
                && !ReferenceDataCycleLevels.StreamBelongsToLevel(CycleCode, edit.LevelCode, edit.StreamCode))
            {
                edit.StreamCode = WildcardCode;
            }
        }

        MarkDirty();
    }

    private void ClearErrorStatus()
    {
        if (ErrorCode is null)
        {
            return;
        }

        ErrorCode = null;
        StatusMessage = null;
    }

    private void SetError(string code)
    {
        ErrorCode = code;
        StatusMessage = StageRuleErrorCodes.GetMessage(code);
    }

    private void ApplyCatalogs(ReferenceDataCatalogs catalogs)
    {
        ArgumentNullException.ThrowIfNull(catalogs);

        Cycles.Clear();
        foreach (ReferenceDataOption option in catalogs.Cycles)
        {
            Cycles.Add(option);
        }

        Levels.Clear();
        foreach (ReferenceDataOption option in catalogs.Levels)
        {
            if (!IsWildcard(option.Code)
                && ReferenceDataCycleLevels.BelongsToCycle(CycleCode, option.Code))
            {
                Levels.Add(option);
            }
        }

        Streams.Clear();
        foreach (ReferenceDataOption option in catalogs.Streams)
        {
            if (!IsWildcard(option.Code)
                && ReferenceDataCycleLevels.StreamBelongsToLevel(CycleCode, null, option.Code))
            {
                Streams.Add(option);
            }
        }

        Subjects.Clear();
        foreach (ReferenceDataSubjectOption subject in catalogs.Subjects)
        {
            Subjects.Add(subject);
        }

        ReferenceDataOption[] levelOptions = [new(string.Empty, AllLevelsLabel), .. Levels];
        string coefficientLevel = KeepAvailableOption(levelOptions, SelectedLevelCode);
        string examCountLevel = KeepAvailableOption(levelOptions, SelectedExamCountLevelCode);
        string weightLevel = KeepAvailableOption(levelOptions, SelectedWeightLevelCode);
        ReplaceAll(LevelFilterOptions, levelOptions);
        SetProperty(ref selectedLevelCode, coefficientLevel, nameof(SelectedLevelCode));
        SetProperty(ref selectedExamCountLevelCode, examCountLevel, nameof(SelectedExamCountLevelCode));
        SetProperty(ref selectedWeightLevelCode, weightLevel, nameof(SelectedWeightLevelCode));

        RebuildStreamFilterOptions();

        RuleLevelOptions.Clear();
        RuleLevelOptions.Add(new ReferenceDataOption(WildcardCode, EveryLevelRuleLabel));
        foreach (ReferenceDataOption option in Levels)
        {
            RuleLevelOptions.Add(option);
        }

        RebuildRuleStreamOptions(ActiveEdit?.LevelCode);

        OnPropertyChanged(nameof(HasStreams));
        OnPropertyChanged(nameof(ShowRuleStreamPicker));

        ReferenceDataOption? activeCycle = Cycles
            .FirstOrDefault(option => string.Equals(option.Code, CycleCode, StringComparison.Ordinal));
        cycleLabel = activeCycle?.Label ?? CycleCode;
        OnPropertyChanged(nameof(CycleLabel));
        OnPropertyChanged(nameof(ContextBadge));
    }

    private void RebuildStreamFilterOptions()
    {
        string? levelFilter = NullIfEmpty(SelectedLevelCode);
        ReferenceDataOption[] streamOptions =
        [
            new(string.Empty, AllStreamsLabel),
            .. Streams.Where(option => ReferenceDataCycleLevels.StreamBelongsToLevel(CycleCode, levelFilter, option.Code)),
        ];
        string stream = KeepAvailableOption(streamOptions, SelectedStreamCode);
        ReplaceAll(StreamFilterOptions, streamOptions);
        SetProperty(ref selectedStreamCode, stream, nameof(SelectedStreamCode));
    }

    private static string KeepAvailableOption(IReadOnlyList<ReferenceDataOption> options, string? code) =>
        options.FirstOrDefault(option => string.Equals(option.Code, code, StringComparison.Ordinal))?.Code
        ?? string.Empty;

    private void RebuildRuleStreamOptions(string? levelCode)
    {
        RuleStreamOptions.Clear();
        RuleStreamOptions.Add(new ReferenceDataOption(WildcardCode, EveryStreamRuleLabel));
        foreach (ReferenceDataOption option in Streams)
        {
            if (ReferenceDataCycleLevels.StreamBelongsToLevel(CycleCode, levelCode, option.Code))
            {
                RuleStreamOptions.Add(option);
            }
        }
    }

    private static bool MatchesCycleLabel(LookupLabelView view, string cycleCode) => view.TableName switch
    {
        ReferenceDataTables.Levels =>
            string.Equals(view.CycleCode, cycleCode, StringComparison.Ordinal)
            && ReferenceDataCycleLevels.BelongsToCycle(cycleCode, view.Code),
        ReferenceDataTables.Streams =>
            string.Equals(view.CycleCode, cycleCode, StringComparison.Ordinal)
            && ReferenceDataCycleLevels.StreamBelongsToLevel(cycleCode, null, view.Code),
        _ => true,
    };

    private static bool MatchesCycleChangeLog(string? entityKey, string cycleCode)
    {
        if (string.IsNullOrWhiteSpace(entityKey))
        {
            return true;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(entityKey);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("cycle_code", out JsonElement cycleElement)
                && cycleElement.ValueKind == JsonValueKind.String)
            {
                string? rowCycle = cycleElement.GetString();
                if (!string.IsNullOrWhiteSpace(rowCycle))
                {
                    return string.Equals(rowCycle.Trim(), cycleCode, StringComparison.Ordinal);
                }
            }
        }
        catch (JsonException)
        {
            // Non-JSON legacy keys stay visible instead of throwing on history load.
        }

        return true;
    }

    private void ResetCatalogs()
    {
        Cycles.Clear();
        Levels.Clear();
        Streams.Clear();
        Subjects.Clear();
        LevelFilterOptions.Clear();
        StreamFilterOptions.Clear();
        RuleLevelOptions.Clear();
        RuleStreamOptions.Clear();
        cycleLabel = string.Empty;
        OnPropertyChanged(nameof(HasStreams));
        OnPropertyChanged(nameof(ShowRuleStreamPicker));
        OnPropertyChanged(nameof(CycleLabel));
        OnPropertyChanged(nameof(ContextBadge));
    }

    private void ClearRows()
    {
        allCoefficients = [];
        Coefficients.Clear();
        allExamCounts.Clear();
        ExamCounts.Clear();
        allWeights.Clear();
        Weights.Clear();
        Labels.Clear();
        MissingRules.Clear();
        ChangeLog.Clear();
        SelectedCoefficient = null;
        SelectedExamCount = null;
        SelectedWeight = null;
        SelectedLabel = null;
        SelectedMissingRule = null;
        OnPropertyChanged(nameof(CoefficientSumDisplay));
    }

    private static bool IsWildcard(string? code) => string.Equals(code, "*", StringComparison.Ordinal);

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool MatchesFilter(string? value, string? filter) =>
        filter is null || string.Equals(value ?? string.Empty, filter, StringComparison.Ordinal);

    private static string Describe(string subject, string? level, string? stream)
    {
        string scope = string.Join(
            " / ",
            new[] { level, stream }.Where(part => !string.IsNullOrWhiteSpace(part)));
        return scope.Length == 0 ? subject : $"{subject} — {scope}";
    }

    public override void Dispose()
    {
        if (ActiveEdit is not null)
        {
            ActiveEdit.PropertyChanged -= OnEditPropertyChanged;
        }

        CancelContextLoads();
        PackagePanel?.Dispose();
        AgePolicy?.Dispose();
        base.Dispose();
    }
}
