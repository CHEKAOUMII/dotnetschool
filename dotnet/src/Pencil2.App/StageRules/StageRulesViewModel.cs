// Task 8: «المعطيات المرجعية» page (settings-defaults). Reads the catalogs and
// rule rows from IReferenceDataService, lets a principal/admin correct a value
// locally with a mandatory reason (custom over official), reset it back to the
// official value, correct catalog labels, inspect missing rules and read the
// change log. Writes are role-gated by IRuleEditAuthorizer; every successful
// write reloads the affected tab data and the change log. The active year and
// cycle come from their providers, never from a constructor argument.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;

namespace Pencil2.App.StageRules;

public sealed class StageRulesViewModel : PageViewModel, IDisposable, IPageActivation, IDirtyAware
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
    private readonly IRuleEditAuthorizer authorizer;
    private readonly ISchoolYearProvider schoolYears;
    private readonly ICycleProvider cycles;
    private readonly HistoricalRuleEditor? historicalRules;

    private readonly IAsyncRelayCommand loadCommand;
    private readonly IAsyncRelayCommand refreshCommand;
    private readonly IAsyncRelayCommand applyFilterCommand;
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

    private CancellationTokenSource? loadCts;
    private IDisposable? agePolicyBusyScope;
    private bool isInitialized;
    private string schoolYear = string.Empty;
    private string cycleCode = string.Empty;
    private string cycleLabel = string.Empty;
    private string? statusMessage;
    private string? errorCode;
    private string? selectedLevelCode = string.Empty;
    private string? selectedStreamCode = string.Empty;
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
        Pencil2.App.Settings.AgePolicySettingsViewModel? agePolicy = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(referenceData);
        ArgumentNullException.ThrowIfNull(authorizer);
        ArgumentNullException.ThrowIfNull(schoolYears);
        ArgumentNullException.ThrowIfNull(cycles);
        this.referenceData = referenceData;
        this.authorizer = authorizer;
        this.schoolYears = schoolYears;
        this.cycles = cycles;
        this.historicalRules = historicalRules;
        PackagePanel = packagePanel;
        AgePolicy = agePolicy;
        if (PackagePanel is not null)
        {
            PackagePanel.AfterPublicationAsync = RefreshAsync;
        }

        Coefficients = new ObservableCollection<CoefficientRowViewModel>();
        ExamCounts = new ObservableCollection<ExamCountRowViewModel>();
        Weights = new ObservableCollection<WeightRowViewModel>();
        Labels = new ObservableCollection<LabelRowViewModel>();
        MissingRules = new ObservableCollection<MissingRuleRowViewModel>();
        ChangeLog = new ObservableCollection<ChangeLogRowViewModel>();
        Cycles = new ObservableCollection<ReferenceDataOption>();
        Levels = new ObservableCollection<ReferenceDataOption>();
        Streams = new ObservableCollection<ReferenceDataOption>();
        Subjects = new ObservableCollection<ReferenceDataSubjectOption>();
        LevelFilterOptions = new ObservableCollection<ReferenceDataOption>();
        StreamFilterOptions = new ObservableCollection<ReferenceDataOption>();
        RuleLevelOptions = new ObservableCollection<ReferenceDataOption>();
        RuleStreamOptions = new ObservableCollection<ReferenceDataOption>();

        loadCommand = GuardedCommand(ct => LoadAsync(ct), () => !IsBusy);
        refreshCommand = GuardedCommand(ct => RefreshAsync(ct), () => !IsBusy && HasContext);
        applyFilterCommand = GuardedCommand(ct => ApplyFiltersAsync(ct), () => !IsBusy && HasContext);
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
                BeginAddExamCount();
                return Task.CompletedTask;
            },
            () => CanEdit && !IsBusy && HasContext);
        addWeightCommand = GuardedCommand(
            _ =>
            {
                BeginAddWeight();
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

        if (AgePolicy is not null)
        {
            AgePolicy.PropertyChanged += OnAgePolicyChanged;
        }
    }

    bool IDirtyAware.IsDirty => IsDirty || AgePolicy?.IsDirty == true;

    private void OnAgePolicyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PageViewModel.IsBusy))
        {
            return;
        }

        if (AgePolicy?.IsBusy == true)
        {
            agePolicyBusyScope ??= BeginBusy();
        }
        else
        {
            agePolicyBusyScope?.Dispose();
            agePolicyBusyScope = null;
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        loadCommand.NotifyCanExecuteChanged();
        refreshCommand.NotifyCanExecuteChanged();
        applyFilterCommand.NotifyCanExecuteChanged();
        editCoefficientCommand.NotifyCanExecuteChanged();
        editExamCountCommand.NotifyCanExecuteChanged();
        editWeightCommand.NotifyCanExecuteChanged();
        editLabelCommand.NotifyCanExecuteChanged();
        saveCommand.NotifyCanExecuteChanged();
        cancelCommand.NotifyCanExecuteChanged();
        resetCommand.NotifyCanExecuteChanged();
        addCoefficientCommand.NotifyCanExecuteChanged();
        addExamCountCommand.NotifyCanExecuteChanged();
        addWeightCommand.NotifyCanExecuteChanged();
        resolveMissingCommand.NotifyCanExecuteChanged();
    }

    // ------------------------------------------------------------ page state

    public string SchoolYear => schoolYear;

    public RulePackagePanelViewModel? PackagePanel { get; }
    public Pencil2.App.Settings.AgePolicySettingsViewModel? AgePolicy { get; }

    public string CycleCode => cycleCode;

    public string CycleLabel => cycleLabel;

    public bool HasContext => schoolYear.Length > 0 && cycleCode.Length > 0;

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

    /// <summary>The signed-in role may write reference data (admin/principal/developer).</summary>
    public bool CanEdit => authorizer.CanEditRules;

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
        set => SetProperty(ref selectedLevelCode, value);
    }

    public string? SelectedStreamCode
    {
        get => selectedStreamCode;
        set => SetProperty(ref selectedStreamCode, value);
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

    public ICommand ApplyFilterCommand => applyFilterCommand;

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

    // ---------------------------------------------------------------- load

    /// <summary>
    /// Reads the active year/cycle from their providers, then loads every tab.
    /// When either provider has no active value nothing is read from the
    /// reference-data service: the page shows a state message instead.
    /// </summary>
    /// <summary>Called by the shell each time the page is shown (first load only).</summary>
    public Task ActivateAsync(CancellationToken ct = default) =>
        IsInitialized || IsBusy ? Task.CompletedTask : LoadAsync(ct);

    public async Task LoadAsync(CancellationToken ct = default)
    {
        loadCts?.Cancel();
        loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        CancellationToken token = loadCts.Token;
        using IDisposable busy = BeginBusy();
        ErrorCode = null;
        try
        {
            string? year = await schoolYears.GetActiveAsync(token).ConfigureAwait(true);
            string? cycle = await cycles.GetActiveAsync(token).ConfigureAwait(true);
            string nextYear = (year ?? string.Empty).Trim();
            string nextCycle = (cycle ?? string.Empty).Trim();
            bool cycleChanged = !string.Equals(cycleCode, nextCycle, StringComparison.Ordinal);
            schoolYear = nextYear;
            cycleCode = nextCycle;
            OnPropertyChanged(nameof(SchoolYear));
            OnPropertyChanged(nameof(CycleCode));
            OnPropertyChanged(nameof(HasContext));
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(SaveActionText));
            OnPropertyChanged(nameof(IsReadOnly));

            if (PackagePanel is not null)
            {
                await PackagePanel.SetContextAsync(schoolYear, cycleCode, token).ConfigureAwait(true);
            }

            CancelEdit();
            ClearRows();
            ResetCatalogs();
            if (cycleChanged)
            {
                SetProperty(ref selectedLevelCode, string.Empty, nameof(SelectedLevelCode));
                SetProperty(ref selectedStreamCode, string.Empty, nameof(SelectedStreamCode));
            }

            if (!HasContext)
            {
                StatusMessage = NoActiveContextMessage;
                MarkClean();
                return;
            }

            if (AgePolicy is not null)
            {
                await AgePolicy.LoadAsync(cycleCode, token).ConfigureAwait(true);
            }
            ReferenceDataCatalogs catalogs = await referenceData.GetCatalogsAsync(cycleCode, token).ConfigureAwait(true);
            ApplyCatalogs(catalogs);
            await LoadTabDataAsync(token).ConfigureAwait(true);
            MarkClean();
            StatusMessage =
                $"السنة الدراسية {schoolYear} — {CycleLabel} — {Coefficients.Count} معاملًا، {MissingRules.Count} قاعدة ناقصة.";
        }
        catch (OperationCanceledException)
        {
            // A newer load superseded this one.
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind != ErrorKind.Cancelled)
            {
                StatusMessage = error.Message;
            }
        }
        finally
        {
            IsInitialized = true;
        }
    }

    /// <summary>Re-reads every tab without re-reading the providers.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (!HasContext)
        {
            StatusMessage = NoActiveContextMessage;
            return;
        }

        CancelEdit();
        using IDisposable busy = BeginBusy();
        ErrorCode = null;
        try
        {
            await ReloadCoreAsync(ct).ConfigureAwait(true);
            MarkClean();
            StatusMessage = "تم تحديث المعطيات المرجعية.";
        }
        catch (OperationCanceledException)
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

    /// <summary>Re-reads the coefficient rows with the selected level/stream filters.</summary>
    public async Task ApplyFiltersAsync(CancellationToken ct = default)
    {
        if (!HasContext)
        {
            StatusMessage = NoActiveContextMessage;
            return;
        }

        using IDisposable busy = BeginBusy();
        ErrorCode = null;
        try
        {
            await LoadCoefficientsAsync(ct).ConfigureAwait(true);
            MarkClean();
            StatusMessage = $"تم تطبيق التصفية — {Coefficients.Count} معاملًا.";
        }
        catch (OperationCanceledException)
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
            row.SubjectLabel,
            row.HasCustom)
        {
            CycleCode = row.CycleCode,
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
    public void BeginAddWeight(string? subjectCode = null)
    {
        if (!CanEdit || !HasContext)
        {
            return;
        }

        OpenEdit(new RuleEditViewModel(
            RuleEditKind.Weight, "إضافة نسبة مادة", "قاعدة محلية جديدة", canReset: false, isNew: true)
        {
            CycleCode = CycleCode,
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
                BeginAddWeight(firstSubject);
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

    // ------------------------------------------------------------- loading

    private async Task ReloadCoreAsync(CancellationToken ct)
    {
        ReferenceDataCatalogs catalogs = await referenceData.GetCatalogsAsync(CycleCode, ct).ConfigureAwait(true);
        ApplyCatalogs(catalogs);
        await LoadTabDataAsync(ct).ConfigureAwait(true);
    }

    private async Task LoadTabDataAsync(CancellationToken ct)
    {
        await LoadCoefficientsAsync(ct).ConfigureAwait(true);
        await LoadExamCountsAsync(ct).ConfigureAwait(true);
        await LoadWeightsAsync(ct).ConfigureAwait(true);
        await LoadLabelsAsync(ct).ConfigureAwait(true);
        await LoadMissingRulesAsync(ct).ConfigureAwait(true);
        await LoadChangeLogAsync(ct).ConfigureAwait(true);
    }

    private async Task LoadCoefficientsAsync(CancellationToken ct)
    {
        string? level = NullIfEmpty(SelectedLevelCode);
        string? stream = NullIfEmpty(SelectedStreamCode);
        IReadOnlyList<CoefficientRuleView> rows = await referenceData
            .GetCoefficientsAsync(SchoolYear, CycleCode, level, stream, ct)
            .ConfigureAwait(true);
        Coefficients.Clear();
        foreach (CoefficientRuleView view in rows)
        {
            if (!MatchesFilter(view.LevelCode, level) || !MatchesFilter(view.StreamCode, stream))
            {
                continue;
            }

            Coefficients.Add(new CoefficientRowViewModel(view));
        }
    }

    private async Task LoadExamCountsAsync(CancellationToken ct)
    {
        IReadOnlyList<ExamCountRuleView> rows = await referenceData
            .GetExamCountsAsync(SchoolYear, CycleCode, ct)
            .ConfigureAwait(true);
        ExamCounts.Clear();
        foreach (ExamCountRuleView view in rows)
        {
            ExamCounts.Add(new ExamCountRowViewModel(view));
        }
    }

    private async Task LoadWeightsAsync(CancellationToken ct)
    {
        IReadOnlyList<SubjectWeightRuleView> rows = await referenceData
            .GetWeightsAsync(SchoolYear, CycleCode, ct)
            .ConfigureAwait(true);
        Weights.Clear();
        foreach (SubjectWeightRuleView view in rows)
        {
            Weights.Add(new WeightRowViewModel(view));
        }
    }

    private async Task LoadLabelsAsync(CancellationToken ct)
    {
        IReadOnlyList<LookupLabelView> rows = await referenceData
            .GetLabelsAsync(CycleCode, ct)
            .ConfigureAwait(true);
        Labels.Clear();
        foreach (LookupLabelView view in rows)
        {
            Labels.Add(new LabelRowViewModel(view));
        }
    }

    private async Task LoadMissingRulesAsync(CancellationToken ct)
    {
        IReadOnlyList<MissingRuleView> rows = await referenceData
            .GetMissingRulesAsync(SchoolYear, CycleCode, ct)
            .ConfigureAwait(true);
        MissingRules.Clear();
        foreach (MissingRuleView view in rows)
        {
            MissingRules.Add(new MissingRuleRowViewModel(view));
        }
    }

    private async Task LoadChangeLogAsync(CancellationToken ct)
    {
        IReadOnlyList<RuleChangeLogView> rows = await referenceData
            .GetChangeLogAsync(HistoryLimit, ct)
            .ConfigureAwait(true);
        ChangeLog.Clear();
        foreach (RuleChangeLogView view in rows
                     .OrderByDescending(row => row.ChangedAt)
                     .ThenByDescending(row => row.Id))
        {
            ChangeLog.Add(new ChangeLogRowViewModel(view));
        }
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
            await ReloadCoreAsync(ct).ConfigureAwait(true);
            ErrorCode = null;
            StatusMessage = successMessage;
            MarkClean();
        }
        catch (OperationCanceledException)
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

        MarkClean();
        ActiveEdit = edit;
        edit.PropertyChanged += OnEditPropertyChanged;
    }

    private void OnEditPropertyChanged(object? sender, PropertyChangedEventArgs e) => MarkDirty();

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
            if (!IsWildcard(option.Code))
            {
                Levels.Add(option);
            }
        }

        Streams.Clear();
        foreach (ReferenceDataOption option in catalogs.Streams)
        {
            if (!IsWildcard(option.Code))
            {
                Streams.Add(option);
            }
        }

        Subjects.Clear();
        foreach (ReferenceDataSubjectOption subject in catalogs.Subjects)
        {
            Subjects.Add(subject);
        }

        LevelFilterOptions.Clear();
        LevelFilterOptions.Add(new ReferenceDataOption(string.Empty, AllLevelsLabel));
        foreach (ReferenceDataOption option in Levels)
        {
            LevelFilterOptions.Add(option);
        }

        StreamFilterOptions.Clear();
        StreamFilterOptions.Add(new ReferenceDataOption(string.Empty, AllStreamsLabel));
        foreach (ReferenceDataOption option in Streams)
        {
            StreamFilterOptions.Add(option);
        }

        RuleLevelOptions.Clear();
        RuleLevelOptions.Add(new ReferenceDataOption(WildcardCode, EveryLevelRuleLabel));
        foreach (ReferenceDataOption option in Levels)
        {
            RuleLevelOptions.Add(option);
        }

        RuleStreamOptions.Clear();
        RuleStreamOptions.Add(new ReferenceDataOption(WildcardCode, EveryStreamRuleLabel));
        foreach (ReferenceDataOption option in Streams)
        {
            RuleStreamOptions.Add(option);
        }

        OnPropertyChanged(nameof(ShowRuleStreamPicker));

        ReferenceDataOption? activeCycle = Cycles
            .FirstOrDefault(option => string.Equals(option.Code, CycleCode, StringComparison.Ordinal));
        cycleLabel = activeCycle?.Label ?? CycleCode;
        OnPropertyChanged(nameof(CycleLabel));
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
        OnPropertyChanged(nameof(CycleLabel));
    }

    private void ClearRows()
    {
        Coefficients.Clear();
        ExamCounts.Clear();
        Weights.Clear();
        Labels.Clear();
        MissingRules.Clear();
        ChangeLog.Clear();
        SelectedCoefficient = null;
        SelectedExamCount = null;
        SelectedWeight = null;
        SelectedLabel = null;
        SelectedMissingRule = null;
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

        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = null;
        PackagePanel?.Dispose();
        if (AgePolicy is not null)
        {
            AgePolicy.PropertyChanged -= OnAgePolicyChanged;
            AgePolicy.Dispose();
        }
        agePolicyBusyScope?.Dispose();
        agePolicyBusyScope = null;
        base.Dispose();
    }
}
