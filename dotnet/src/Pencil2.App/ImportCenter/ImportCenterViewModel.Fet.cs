using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Serilog;

namespace Pencil2.App.ImportCenter;

public sealed partial class ImportCenterViewModel
{
    private IAsyncRelayCommand _saveMappingsCommand = null!;
    private IAsyncRelayCommand _saveSectionMappingsCommand = null!;
    private IAsyncRelayCommand _saveSubjectMappingsCommand = null!;
    private IAsyncRelayCommand _loadFetMappingsCommand = null!;
    private IRelayCommand _reviewMappingsCommand = null!;
    private IRelayCommand _skipMappingsCommand = null!;
    private IRelayCommand _goToStep1Command = null!;
    private IRelayCommand _goToStep2Command = null!;
    private IRelayCommand _goToStep3Command = null!;
    private bool _isMappingPanelVisible;
    private bool _isFetTimetableLoaded;
    private int _mappingStep = 1;
    private bool _showMatchedSubjects;
    private bool _replacingFetMappings;
    private bool _fetMappingsNeedRefresh;
    private FetTeacherReview? _teacherReview;
    private FetSectionReview? _sectionReview;
    private int _fetMappingsRevision;
    private FetMappingReadData? _pendingFetReadData;
    private FetMappingSnapshot? _pendingFetMappings;
    private FetPendingSummary? _fetPendingSummary;
    private bool _areFetMappingsLoaded;

    public ObservableCollection<FetSubjectMappingItem> FetSubjectMappings { get; } = new();
    public ObservableCollection<FetSubjectMappingItem> UnmatchedSubjectMappings { get; } = new();
    public ObservableCollection<FetSubjectMappingItem> MatchedSubjectMappings { get; } = new();
    public ObservableCollection<FetTeacherMappingItem> FetMappings { get; } = new();
    public ObservableCollection<FetSectionMappingItem> FetSectionMappings { get; } = new();
    internal Task? FetMappingsLoad => _loadFetMappingsCommand.ExecutionTask;

    public ICommand SaveMappingsCommand => _saveMappingsCommand;
    public ICommand SaveSubjectMappingsCommand => _saveSubjectMappingsCommand;
    public ICommand SaveSectionMappingsCommand => _saveSectionMappingsCommand;
    public ICommand ReviewMappingsCommand => _reviewMappingsCommand;
    public ICommand SkipMappingsCommand => _skipMappingsCommand;
    public ICommand GoToStep1Command => _goToStep1Command;
    public ICommand GoToStep2Command => _goToStep2Command;
    public ICommand GoToStep3Command => _goToStep3Command;

    public int MappingStep
    {
        get => _mappingStep;
        set
        {
            if (SetProperty(ref _mappingStep, value))
            {
                OnPropertyChanged(nameof(IsStep1Active));
                OnPropertyChanged(nameof(IsStep2Active));
                OnPropertyChanged(nameof(IsStep3Active));
                OnPropertyChanged(nameof(HasUnresolvedSubjectsWarning));
            }
        }
    }

    public bool IsStep1Active => MappingStep == 1;
    public bool IsStep2Active => MappingStep == 2;
    public bool IsStep3Active => MappingStep == 3;

    public bool ShowMatchedSubjects
    {
        get => _showMatchedSubjects;
        set => SetProperty(ref _showMatchedSubjects, value);
    }

    public int UnresolvedSubjectCount => UnmatchedSubjectMappings.Count;
    public int MatchedSubjectCount => MatchedSubjectMappings.Count;
    public int UnresolvedSectionCount => FetSectionMappings.Count(item => item.SectionCode is null);

    private bool AreFetMappingsLoaded =>
        SelectedCard?.Kind == ImportKind.FetTimetable && _areFetMappingsLoaded;

    public int EffectiveUnresolvedTeacherCount =>
        AreFetMappingsLoaded
            ? FetMappings.Count
            : _fetPendingSummary?.UnresolvedTeacherCount ?? 0;

    public int EffectiveUnresolvedSubjectCount =>
        AreFetMappingsLoaded
            ? UnresolvedSubjectCount
            : _fetPendingSummary?.UnresolvedSubjectCount ?? 0;

    public int EffectiveUnresolvedSectionCount =>
        AreFetMappingsLoaded
            ? UnresolvedSectionCount
            : _fetPendingSummary?.UnresolvedSectionCount ?? 0;

    public int TotalUnresolvedCount =>
        EffectiveUnresolvedTeacherCount + EffectiveUnresolvedSubjectCount + EffectiveUnresolvedSectionCount;

    public string Step1TabText => _localizer.GetString("Import_Fet_Step1_Tab", EffectiveUnresolvedSubjectCount);
    public string Step2TabText => _localizer.GetString("Import_Fet_Step2_Tab", EffectiveUnresolvedTeacherCount);
    public string Step3TabText => _localizer.GetString("Import_Fet_Step3_Tab", EffectiveUnresolvedSectionCount);

    public string Step1TitleText => _localizer.GetString("Import_Fet_Step1_Title");
    public string Step1DescriptionText => _localizer.GetString("Import_Fet_Step1_Description");
    public string SaveSubjectMappingsText => _localizer.GetString("Import_Fet_Step1_Confirm");
    public string ShowMatchedSubjectsText => _localizer.GetString("Import_Fet_Step1_MatchedExpander", MatchedSubjectCount);
    public string Step3TitleText => _localizer.GetString("Import_Fet_Step3_Title");
    public string Step3DescriptionText => _localizer.GetString("Import_Fet_Step3_Description");
    public string SaveSectionMappingsText => IsHistoricalYear
        ? "تصحيح مطابقات الأقسام"
        : _localizer.GetString("Import_Fet_Step3_Confirm");

    public bool HasUnresolvedSubjectsWarning => MappingStep == 2 && EffectiveUnresolvedSubjectCount > 0;
    public string UnresolvedSubjectsWarningText => _localizer.GetString("Import_Fet_Step2_UnresolvedSubjectsWarning");

    public bool HasDuplicateTeacherSelection => FetMappings.Any(m => m.HasDuplicate);
    public string DuplicateTeacherWarningText => _localizer.GetString("Import_Fet_Step2_DuplicateTeacherWarning");

    public string ShowAllTeachersText => _localizer.GetString("Import_Fet_Step2_ShowAllTeachers");

    public bool IsMappingPanelVisible
    {
        get => _isMappingPanelVisible;
        private set => SetProperty(ref _isMappingPanelVisible, value);
    }

