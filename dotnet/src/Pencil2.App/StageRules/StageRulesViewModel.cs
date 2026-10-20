// Task 8: «المعطيات المرجعية» page (settings-defaults). Reads the catalogs and
// rule rows from IReferenceDataService, lets a principal/admin correct a value
// locally with a mandatory reason (custom over official), reset it back to the
// official value, correct catalog labels, inspect missing rules and read the
// change log. Writes are role-gated by IRuleEditAuthorizer; every successful
// write reloads the affected tab data and the change log. The active year and
// cycle come from their providers, never from a constructor argument.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Pencil2.App.Navigation;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Grading;
using AsyncCommand = Pencil2.App.Shell.AsyncCommand;

namespace Pencil2.App.StageRules;

public sealed class StageRulesViewModel : INotifyPropertyChanged, IDisposable, IPageActivation, IDirtyAware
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

    private readonly AsyncCommand loadCommand;
    private readonly AsyncCommand refreshCommand;
    private readonly AsyncCommand applyFilterCommand;
    private readonly AsyncCommand editCoefficientCommand;
    private readonly AsyncCommand editExamCountCommand;
    private readonly AsyncCommand editWeightCommand;
    private readonly AsyncCommand editLabelCommand;
    private readonly AsyncCommand saveCommand;
    private readonly AsyncCommand cancelCommand;
    private readonly AsyncCommand resetCommand;
    private readonly AsyncCommand addCoefficientCommand;
    private readonly AsyncCommand addExamCountCommand;
    private readonly AsyncCommand addWeightCommand;
    private readonly AsyncCommand resolveMissingCommand;

    private CancellationTokenSource? loadCts;
    private bool isBusy;
    private bool isDirty;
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
        ICycleProvider cycles)
    {
        ArgumentNullException.ThrowIfNull(referenceData);
        ArgumentNullException.ThrowIfNull(authorizer);
        ArgumentNullException.ThrowIfNull(schoolYears);
        ArgumentNullException.ThrowIfNull(cycles);
        this.referenceData = referenceData;
        this.authorizer = authorizer;
        this.schoolYears = schoolYears;
        this.cycles = cycles;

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

        loadCommand = new AsyncCommand(_ => LoadAsync(CancellationToken.None), ReportCommandFailure, _ => !IsBusy);
        refreshCommand = new AsyncCommand(_ => RefreshAsync(CancellationToken.None), ReportCommandFailure, _ => !IsBusy && HasContext);
        applyFilterCommand = new AsyncCommand(_ => ApplyFiltersAsync(CancellationToken.None), ReportCommandFailure, _ => !IsBusy && HasContext);
        editCoefficientCommand = new AsyncCommand(
            _ =>
            {
                BeginEditCoefficient(SelectedCoefficient);
                return Task.CompletedTask;
            },
            ReportCommandFailure,
            _ => CanEdit && !IsBusy && SelectedCoefficient is not null);
        editExamCountCommand = new AsyncCommand(
            _ =>
            {
                BeginEditExamCount(SelectedExamCount);
                return Task.CompletedTask;
            },
            ReportCommandFailure,
            _ => CanEdit && !IsBusy && SelectedExamCount is not null);
        editWeightCommand = new AsyncCommand(
            _ =>
            {
                BeginEditWeight(SelectedWeight);
                return Task.CompletedTask;
            },
            ReportCommandFailure,
            _ => CanEdit && !IsBusy && SelectedWeight is not null);
        editLabelCommand = new AsyncCommand(
            _ =>
            {
                BeginEditLabel(SelectedLabel);
                return Task.CompletedTask;
            },
            ReportCommandFailure,
            _ => CanEdit && !IsBusy && SelectedLabel is not null);
        saveCommand = new AsyncCommand(_ => SaveEditAsync(CancellationToken.None), ReportCommandFailure, _ => CanEdit && !IsBusy && ActiveEdit is not null);
        cancelCommand = new AsyncCommand(
            _ =>
            {
                CancelEdit();
                return Task.CompletedTask;
            },
            ReportCommandFailure,
            _ => ActiveEdit is not null);
        resetCommand = new AsyncCommand(
            _ => ResetEditAsync(CancellationToken.None),
            ReportCommandFailure,
            _ => CanEdit && !IsBusy && ActiveEdit is { CanReset: true });
        addCoefficientCommand = new AsyncCommand(
            _ =>
            {
                BeginAddCoefficient(NullIfEmpty(SelectedLevelCode), NullIfEmpty(SelectedStreamCode));
                return Task.CompletedTask;
            },
            ReportCommandFailure,
            _ => CanEdit && !IsBusy && HasContext);
        addExamCountCommand = new AsyncCommand(
            _ =>
            {
                BeginAddExamCount();
                return Task.CompletedTask;
            },
            ReportCommandFailure,
            _ => CanEdit && !IsBusy && HasContext);
        addWeightCommand = new AsyncCommand(
            _ =>
            {
                BeginAddWeight();
                return Task.CompletedTask;
            },
            ReportCommandFailure,
            _ => CanEdit && !IsBusy && HasContext);
        resolveMissingCommand = new AsyncCommand(
            _ =>
            {
                BeginResolveMissing(SelectedMissingRule);
                return Task.CompletedTask;
            },
            ReportCommandFailure,
            _ => CanEdit && !IsBusy && HasContext && SelectedMissingRule is not null);
    }

    // ------------------------------------------------------------ page state

    public string SchoolYear => schoolYear;

    public string CycleCode => cycleCode;

    public string CycleLabel => cycleLabel;

    public bool HasContext => schoolYear.Length > 0 && cycleCode.Length > 0;

    /// <summary>False until the first load attempt so the view loads the page once.</summary>
    public bool IsInitialized
    {
        get => isInitialized;
        private set => SetField(ref isInitialized, value);
    }

    public bool IsBusy
    {
        get => isBusy;
        private set
        {
            if (SetField(ref isBusy, value))
            {
                RefreshCommands();
            }
        }
    }

    /// <summary>True while an edit panel is open with unsaved input.</summary>
    public bool IsDirty
    {
        get => isDirty;
        private set => SetField(ref isDirty, value);
    }

    /// <summary>H15: the edit panel is guarded on navigation.</summary>
    public string DirtyMessageKey => "Nav.UnsavedMessage";

    public string? StatusMessage
    {
        get => statusMessage;
        private set => SetField(ref statusMessage, value);
    }

    public string? ErrorCode
    {
        get => errorCode;
        private set => SetField(ref errorCode, value);
    }

    /// <summary>The signed-in role may write reference data (admin/principal/developer).</summary>
    public bool CanEdit => authorizer.CanEditRules;

    public bool IsReadOnly => !CanEdit;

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
        set => SetField(ref selectedLevelCode, value);
    }

    public string? SelectedStreamCode
    {
        get => selectedStreamCode;
        set => SetField(ref selectedStreamCode, value);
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
        set
        {
            if (SetField(ref selectedCoefficient, value))
            {
                RefreshCommands();
            }
        }
    }

    public ExamCountRowViewModel? SelectedExamCount
    {
        get => selectedExamCount;
        set
        {
            if (SetField(ref selectedExamCount, value))
            {
                RefreshCommands();
            }
        }
    }

    public WeightRowViewModel? SelectedWeight
    {
        get => selectedWeight;
        set
        {
            if (SetField(ref selectedWeight, value))
            {
                RefreshCommands();
            }
        }
    }

    public LabelRowViewModel? SelectedLabel
    {
        get => selectedLabel;
        set
        {
            if (SetField(ref selectedLabel, value))
            {
                RefreshCommands();
            }
        }
    }

    public MissingRuleRowViewModel? SelectedMissingRule
    {
        get => selectedMissingRule;
        set
        {
            if (SetField(ref selectedMissingRule, value))
            {
                RefreshCommands();
            }
        }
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
            RaisePropertyChanged();
            RaisePropertyChanged(nameof(IsEditing));
            RaisePropertyChanged(nameof(IsValueEdit));
            RaisePropertyChanged(nameof(IsWeightEdit));
            RaisePropertyChanged(nameof(IsLabelEdit));
            RaisePropertyChanged(nameof(CanResetEdit));
            RaisePropertyChanged(nameof(IsNewRule));
            RaisePropertyChanged(nameof(ShowRuleLevelPicker));
            RaisePropertyChanged(nameof(ShowRuleStreamPicker));
            RaisePropertyChanged(nameof(ShowRuleSubjectPicker));
            RefreshCommands();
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

    public event PropertyChangedEventHandler? PropertyChanged;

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
        IsBusy = true;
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
            RaisePropertyChanged(nameof(SchoolYear));
            RaisePropertyChanged(nameof(CycleCode));
            RaisePropertyChanged(nameof(HasContext));
            RaisePropertyChanged(nameof(CanEdit));
            RaisePropertyChanged(nameof(IsReadOnly));

            CancelEdit();
            ClearRows();
            ResetCatalogs();
            if (cycleChanged)
            {
                SetField(ref selectedLevelCode, string.Empty, nameof(SelectedLevelCode));
                SetField(ref selectedStreamCode, string.Empty, nameof(SelectedStreamCode));
            }

            if (!HasContext)
            {
                StatusMessage = NoActiveContextMessage;
                IsDirty = false;
                return;
            }

            ReferenceDataCatalogs catalogs = await referenceData.GetCatalogsAsync(cycleCode, token).ConfigureAwait(true);
            ApplyCatalogs(catalogs);
            await LoadTabDataAsync(token).ConfigureAwait(true);
            IsDirty = false;
            StatusMessage =
                $"السنة الدراسية {schoolYear} — {CycleLabel} — {Coefficients.Count} معاملًا، {MissingRules.Count} قاعدة ناقصة.";
        }
        catch (OperationCanceledException)
        {
            // A newer load superseded this one.
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            IsInitialized = true;
            IsBusy = false;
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
        IsBusy = true;
        ErrorCode = null;
        try
        {
            await ReloadCoreAsync(ct).ConfigureAwait(true);
            IsDirty = false;
            StatusMessage = "تم تحديث المعطيات المرجعية.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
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

        IsBusy = true;
        ErrorCode = null;
        try
        {
            await LoadCoefficientsAsync(ct).ConfigureAwait(true);
            IsDirty = false;
            StatusMessage = $"تم تطبيق التصفية — {Coefficients.Count} معاملًا.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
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
        if (!CanEdit || row is null)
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
        IsDirty = false;
    }

    /// <summary>
    /// Saves the open edit as a local ('custom') rule row. The reason is
    /// mandatory and checked before any service call, so an empty reason
    /// surfaces REASON_REQUIRED with zero writes.
    /// </summary>
    public Task SaveEditAsync(CancellationToken ct = default) =>
        ExecuteWriteAsync(WriteAsync, "تم حفظ التصحيح المحلي وتحديث السجل.", ct);

    /// <summary>Resets the open row back to its official value.</summary>
    public Task ResetEditAsync(CancellationToken ct = default) =>
        ExecuteWriteAsync(ResetToOfficialAsync, "تمت العودة إلى القيمة الرسمية وتحديث السجل.", ct);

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

        IsBusy = true;
        ErrorCode = null;
        try
        {
            RuleEditResult result = await write(edit, ct).ConfigureAwait(true);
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
            IsDirty = false;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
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
        if (ActiveEdit is not null)
        {
            ActiveEdit.PropertyChanged -= OnEditPropertyChanged;
        }

        IsDirty = false;
        ActiveEdit = edit;
        edit.PropertyChanged += OnEditPropertyChanged;
    }

    private void OnEditPropertyChanged(object? sender, PropertyChangedEventArgs e) => IsDirty = true;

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

        RaisePropertyChanged(nameof(ShowRuleStreamPicker));

        ReferenceDataOption? activeCycle = Cycles
            .FirstOrDefault(option => string.Equals(option.Code, CycleCode, StringComparison.Ordinal));
        cycleLabel = activeCycle?.Label ?? CycleCode;
        RaisePropertyChanged(nameof(CycleLabel));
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
        RaisePropertyChanged(nameof(CycleLabel));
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

    private void RefreshCommands()
    {
        loadCommand.RaiseCanExecuteChanged();
        refreshCommand.RaiseCanExecuteChanged();
        applyFilterCommand.RaiseCanExecuteChanged();
        editCoefficientCommand.RaiseCanExecuteChanged();
        editExamCountCommand.RaiseCanExecuteChanged();
        editWeightCommand.RaiseCanExecuteChanged();
        editLabelCommand.RaiseCanExecuteChanged();
        saveCommand.RaiseCanExecuteChanged();
        cancelCommand.RaiseCanExecuteChanged();
        resetCommand.RaiseCanExecuteChanged();
        addCoefficientCommand.RaiseCanExecuteChanged();
        addExamCountCommand.RaiseCanExecuteChanged();
        addWeightCommand.RaiseCanExecuteChanged();
        resolveMissingCommand.RaiseCanExecuteChanged();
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

    private bool SetField<T>(ref T field, T next, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, next))
        {
            return false;
        }

        field = next;
        RaisePropertyChanged(propertyName);
        return true;
    }

    private void RaisePropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void Dispose()
    {
        if (ActiveEdit is not null)
        {
            ActiveEdit.PropertyChanged -= OnEditPropertyChanged;
        }

        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = null;
    }

    private void ReportCommandFailure(Exception ex)
    {
        if (ex is OperationCanceledException)
        {
            return;
        }

        Serilog.Log.Error(ex, "Stage rules command failed");
        StatusMessage = ex.Message;
    }
}