    public bool IsFetTimetableLoaded
    {
        get => _isFetTimetableLoaded;
        private set
        {
            if (SetProperty(ref _isFetTimetableLoaded, value))
            {
                OnPropertyChanged(nameof(CanClearSelectedCard));
                _clearCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsUnresolvedBannerVisible => TotalUnresolvedCount > 0;

    public string UnresolvedTeacherCountText
    {
        get
        {
            // Preserve the historical teacher-only banner verbatim.
            if (EffectiveUnresolvedSubjectCount == 0 && EffectiveUnresolvedSectionCount == 0)
            {
                return _localizer.GetString("Import_Fet_UnresolvedBanner", EffectiveUnresolvedTeacherCount);
            }

            List<string> parts = [];
            if (EffectiveUnresolvedSubjectCount > 0)
            {
                parts.Add(Step1TabText);
            }

            if (EffectiveUnresolvedTeacherCount > 0)
            {
                parts.Add(Step2TabText);
            }

            if (EffectiveUnresolvedSectionCount > 0)
            {
                parts.Add(Step3TabText);
            }

            return string.Join("  ·  ", parts);
        }
    }

    public string ReviewMappingsText => _localizer.GetString("Import_Fet_Mapping_ReviewButton");
    public string MappingTitleText => _localizer.GetString("Import_Fet_Mapping_Title");
    public string MappingDescriptionText => _localizer.GetString("Import_Fet_Mapping_Description");
    public string MappingTeacherHeaderText => _localizer.GetString("Import_Fet_Mapping_Source");
    public string MappingStatusHeaderText => _localizer.GetString("Import_Fet_Mapping_Status");
    public string MappingChoiceHeaderText => _localizer.GetString("Import_Fet_Mapping_Target");
    public string MappingChoicePlaceholderText => _localizer.GetString("Import_Fet_Mapping_SelectTarget");
    public string Step1ContextHeaderText => _localizer.GetString("Import_Fet_Step1_ContextHeader");
    public string Step2SubjectHeaderText => _localizer.GetString("Import_Fet_Step2_SubjectHeader");
    public string SaveMappingsText => IsHistoricalYear
        ? "تصحيح مطابقات الأساتذة"
        : _localizer.GetString("Import_Fet_Mapping_Confirm");
    public string SkipMappingsText => _localizer.GetString("Import_Fet_Mapping_Skip");

    public bool IsHistoricalYear
    {
        get
        {
            try
            {
                string year = Context.SchoolYear;
                if (string.IsNullOrWhiteSpace(year))
                {
                    return false;
                }

                string validated = Pencil2.Domain.Calendar.SchoolYearCalendar.ValidateSchoolYear(year);
                string currentYear = Pencil2.Domain.Calendar.SchoolYearCalendar.FromTimeProvider(_clock ?? TimeProvider.System);
                return string.CompareOrdinal(validated, currentYear) < 0;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }

    public bool IsFutureYear
    {
        get
        {
            try
            {
                string year = Context.SchoolYear;
                if (string.IsNullOrWhiteSpace(year))
                {
                    return false;
                }

                string validated = Pencil2.Domain.Calendar.SchoolYearCalendar.ValidateSchoolYear(year);
                string currentYear = Pencil2.Domain.Calendar.SchoolYearCalendar.FromTimeProvider(_clock ?? TimeProvider.System);
                return string.CompareOrdinal(validated, currentYear) > 0;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }

    public bool CanCorrectMappings
    {
        get
        {
            if (!IsHistoricalYear || _messages is null || _corrections is null)
            {
                return false;
            }

            try
            {
                ActorContext actor = _actorProvider.Current;
                return AccessPolicy.IsAllowed(actor, Capability.YearReopen)
                    && AccessPolicy.IsAllowed(actor, Capability.ImportWrite);
            }
            catch (Exception ex) when (ex is AuthorizationException or ArgumentException)
            {
                return false;
            }
        }
    }

    public FetTimetableSummary? FetSummary => Review?.FetSummary;

    public bool HasFetSummary =>
        SelectedCard?.Kind == ImportKind.FetTimetable && FetSummary is not null;

    public string FetSummaryTeachersText => FetSummary is { } summary
        ? _localizer.GetString(
            "Import_Fet_Summary_Teachers",
            summary.TotalTeachers,
            summary.MatchedByCin,
            summary.MatchedByName,
            summary.Ambiguous,
            summary.Unmatched,
            summary.Placeholders)
        : string.Empty;

    public string FetSummarySlotsText => FetSummary is { } summary
        ? _localizer.GetString(
            "Import_Fet_Summary_Slots",
            summary.KeptSlots,
            summary.SkippedOtherCycleSlots)
        : string.Empty;

    public string FetSummarySubjectsText => FetSummary is { } summary
        ? _localizer.GetString(
            "Import_Fet_Summary_Subjects",
            summary.Subjects.Count,
            string.Join("، ", summary.Subjects))
        : string.Empty;

    public string FetSummaryClassesText => FetSummary is { } summary
        ? _localizer.GetString(
            "Import_Fet_Summary_Classes",
            summary.Classes.Count,
            string.Join("، ", summary.Classes))
        : string.Empty;

    private void InitializeFetMappingCommands()
    {
        _loadFetMappingsCommand = GuardedCommand(LoadFetMappingsOnDemandAsync);
        _saveSubjectMappingsCommand = GuardedCommand(
            ct => SaveFetSubjectMappingsAsync(ct),
            () => !IsBusy
                && _fetSubjectMappingService is not null
                && FetSubjectMappings.Any(m => m.HasChanges && !string.IsNullOrWhiteSpace(m.SelectedSubjectCode)));

        _saveMappingsCommand = GuardedCommand(
            ct => SaveFetMappingsAsync(ct),
            () => !IsBusy
                && !IsFutureYear
                && _fetTeacherMappingService is not null
                && _teacherReview is not null
                && FetMappings.Any(mapping => mapping.SelectedTeacherId is > 0)
                && !HasDuplicateTeacherSelection
                && (!IsHistoricalYear || CanCorrectMappings));

        _saveSectionMappingsCommand = GuardedCommand(
            ct => SaveFetSectionMappingsAsync(ct),
            () => !IsBusy
                && !IsFutureYear
                && _fetSectionMappingService is not null
                && _sectionReview is not null
                && FetSectionMappings.Any(mapping => mapping.HasChanges)
                && (!IsHistoricalYear || CanCorrectMappings));

        _goToStep1Command = GuardedSyncCommand(
            () => MappingStep = 1,
            () => !IsBusy && MappingStep != 1);

        _goToStep2Command = GuardedSyncCommand(
            () => MappingStep = 2,
            () => !IsBusy && MappingStep != 2);

        _goToStep3Command = GuardedSyncCommand(
            () => MappingStep = 3,
            () => !IsBusy && MappingStep != 3);

        _reviewMappingsCommand = GuardedSyncCommand(
            ExecuteReviewMappings,
            () => !IsBusy && !IsPilotMode && TotalUnresolvedCount > 0);

        _skipMappingsCommand = GuardedSyncCommand(
            () => IsMappingPanelVisible = false,
            () => !IsBusy && IsMappingPanelVisible);

        FetMappings.CollectionChanged += OnFetMappingsChanged;
        FetSubjectMappings.CollectionChanged += OnFetSubjectMappingsChanged;
        FetSectionMappings.CollectionChanged += OnFetSectionMappingsChanged;
        PropertyChanged += OnFetSummarySourceChanged;
    }

    private void ExecuteReviewMappings()
    {
        if (IsPilotMode)
        {
            FailUnsupportedPilotOperation("محرر مطابقات استعمال الزمن (FET) غير مدعوم حالياً في الوضع التجريبي للخادم المركزي.");
            return;
        }

        ImportTypeCardViewModel? fetCard = Cards.FirstOrDefault(card => card.Kind == ImportKind.FetTimetable);
        if (fetCard is null)
        {
            return;
        }

        if (SelectedCard != fetCard)
        {
            SelectedCard = fetCard;
        }
        else if (_fetMappingsNeedRefresh)
        {
            if (_loadFetMappingsCommand.CanExecute(null))
            {
                _loadFetMappingsCommand.Execute(null);
            }
        }
        else
        {
            if ((MappingStep == 1 && EffectiveUnresolvedSubjectCount == 0)
                || (MappingStep == 2 && EffectiveUnresolvedTeacherCount == 0)
                || (MappingStep == 3 && EffectiveUnresolvedSectionCount == 0))
            {
                MappingStep = EffectiveUnresolvedSubjectCount > 0
                    ? 1
                    : (EffectiveUnresolvedTeacherCount > 0 ? 2 : (EffectiveUnresolvedSectionCount > 0 ? 3 : 1));
            }

            IsMappingPanelVisible = true;
        }
    }

    private void NotifyBannerAndCounts()
    {
        OnPropertyChanged(nameof(EffectiveUnresolvedTeacherCount));
        OnPropertyChanged(nameof(EffectiveUnresolvedSubjectCount));
        OnPropertyChanged(nameof(EffectiveUnresolvedSectionCount));
        OnPropertyChanged(nameof(TotalUnresolvedCount));
        OnPropertyChanged(nameof(IsUnresolvedBannerVisible));
        OnPropertyChanged(nameof(UnresolvedTeacherCountText));
        OnPropertyChanged(nameof(Step1TabText));
        OnPropertyChanged(nameof(Step2TabText));
        OnPropertyChanged(nameof(Step3TabText));
        OnPropertyChanged(nameof(HasUnresolvedSubjectsWarning));
        _reviewMappingsCommand?.NotifyCanExecuteChanged();
    }

    private void OnFetSummarySourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Context))
        {
            _fetMappingsRevision++;
            _pendingFetReadData = null;
            _pendingFetMappings = null;
            _fetPendingSummary = null;
            _fetMappingsNeedRefresh = true;
            ClearFetMappings();
            IsMappingPanelVisible = false;
            NotifyBannerAndCounts();
            return;
        }

        if (e.PropertyName is not (nameof(Review) or nameof(SelectedCard)))
        {
            return;
        }

        OnPropertyChanged(nameof(FetSummary));
        OnPropertyChanged(nameof(HasFetSummary));
        OnPropertyChanged(nameof(FetSummaryTeachersText));
        OnPropertyChanged(nameof(FetSummarySlotsText));
        OnPropertyChanged(nameof(FetSummarySubjectsText));
        OnPropertyChanged(nameof(FetSummaryClassesText));

        if (e.PropertyName == nameof(SelectedCard))
        {
            if (SelectedCard?.Kind == ImportKind.FetTimetable && !IsPilotMode)
            {
                if (_fetMappingsNeedRefresh)
                {
                    _loadFetMappingsCommand.Execute(null);
                }
                else
                {
                    ApplyPendingFetMappings();
                    UpdateMappingPanelVisibility(TotalUnresolvedCount, openWhenUnresolved: true);
                }
            }
            else
            {
                IsMappingPanelVisible = false;
            }

            NotifyBannerAndCounts();
            NotifyFetMappingCommands();
        }
    }

    private void NotifyFetMappingCommands()
    {
        _saveMappingsCommand?.NotifyCanExecuteChanged();
        _saveSubjectMappingsCommand?.NotifyCanExecuteChanged();
        _saveSectionMappingsCommand?.NotifyCanExecuteChanged();
        _reviewMappingsCommand?.NotifyCanExecuteChanged();
        _skipMappingsCommand?.NotifyCanExecuteChanged();
        _goToStep1Command?.NotifyCanExecuteChanged();
        _goToStep2Command?.NotifyCanExecuteChanged();
        _goToStep3Command?.NotifyCanExecuteChanged();
    }

    private void OnFetMappingsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_replacingFetMappings)
        {
            return;
        }

        if (e.OldItems is not null)
        {
            foreach (FetTeacherMappingItem item in e.OldItems)
            {
                item.PropertyChanged -= OnTeacherMappingItemPropertyChanged;
            }
        }

        if (e.NewItems is not null)
        {
            foreach (FetTeacherMappingItem item in e.NewItems)
            {
                item.PropertyChanged += OnTeacherMappingItemPropertyChanged;
            }
        }

        ReevaluateTeacherDuplicates();
        OnPropertyChanged(nameof(Step2TabText));
        OnPropertyChanged(nameof(IsUnresolvedBannerVisible));
        OnPropertyChanged(nameof(UnresolvedTeacherCountText));
        NotifyFetMappingCommands();
    }

    private void OnFetSectionMappingsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_replacingFetMappings)
        {
            return;
        }

        if (e.OldItems is not null)
        {
            foreach (FetSectionMappingItem item in e.OldItems)
            {
                item.PropertyChanged -= OnSectionMappingItemPropertyChanged;
            }
        }

        if (e.NewItems is not null)
        {
            foreach (FetSectionMappingItem item in e.NewItems)
            {
                item.PropertyChanged += OnSectionMappingItemPropertyChanged;
            }
        }

        OnPropertyChanged(nameof(Step3TabText));
        OnPropertyChanged(nameof(UnresolvedSectionCount));
        OnPropertyChanged(nameof(IsUnresolvedBannerVisible));
        OnPropertyChanged(nameof(UnresolvedTeacherCountText));
        NotifyFetMappingCommands();
    }

    private void OnFetSubjectMappingsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_replacingFetMappings)
        {
            return;
        }

        if (e.OldItems is not null)
        {
            foreach (FetSubjectMappingItem item in e.OldItems)
            {
                item.PropertyChanged -= OnSubjectMappingItemPropertyChanged;
            }
        }

        if (e.NewItems is not null)
        {
            foreach (FetSubjectMappingItem item in e.NewItems)
            {
                item.PropertyChanged += OnSubjectMappingItemPropertyChanged;
            }
        }

        OnPropertyChanged(nameof(UnresolvedSubjectCount));
        OnPropertyChanged(nameof(MatchedSubjectCount));
        OnPropertyChanged(nameof(Step1TabText));
        OnPropertyChanged(nameof(ShowMatchedSubjectsText));
        OnPropertyChanged(nameof(HasUnresolvedSubjectsWarning));
        OnPropertyChanged(nameof(IsUnresolvedBannerVisible));
        OnPropertyChanged(nameof(UnresolvedTeacherCountText));
        NotifyFetMappingCommands();
    }

    private void OnTeacherMappingItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FetTeacherMappingItem.SelectedTeacherId))
        {
            ReevaluateTeacherDuplicates();
            NotifyFetMappingCommands();
        }
    }

    private void ReevaluateTeacherDuplicates()
    {
        var counts = FetMappings
            .Where(m => m.SelectedTeacherId is > 0)
            .GroupBy(m => m.SelectedTeacherId!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        foreach (FetTeacherMappingItem item in FetMappings)
        {
            item.HasDuplicate = item.SelectedTeacherId is > 0
                && counts.GetValueOrDefault(item.SelectedTeacherId.Value) > 1;
        }

        OnPropertyChanged(nameof(HasDuplicateTeacherSelection));
    }

    private void OnSubjectMappingItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FetSubjectMappingItem.SelectedSubjectCode))
        {
            _saveSubjectMappingsCommand?.NotifyCanExecuteChanged();
        }
    }

    private void OnSectionMappingItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FetSectionMappingItem.SelectedSectionCode))
        {
            _saveSectionMappingsCommand?.NotifyCanExecuteChanged();
        }
    }

    private async Task RefreshTeacherAndTimetableCardsAsync(CancellationToken ct)
    {
        ImportContext context = Context;
        FetCardSnapshot snapshot = await Task.Run(() => ReadFetCardsAsync(context, ct), ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        if (context.SchoolYear != Context.SchoolYear || context.CycleCode != Context.CycleCode
            || context.ActorUserId != Context.ActorUserId)
        {
            return;
        }

        ApplyFetCards(snapshot);
        _pendingFetReadData = snapshot.MappingData;
        _fetPendingSummary = snapshot.Summary;
        _fetMappingsNeedRefresh = true;
        if (SelectedCard?.Kind == ImportKind.FetTimetable)
        {
            await RefreshFetMappingsAsync(openWhenUnresolved: false, ct, snapshot.MappingData).ConfigureAwait(true);
        }
        else
        {
            _fetMappingsRevision++;
            _pendingFetMappings = null;
            ClearFetMappings();
            IsMappingPanelVisible = false;
        }

        NotifyBannerAndCounts();
    }

    private async Task<FetCardSnapshot> ReadFetCardsAsync(ImportContext context, CancellationToken ct)
    {
        int? ministryTeachers = null;
        IReadOnlyList<Teacher>? teachers = null;
        if (_teacherImportStore is not null)
        {
            teachers = await _teacherImportStore
                .ListByYearAsync(context.SchoolYear, ct)
                .ConfigureAwait(false);
            ministryTeachers = teachers.Count(teacher =>
                string.Equals(teacher.Source, "agent_xml", StringComparison.Ordinal));
        }

        TimetableDataRow? timetable = _timetableDataStore is null
            ? null
            : await _timetableDataStore.GetAsync(context.SchoolYear, context.CycleCode, ct).ConfigureAwait(false);
        FetPendingSummary? summary = timetable is null ? null : ReadFetSummary(timetable.DataJson);
        FetMappingReadData? mappingData = teachers is not null && _timetableDataStore is not null
            ? new FetMappingReadData(context.SchoolYear, context.CycleCode, timetable, teachers)
            : null;
        return new FetCardSnapshot(ministryTeachers, _timetableDataStore is not null, summary, mappingData);
    }

    private void ApplyFetCards(FetCardSnapshot snapshot)
    {
        ImportTypeCardViewModel? teachersCard = Cards.FirstOrDefault(card => card.Kind == ImportKind.PprTeachers);
        if (teachersCard is not null && snapshot.MinistryTeachers is int ministryTeachers)
        {
            teachersCard.RecordCount = ministryTeachers;
            teachersCard.Status = ministryTeachers > 0 ? ImportCardStatus.Imported : ImportCardStatus.NotImported;
            teachersCard.RecordCountLabel = _localizer.GetString("Import_Card_Teachers_CountUnit");
        }

        ImportTypeCardViewModel? fetCard = Cards.FirstOrDefault(card => card.Kind == ImportKind.FetTimetable);
        if (fetCard is not null && snapshot.HasTimetableStore)
        {
            IsFetTimetableLoaded = snapshot.Summary is not null;
            if (snapshot.Summary is not { } summary)
            {
                SetFetCardNotLoaded(fetCard);
            }
            else
            {
                SetFetCardLoaded(fetCard, summary);
            }
        }
    }

    private sealed record FetCardSnapshot(
        int? MinistryTeachers, bool HasTimetableStore, FetPendingSummary? Summary,
        FetMappingReadData? MappingData);

    private sealed record FetPendingSummary(
        int TeacherCount,
        int UnresolvedTeacherCount,
        int UnresolvedSubjectCount,
        int UnresolvedSectionCount);

    private void SetFetCardNotLoaded(ImportTypeCardViewModel card)
    {
        card.RecordCount = 0;
        card.RecordCountLabel = _localizer.GetString("Import_Card_Fet_NotLoaded");
        card.DisplayText = _localizer.GetString("Import_Card_Fet_NotLoaded");
        card.Status = ImportCardStatus.NotImported;
    }

    private void SetFetCardLoaded(ImportTypeCardViewModel card, FetPendingSummary summary)
    {
        card.RecordCount = summary.TeacherCount;
        card.RecordCountLabel = _localizer.GetString("Import_Card_Fet_CountUnit", summary.UnresolvedTeacherCount);
        card.DisplayText = null;
        card.Status = ImportCardStatus.Imported;
    }

    private async Task RefreshFetMappingsAsync(
        bool openWhenUnresolved, CancellationToken ct, FetMappingReadData? snapshot = null, bool acquireGate = false)
    {
        if (IsPilotMode)
        {
            _fetMappingsNeedRefresh = false;
            ClearFetMappings();
            IsMappingPanelVisible = false;
            NotifyBannerAndCounts();
            return;
        }
        int revision = ++_fetMappingsRevision;
        FetMappingSnapshot result;
        try
        {
            result = await Task.Run(
                () => acquireGate && _databaseLifecycle is not null
                    ? _databaseLifecycle.RunSharedAsync(token => ReadFetMappingsAsync(snapshot, token), ct)
                    : ReadFetMappingsAsync(snapshot, ct),
                ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException
            && !ct.IsCancellationRequested && revision != _fetMappingsRevision)
        {
            Log.Warning(ex, "Failed to load superseded FET mappings");
            return;
        }
        ct.ThrowIfCancellationRequested();
        if (revision != _fetMappingsRevision)
        {
            return;
        }

        _fetMappingsNeedRefresh = false;
        _pendingFetReadData = null;
        _pendingFetMappings = result;
        ClearFetMappings();
        if (SelectedCard?.Kind == ImportKind.FetTimetable)
        {
            ApplyPendingFetMappings();
            UpdateMappingPanelVisibility(TotalUnresolvedCount, openWhenUnresolved);
        }
        else
        {
            IsMappingPanelVisible = false;
        }

        NotifyBannerAndCounts();
    }

    private async Task LoadFetMappingsOnDemandAsync(CancellationToken ct)
    {
        if (IsPilotMode)
        {
            IsMappingPanelVisible = false;
            return;
        }
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        try
        {
            await RefreshFetMappingsAsync(
                openWhenUnresolved: true, linked.Token, _pendingFetReadData, acquireGate: true).ConfigureAwait(true);
        }
        catch (Exception ex) when (linked.IsCancellationRequested && ex is not OperationCanceledException)
        {
            throw new OperationCanceledException("The FET mapping load was cancelled.", ex, linked.Token);
        }
    }

    private async Task<FetMappingSnapshot> ReadFetMappingsAsync(FetMappingReadData? snapshot, CancellationToken ct)
    {
        FetSubjectMappingReport? subjectReport = null;
        if (_fetSubjectMappingService is not null)
        {
            subjectReport = await (snapshot is null
                ? _fetSubjectMappingService.GetAllAsync(ct)
                : _fetSubjectMappingService.GetAllAsync(snapshot, ct)).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
        }

        FetTeacherMappingReport? teacherReport = null;
        if (_fetTeacherMappingService is not null)
        {
            teacherReport = await _fetTeacherMappingService.GetReviewAsync(snapshot, ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
        }

        FetSectionMappingReport? sectionReport = null;
        if (_fetSectionMappingService is not null)
        {
            sectionReport = await _fetSectionMappingService.GetAllAsync(ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
        }

        return new FetMappingSnapshot(subjectReport, teacherReport, sectionReport);
    }

    private void ApplyPendingFetMappings()
    {
        if (_pendingFetMappings is not { } snapshot)
        {
            return;
        }

        _pendingFetMappings = null;
        _replacingFetMappings = true;
        try
        {
            if (snapshot.Subjects is { } report)
            {
                foreach (FetSubjectItem subject in report.Items)
                {
                    var mappingItem = new FetSubjectMappingItem(
                        subject, report.InstitutionSubjects, report.OtherSubjects, _localizer);
                    (mappingItem.IsMatchedInitially ? MatchedSubjectMappings : UnmatchedSubjectMappings).Add(mappingItem);
                    FetSubjectMappings.Add(mappingItem);
                    mappingItem.PropertyChanged += OnSubjectMappingItemPropertyChanged;
                }
            }

            _teacherReview = snapshot.Teachers?.Review;
            foreach (FetUnresolvedTeacher mapping in snapshot.Teachers?.Items ?? [])
            {
                var mappingItem = new FetTeacherMappingItem(mapping, _localizer);
                mappingItem.PropertyChanged += OnTeacherMappingItemPropertyChanged;
                FetMappings.Add(mappingItem);
            }

            if (snapshot.Sections is { } sectionReport)
            {
                _sectionReview = sectionReport.Review;
                foreach (FetSectionItem section in sectionReport.Items)
                {
                    var sectionItem = new FetSectionMappingItem(section, sectionReport.CanonicalSections, _localizer);
                    sectionItem.PropertyChanged += OnSectionMappingItemPropertyChanged;
                    FetSectionMappings.Add(sectionItem);
                }
            }
        }
        finally
        {
            _replacingFetMappings = false;
        }

        _areFetMappingsLoaded = true;
        OnFetSubjectMappingsChanged(null, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        OnFetMappingsChanged(null, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        OnFetSectionMappingsChanged(null, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        MappingStep = UnmatchedSubjectMappings.Count > 0
            ? 1
            : (FetMappings.Count > 0 ? 2 : (UnresolvedSectionCount > 0 ? 3 : 1));
        NotifyBannerAndCounts();
    }

    internal void SetTeacherReviewForTesting(FetTeacherReview review)
    {
        _teacherReview = review;
        NotifyFetMappingCommands();
    }

    internal void SetSectionReviewForTesting(FetSectionReview review)
    {
        _sectionReview = review;
        NotifyFetMappingCommands();
    }

    private void ClearFetMappings()
    {
        _areFetMappingsLoaded = false;
        _teacherReview = null;
        _sectionReview = null;
        foreach (FetSubjectMappingItem mapping in FetSubjectMappings)
        {
            mapping.PropertyChanged -= OnSubjectMappingItemPropertyChanged;
        }

        foreach (FetTeacherMappingItem mapping in FetMappings)
        {
            mapping.PropertyChanged -= OnTeacherMappingItemPropertyChanged;
        }

        foreach (FetSectionMappingItem mapping in FetSectionMappings)
        {
            mapping.PropertyChanged -= OnSectionMappingItemPropertyChanged;
        }

        _replacingFetMappings = true;
        try
        {
            FetSubjectMappings.Clear();
            UnmatchedSubjectMappings.Clear();
            MatchedSubjectMappings.Clear();
            FetMappings.Clear();
            FetSectionMappings.Clear();
        }
        finally
        {
            _replacingFetMappings = false;
        }

        OnFetSubjectMappingsChanged(null, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        OnFetMappingsChanged(null, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        OnFetSectionMappingsChanged(null, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    private sealed record FetMappingSnapshot(
        FetSubjectMappingReport? Subjects,
        FetTeacherMappingReport? Teachers,
        FetSectionMappingReport? Sections);

    private void UpdateMappingPanelVisibility(int unresolvedCount, bool openWhenUnresolved)
    {
        if (unresolvedCount == 0)
        {
            IsMappingPanelVisible = false;
        }
        else if (openWhenUnresolved)
        {
            IsMappingPanelVisible = true;
        }
    }

    private async Task SaveFetSubjectMappingsAsync(CancellationToken ct)
    {
        if (IsPilotMode)
        {
            FailUnsupportedPilotOperation("حفظ مطابقات المواد (FET) غير مدعوم حالياً في الوضع التجريبي للخادم المركزي.");
            return;
        }

        FetSubjectMappingService? service = _fetSubjectMappingService;
        if (service is null)
        {
            return;
        }

        var mappings = FetSubjectMappings
            .Where(m => m.HasChanges && !string.IsNullOrWhiteSpace(m.SelectedSubjectCode))
            .Select(m => (m.SourceName, m.SelectedSubjectCode!))
            .ToList();

        if (mappings.Count == 0)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            await service.SaveAsync(mappings, ct).ConfigureAwait(true);
            _prompts.Toast(_localizer.GetString("Import_Fet_Step1_Saved"));
            await RefreshTeacherAndTimetableCardsAsync(ct).ConfigureAwait(true);
            MappingStep = 2;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ShowMappingSaveError(ex);
        }
    }

    private async Task SaveFetMappingsAsync(CancellationToken ct)
    {
        if (IsPilotMode)
        {
            FailUnsupportedPilotOperation("حفظ مطابقات الأساتذة (FET) غير مدعوم حالياً في الوضع التجريبي للخادم المركزي.");
            return;
        }

        FetTeacherMappingService? service = _fetTeacherMappingService;
        if (service is null || _teacherReview is not { } review)
        {
            return;
        }

        List<(string Key, int TeacherId)> mappings = GetSelectedTeacherMappings();
        if (mappings.Count == 0)
        {
            return;
        }

        if (IsFutureYear)
        {
            throw new InvalidOperationException("Writing to future school years is denied.");
        }

        if (IsHistoricalYear)
        {
            await CorrectFetTeacherMappingsAsync(service, mappings, review, ct).ConfigureAwait(true);
            return;
        }

        using IDisposable busy = BeginBusy();
        await SaveMappingsWithErrorHandlingAsync(service, mappings, review, ct).ConfigureAwait(true);
    }

    private async Task CorrectFetTeacherMappingsAsync(
        FetTeacherMappingService service,
        IReadOnlyList<(string Key, int TeacherId)> mappings,
        FetTeacherReview review,
        CancellationToken ct)
    {
        if (!CanCorrectMappings || _corrections is null || _messages is null)
        {
            throw new InvalidOperationException("Historical mapping correction is not available for this destination.");
        }

        FetTeacherCorrectionRequest request;
        using (BeginBusy())
        {
            try
            {
                request = await service.CaptureCorrectionAsync(mappings, review, ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (FetTeacherMappingConflictException conflict)
            {
                ShowMappingConflict(conflict);
                return;
            }
            catch (Exception ex)
            {
                ShowMappingSaveError(ex);
                return;
            }
        }

        CorrectionOperation operation = FetMappingCorrection.ForTeacher(request, review.CycleCode);
        using PendingCorrection pending = _corrections.Prepare(operation);

        string title = "تصحيح مطابقات الأساتذة لجدول الحصص التاريخي";
        string message = $"تصحيح مطابقات الأساتذة للسنة {review.SchoolYear} والسلك {review.CycleCode}.";
        string detail = $"تنبيه: مطابقات الأساتذة (TeacherAlias) سنوية وليست مرتبطة بسلك محدد، وبالتالي ستكون مرئية لجميع أسلاك هذه السنة الدراسية ({review.SchoolYear})، في حين يتم تحديث جدول الحصص الخاص بالسلك الحالي فقط ({review.CycleCode})، مما يؤثر على نتائج ووثائق جداول الحصص لتلك السنة.\n"
            + $"الأساتذة المحددون: {string.Join("، ", request.Mappings.Select(m => $"{m.SourceName} ← {m.TeacherName}"))}";

        ConfirmResult answer = await _messages.ConfirmAsync(new ConfirmRequest(
            title,
            message,
            ConfirmType.Warning,
            Detail: detail,
            ConfirmText: "تأكيد التصحيح",
            RequireInput: true,
            InputPlaceholder: "سبب التصحيح مطلوب"), ct).ConfigureAwait(true);

        if (!answer.Confirmed || ct.IsCancellationRequested)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(answer.Input))
        {
            FailureMessage = "سبب التصحيح مطلوب";
            _prompts.Toast(FailureMessage, isError: true);
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            using ConfirmedCorrection confirmed = pending.Confirm(answer.Input.Trim());
            await confirmed.ExecuteAsync(token => service.CorrectHistoricalMappingsAsync(request with { Reason = answer.Input.Trim() }, review, token), ct).ConfigureAwait(true);

            IsMappingPanelVisible = false;
            await RefreshTeacherAndTimetableCardsAsync(ct).ConfigureAwait(true);
            _prompts.Toast(_localizer.GetString("Import_Fet_MappingSaved"));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FetTeacherMappingConflictException conflict)
        {
            ShowMappingConflict(conflict);
        }
        catch (Exception ex)
        {
            ShowMappingSaveError(ex);
        }
    }

    private async Task SaveFetSectionMappingsAsync(CancellationToken ct)
    {
        if (IsPilotMode)
        {
            FailUnsupportedPilotOperation("حفظ مطابقات الأقسام (FET) غير مدعوم حالياً في الوضع التجريبي للخادم المركزي.");
            return;
        }

        FetSectionMappingService? service = _fetSectionMappingService;
        if (service is null || _sectionReview is not { } review)
        {
            return;
        }

        var mappings = FetSectionMappings
            .Where(mapping => mapping.HasChanges)
            .Select(mapping => (mapping.SourceName, mapping.SelectedSectionCode!))
            .ToList();

        if (mappings.Count == 0)
        {
            return;
        }

        if (IsFutureYear)
        {
            throw new InvalidOperationException("Writing to future school years is denied.");
        }

        if (IsHistoricalYear)
        {
            await CorrectFetSectionMappingsAsync(service, mappings, review, ct).ConfigureAwait(true);
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            await service.SaveAsync(mappings, review, ct).ConfigureAwait(true);
            IsMappingPanelVisible = false;
            await RefreshTeacherAndTimetableCardsAsync(ct).ConfigureAwait(true);
            _prompts.Toast(_localizer.GetString("Import_Fet_Section_Saved"));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ShowMappingSaveError(ex);
        }
    }

    private async Task CorrectFetSectionMappingsAsync(
        FetSectionMappingService service,
        IReadOnlyList<(string SourceName, string SectionCode)> mappings,
        FetSectionReview review,
        CancellationToken ct)
    {
        if (!CanCorrectMappings || _corrections is null || _messages is null)
        {
            throw new InvalidOperationException("Historical mapping correction is not available for this destination.");
        }

        FetSectionCorrectionRequest request;
        using (BeginBusy())
        {
            try
            {
                request = await service.CaptureCorrectionAsync(mappings, review, ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                ShowMappingSaveError(ex);
                return;
            }
        }

        CorrectionOperation operation = FetMappingCorrection.ForSection(request, review.CycleCode);
        using PendingCorrection pending = _corrections.Prepare(operation);

        string title = "تصحيح مطابقات الأقسام لجدول الحصص التاريخي";
        string message = $"تصحيح مطابقات الأقسام للسنة {review.SchoolYear} والسلك {review.CycleCode}.";
        string detail = $"تنبيه: سيتم تحديث مطابقات الأقسام وتعديل أنشطة جدول الحصص التاريخي للسلك المحدد ({review.CycleCode}) للسنة {review.SchoolYear}، مما يؤثر على نتائج ووثائق جداول الحصص لتلك السنة دون تعديل السجلات القانونية للأقسام.\n"
            + $"الأقسام المحددة: {string.Join("، ", request.Mappings.Select(m => $"{m.SourceName} ← {m.SectionCode}"))}";

        ConfirmResult answer = await _messages.ConfirmAsync(new ConfirmRequest(
            title,
            message,
            ConfirmType.Warning,
            Detail: detail,
            ConfirmText: "تأكيد التصحيح",
            RequireInput: true,
            InputPlaceholder: "سبب التصحيح مطلوب"), ct).ConfigureAwait(true);

        if (!answer.Confirmed || ct.IsCancellationRequested)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(answer.Input))
        {
            FailureMessage = "سبب التصحيح مطلوب";
            _prompts.Toast(FailureMessage, isError: true);
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            using ConfirmedCorrection confirmed = pending.Confirm(answer.Input.Trim());
            await confirmed.ExecuteAsync(token => service.CorrectHistoricalMappingsAsync(request with { Reason = answer.Input.Trim() }, review, token), ct).ConfigureAwait(true);

            IsMappingPanelVisible = false;
            await RefreshTeacherAndTimetableCardsAsync(ct).ConfigureAwait(true);
            _prompts.Toast(_localizer.GetString("Import_Fet_Section_Saved"));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            ShowMappingSaveError(ex);
        }
    }

    private List<(string Key, int TeacherId)> GetSelectedTeacherMappings() =>
        FetMappings
            .Where(mapping => mapping.SelectedTeacherId is > 0)
            .Select(mapping => (mapping.Key, mapping.SelectedTeacherId!.Value))
            .ToList();

    private async Task SaveMappingsWithErrorHandlingAsync(
        FetTeacherMappingService service,
        IReadOnlyList<(string Key, int TeacherId)> mappings,
        FetTeacherReview review,
        CancellationToken ct)
    {
        try
        {
            await SaveFetMappingsCoreAsync(service, mappings, review, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FetTeacherMappingConflictException conflict)
        {
            ShowMappingConflict(conflict);
        }
        catch (Exception ex)
        {
            ShowMappingSaveError(ex);
        }
    }

    private async Task SaveFetMappingsCoreAsync(
        FetTeacherMappingService service,
        IReadOnlyList<(string Key, int TeacherId)> mappings,
        FetTeacherReview review,
        CancellationToken ct)
    {
        await service.SaveAsync(mappings, review, ct).ConfigureAwait(true);
        IsMappingPanelVisible = false;
        await RefreshTeacherAndTimetableCardsAsync(ct).ConfigureAwait(true);
        _prompts.Toast(_localizer.GetString("Import_Fet_MappingSaved"));
    }

    private void ShowMappingConflict(FetTeacherMappingConflictException conflict)
    {
        string message = _localizer.GetString(
            "Import_Fet_MappingConflict",
            conflict.SourceName,
            conflict.ExistingTeacherName);
        FailureMessage = message;
        _prompts.Toast(message, isError: true);
    }

    private void ShowMappingSaveError(Exception exception)
    {
        UserError error = DescribeError(exception);
        if (error.Kind != ErrorKind.Cancelled)
        {
            FailureMessage = error.Message;
            _prompts.Toast(error.Message, isError: true);
        }
    }

    private async Task ClearFetTimetableAsync(CancellationToken ct)
    {
        ITimetableDataStore? timetableStore = _timetableDataStore;
        IUnitOfWork? unitOfWork = _unitOfWork;
        IImportLifecycleAuditSink? auditSink = _importAuditSink;
        if (timetableStore is null || unitOfWork is null || auditSink is null)
        {
            FailureMessage = _localizer.GetString("Import_Error_IMPORT_UNAVAILABLE");
            _prompts.Toast(FailureMessage, isError: true);
            return;
        }

        bool deleted = await unitOfWork.ExecuteAsync(
            token => DeleteAndAuditFetTimetableAsync(timetableStore, auditSink, token),
            ct).ConfigureAwait(true);
        if (deleted)
        {
            _prompts.Toast(_localizer.GetString("Import_Fet_Cleared"));
        }
    }

    private async Task<bool> DeleteAndAuditFetTimetableAsync(
        ITimetableDataStore timetableStore,
        IImportLifecycleAuditSink auditSink,
        CancellationToken ct)
    {
        TimetableDataRow? existing = await timetableStore
            .GetAsync(Context.SchoolYear, Context.CycleCode, ct)
            .ConfigureAwait(false);
        if (existing is null)
        {
            return false;
        }

        await timetableStore.DeleteAsync(Context.SchoolYear, Context.CycleCode, ct).ConfigureAwait(false);
        await auditSink.RecordFetTimetableClearedAsync(
            Context.SchoolYear,
            Context.CycleCode,
            Context.ActorUserId,
            ct).ConfigureAwait(false);
        return true;
    }

    private async Task PrepareFetCycleSwitchAsync(
        ImportReviewReport? review,
        CancellationToken ct,
        Func<bool>? isCurrent = null)
    {
        string? targetCycle = FindSkippedCycle(review);
        if (targetCycle is null)
        {
            return;
        }

        string label = await GetCycleLabelAsync(targetCycle, ct).ConfigureAwait(true);
        if (isCurrent?.Invoke() == false)
        {
            return;
        }

        await PrepareSwitchBannerAsync(
            new DestinationSwitch(TargetSchoolYear: null, TargetCycleCode: targetCycle, TargetCycleLabelAr: label),
            ct,
            isCurrent).ConfigureAwait(true);
    }

    private string? FindSkippedCycle(ImportReviewReport? review) =>
        review?.FetSummary?.SkippedOtherCycleCodes
            .Select(cycle => cycle?.Trim())
            .FirstOrDefault(cycle =>
                !string.IsNullOrWhiteSpace(cycle)
                && CycleCodes.IsKnown(cycle)
                && !string.Equals(cycle, Context.CycleCode, StringComparison.OrdinalIgnoreCase));

    private async Task<string> GetCycleLabelAsync(string targetCycle, CancellationToken ct)
    {
        if (_cycleProvider is null)
        {
            return targetCycle;
        }

        IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)> cycles =
            await _cycleProvider.ListAsync(ct).ConfigureAwait(true);
        string? label = cycles.FirstOrDefault(cycle =>
            string.Equals(cycle.CycleCode, targetCycle, StringComparison.OrdinalIgnoreCase)).LabelAr;
        return string.IsNullOrWhiteSpace(label) ? targetCycle : label;
    }

    private static FetPendingSummary ReadFetSummary(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("The saved FET timetable root is not an object.");
        }

        int teacherCount = ReadRequiredArrayLength(root, "teachers");
        int unresolvedTeacherCount = ReadRequiredArrayLength(root, "unresolvedTeacherKeys");
        int unresolvedSubjectCount = ReadOptionalArrayLength(root, "unresolvedSubjectSources");
        int unresolvedSectionCount = ReadOptionalArrayLength(root, "unresolvedSectionSources");
        return new FetPendingSummary(teacherCount, unresolvedTeacherCount, unresolvedSubjectCount, unresolvedSectionCount);
    }

    private static int ReadRequiredArrayLength(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement property)
            || property.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"Saved FET field '{propertyName}' is not an array.");
        }

        return property.GetArrayLength();
    }

    private static int ReadOptionalArrayLength(JsonElement root, string propertyName)
    {
        return root.TryGetProperty(propertyName, out _)
            ? ReadRequiredArrayLength(root, propertyName)
            : 0;
    }
}

public sealed class FetSubjectMappingItem : ObservableObject
{
    private string? _selectedSubjectCode;

    public string SourceName { get; }
    public string? InitialSubjectCode { get; }
    public string MatchStatus { get; }
    public string? SuggestedCode { get; }
    public int LessonCount { get; }
    public int TeacherCount { get; }
    public IReadOnlyList<string> TeacherNames { get; }
    public string ContextText { get; }
    public string StatusText { get; }
    public bool IsMatchedInitially { get; }
    public string AutomationName { get; }
    public ICollectionView CatalogOptions { get; }

    public bool HasChanges => !string.Equals(SelectedSubjectCode, InitialSubjectCode, StringComparison.OrdinalIgnoreCase);

    public string? SelectedSubjectCode
    {
        get => _selectedSubjectCode;
        set
        {
            if (SetProperty(ref _selectedSubjectCode, value))
            {
                OnPropertyChanged(nameof(HasChanges));
            }
        }
    }

    public FetSubjectMappingItem(
        FetSubjectItem item,
        IReadOnlyList<FetSubjectCatalogOption> institutionSubjects,
        IReadOnlyList<FetSubjectCatalogOption> otherSubjects,
        ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(localizer);

        SourceName = item.SourceName;
        InitialSubjectCode = item.SubjectCode;
        MatchStatus = item.MatchStatus;
        SuggestedCode = item.SuggestedCode;
        LessonCount = item.LessonCount;
        TeacherCount = item.TeacherCount;
        TeacherNames = item.TeacherNames;
        IsMatchedInitially = item.SubjectCode is not null;

        ContextText = item.TeacherCount == 1
            ? localizer.GetString("Import_Fet_Step1_Context_SingleTeacher", item.LessonCount)
            : localizer.GetString("Import_Fet_Step1_Context", item.LessonCount, item.TeacherCount);

        StatusText = item.MatchStatus switch
        {
            "suggested" => localizer.GetString("Import_Fet_Step1_Status_Suggested"),
            "catalog" or "alias" or "manual" => localizer.GetString("Import_Fet_Status_Matched"),
            _ => localizer.GetString("Import_Fet_Status_Unmatched"),
        };

        AutomationName = localizer.GetString("Import_Fet_Mapping_AutomationName", item.SourceName);
        _selectedSubjectCode = item.SubjectCode ?? item.SuggestedCode;

        CatalogOptions = CreateCatalogOptions(institutionSubjects, otherSubjects, localizer);
    }

    private static ICollectionView CreateCatalogOptions(
        IReadOnlyList<FetSubjectCatalogOption> institutionSubjects,
        IReadOnlyList<FetSubjectCatalogOption> otherSubjects,
        ILocalizer localizer)
    {
        var list = new ObservableCollection<FetSubjectCatalogOptionItem>();
        string instGroup = localizer.GetString("Import_Fet_Step1_CatalogGroup_Institution");
        string otherGroup = localizer.GetString("Import_Fet_Step1_CatalogGroup_Other");

        foreach (FetSubjectCatalogOption opt in institutionSubjects)
        {
            list.Add(new FetSubjectCatalogOptionItem(opt.Code, opt.Label, instGroup));
        }

        foreach (FetSubjectCatalogOption opt in otherSubjects)
        {
            list.Add(new FetSubjectCatalogOptionItem(opt.Code, opt.Label, otherGroup));
        }

        ICollectionView view = CollectionViewSource.GetDefaultView(list);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FetSubjectCatalogOptionItem.GroupLabel)));
        return view;
    }
}

public sealed record FetSubjectCatalogOptionItem(string Code, string DisplayText, string GroupLabel);

public sealed class FetTeacherMappingItem : ObservableObject
{
    private string? _selectedSubjectCode;
    private bool _showAllTeachers;
    private int? _selectedTeacherId;
    private bool _hasDuplicate;

    public string Key { get; }
    public string SourceName { get; }
    public string MatchStatus { get; }
    public string ContextText { get; }
    public string SourceSubjectsText { get; }
    public string SourceClassesText { get; }
    public string SourceClassesHeading { get; }
    public bool HasSourceClasses => SourceClassesText.Length > 0;
    public string StatusText { get; }
    public string AutomationName { get; }
    public bool IsTemporaryName { get; }
    public string? TemporaryNotice { get; }
    public IReadOnlyList<FetSubjectOption> SubjectOptions { get; }
    public ObservableCollection<FetTeacherCandidateOption> AllCandidates { get; }
    public ICollectionView CandidateOptionsView { get; }

    public string? SelectedSubjectCode
    {
        get => _selectedSubjectCode;
        set
        {
            if (SetProperty(ref _selectedSubjectCode, value))
            {
                CandidateOptionsView.Refresh();
            }
        }
    }

    public bool ShowAllTeachers
    {
        get => _showAllTeachers;
        set
        {
            if (SetProperty(ref _showAllTeachers, value))
            {
                CandidateOptionsView.Refresh();
            }
        }
    }

    public int? SelectedTeacherId
    {
        get => _selectedTeacherId;
        set => SetProperty(ref _selectedTeacherId, value);
    }

    public bool HasDuplicate
    {
        get => _hasDuplicate;
        set => SetProperty(ref _hasDuplicate, value);
    }

    public FetTeacherMappingItem(FetUnresolvedTeacher mapping, ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(localizer);

        Key = mapping.Key;
        SourceName = mapping.SourceName;
        MatchStatus = mapping.MatchStatus;
        IsTemporaryName = mapping.IsTemporaryName;
        TemporaryNotice = mapping.IsTemporaryName ? localizer.GetString("Import_Fet_Step2_TemporaryNotice") : null;
        SubjectOptions = mapping.SubjectOptions ?? [];
        _selectedSubjectCode = mapping.PrimarySubjectCode;

        string subjects = string.Join(", ", mapping.Subjects);
        SourceSubjectsText = subjects.Length > 0
            ? localizer.GetString("Import_Fet_Step2_SourceSubjects", subjects)
            : string.Empty;
        SourceClassesText = string.Join(", ", mapping.Classes);
        SourceClassesHeading = localizer.GetString("Import_Fet_Step2_SourceClasses", mapping.Classes.Count);
        ContextText = localizer.GetString("Import_Fet_Mapping_Context", subjects, SourceClassesText);

        StatusText = mapping.MatchStatus switch
        {
            "ambiguous" => localizer.GetString("Import_Fet_Status_Ambiguous"),
            "placeholder" => localizer.GetString("Import_Fet_Status_Placeholder"),
            _ => localizer.GetString("Import_Fet_Status_Unmatched"),
        };

        AutomationName = localizer.GetString("Import_Fet_Mapping_AutomationName", mapping.SourceName);

        AllCandidates = new ObservableCollection<FetTeacherCandidateOption>();
        foreach (FetTeacherCandidate candidate in mapping.Candidates)
        {
            string groupLabel = GetCandidateGroupLabel(candidate, localizer);
            string display = candidate.FullName;
            if (candidate.Group == "suggested")
            {
                display = $"{candidate.FullName} ★ ({localizer.GetString("Import_Fet_Step2_SuggestedBadge")})";
            }

            AllCandidates.Add(new FetTeacherCandidateOption(
                candidate.TeacherId,
                display,
                groupLabel,
                candidate.Group,
                candidate.SubjectCode));
        }

        CandidateOptionsView = CollectionViewSource.GetDefaultView(AllCandidates);
        CandidateOptionsView.Filter = FilterCandidate;
        CandidateOptionsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FetTeacherCandidateOption.GroupLabel)));
    }

    private bool FilterCandidate(object obj)
    {
        if (ShowAllTeachers)
        {
            return true;
        }

        if (obj is not FetTeacherCandidateOption option)
        {
            return true;
        }

        if (option.Group == "automatic")
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(SelectedSubjectCode))
        {
            return true;
        }

        if (string.Equals(option.SubjectCode, SelectedSubjectCode, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (option.Group == "unclassified")
        {
            return true;
        }

        return false;
    }

    private static string GetCandidateGroupLabel(
        FetTeacherCandidate candidate,
        ILocalizer localizer) =>
        candidate.Group switch
        {
            "automatic" => localizer.GetString("Import_Fet_CandidateGroup_Automatic"),
            "suggested" => localizer.GetString("Import_Fet_CandidateGroup_Suggested"),
            "same-subject" => localizer.GetString(
                "Import_Fet_CandidateGroup_SameSubject",
                candidate.GroupSubject ?? string.Empty),
            "unclassified" => localizer.GetString("Import_Fet_CandidateGroup_Unclassified"),
            "other" => candidate.GroupSubject is { Length: > 0 } subj
                ? localizer.GetString("Import_Fet_CandidateGroup_Subject", subj)
                : localizer.GetString("Import_Fet_CandidateGroup_Other"),
            _ => localizer.GetString(
                "Import_Fet_CandidateGroup_Subject",
                candidate.GroupSubject ?? localizer.GetString("Import_Fet_CandidateGroup_Other")),
        };
}

public sealed record FetTeacherCandidateOption(
    int TeacherId,
    string DisplayText,
    string GroupLabel,
    string Group,
    string? SubjectCode);

public sealed class FetSectionMappingItem : ObservableObject
{
    private string? _selectedSectionCode;
    private readonly string? _initialSectionCode;

    public string SourceName { get; }
    public string MatchStatus { get; }
    public string? SectionCode { get; }
    public string? StaleSectionCode { get; }
    public bool IsStale => StaleSectionCode is not null;
    public int LessonCount { get; }
    public int TeacherCount { get; }
    public IReadOnlyList<string> TeacherNames { get; }
    public IReadOnlyList<string> Subgroups { get; }
    public string ContextText { get; }
    public string StatusText { get; }
    public string StaleNotice { get; }
    public string AutomationName { get; }
    public IReadOnlyList<FetSectionOptionItem> SectionOptions { get; }
    public bool HasChanges => !string.IsNullOrWhiteSpace(SelectedSectionCode)
        && !string.Equals(SelectedSectionCode, _initialSectionCode, StringComparison.OrdinalIgnoreCase);

    public string? SelectedSectionCode
    {
        get => _selectedSectionCode;
        set => SetProperty(ref _selectedSectionCode, value);
    }

    public FetSectionMappingItem(
        FetSectionItem item,
        IReadOnlyList<FetSectionOption> canonicalSections,
        ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(canonicalSections);
        ArgumentNullException.ThrowIfNull(localizer);

        SourceName = item.SourceName;
        MatchStatus = item.MatchStatus;
        SectionCode = item.SectionCode;
        StaleSectionCode = item.StaleSectionCode;
        LessonCount = item.LessonCount;
        TeacherCount = item.TeacherCount;
        TeacherNames = item.TeacherNames;
        Subgroups = item.Subgroups;

        ContextText = localizer.GetString(
            "Import_Fet_Step3_Context",
            LessonCount,
            TeacherCount,
            Subgroups.Count);

        StatusText = item.MatchStatus switch
        {
            "exact" or "manual" or "confirmed" => localizer.GetString("Import_Fet_Status_Matched"),
            "suggested" or "alias-suggested" => localizer.GetString("Import_Fet_Step1_Status_Suggested"),
            "ambiguous" => localizer.GetString("Import_Fet_Section_Status_Ambiguous"),
            "stale" => localizer.GetString("Import_Fet_Section_Stale"),
            _ => localizer.GetString("Import_Fet_Status_Unmatched"),
        };

        StaleNotice = localizer.GetString("Import_Fet_Section_StaleNotice");
        AutomationName = localizer.GetString("Import_Fet_Step3_AutomationName", item.SourceName);

        // Suggestions are not choices until the user selects them.
        _selectedSectionCode = item.MatchStatus switch
        {
            "exact" or "manual" or "confirmed" => item.SectionCode,
            _ => null,
        };
        _initialSectionCode = _selectedSectionCode;

        SectionOptions = canonicalSections
            .Select(option => new FetSectionOptionItem(
                option.SectionCode,
                string.IsNullOrWhiteSpace(option.DisplayName) || string.Equals(option.DisplayName, option.SectionCode, StringComparison.Ordinal)
                    ? option.SectionCode
                    : $"{option.SectionCode} — {option.DisplayName}"))
            .OrderBy(option => option.SectionCode, StringComparer.Ordinal)
            .ToList();
    }
}

public sealed record FetSectionOptionItem(string SectionCode, string DisplayText);
