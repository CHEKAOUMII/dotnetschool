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
    private IAsyncRelayCommand _saveSubjectMappingsCommand = null!;
    private IAsyncRelayCommand _loadFetMappingsCommand = null!;
    private IRelayCommand _reviewMappingsCommand = null!;
    private IRelayCommand _skipMappingsCommand = null!;
    private IRelayCommand _goToStep1Command = null!;
    private IRelayCommand _goToStep2Command = null!;
    private bool _isMappingPanelVisible;
    private bool _isFetTimetableLoaded;
    private int _mappingStep = 1;
    private bool _showMatchedSubjects;
    private bool _replacingFetMappings;
    private bool _fetMappingsNeedRefresh;
    private int _fetMappingsRevision;
    private FetMappingReadData? _pendingFetReadData;
    private FetMappingSnapshot? _pendingFetMappings;

    public ObservableCollection<FetSubjectMappingItem> FetSubjectMappings { get; } = new();
    public ObservableCollection<FetSubjectMappingItem> UnmatchedSubjectMappings { get; } = new();
    public ObservableCollection<FetSubjectMappingItem> MatchedSubjectMappings { get; } = new();
    public ObservableCollection<FetTeacherMappingItem> FetMappings { get; } = new();
    internal Task? FetMappingsLoad => _loadFetMappingsCommand.ExecutionTask;

    public ICommand SaveMappingsCommand => _saveMappingsCommand;
    public ICommand SaveSubjectMappingsCommand => _saveSubjectMappingsCommand;
    public ICommand ReviewMappingsCommand => _reviewMappingsCommand;
    public ICommand SkipMappingsCommand => _skipMappingsCommand;
    public ICommand GoToStep1Command => _goToStep1Command;
    public ICommand GoToStep2Command => _goToStep2Command;

    public int MappingStep
    {
        get => _mappingStep;
        set
        {
            if (SetProperty(ref _mappingStep, value))
            {
                OnPropertyChanged(nameof(IsStep1Active));
                OnPropertyChanged(nameof(IsStep2Active));
                OnPropertyChanged(nameof(HasUnresolvedSubjectsWarning));
            }
        }
    }

    public bool IsStep1Active => MappingStep == 1;
    public bool IsStep2Active => MappingStep == 2;

    public bool ShowMatchedSubjects
    {
        get => _showMatchedSubjects;
        set => SetProperty(ref _showMatchedSubjects, value);
    }

    public int UnresolvedSubjectCount => UnmatchedSubjectMappings.Count;
    public int MatchedSubjectCount => MatchedSubjectMappings.Count;

    public string Step1TabText => _localizer.GetString("Import_Fet_Step1_Tab", UnresolvedSubjectCount);
    public string Step2TabText => _localizer.GetString("Import_Fet_Step2_Tab", FetMappings.Count);

    public string Step1TitleText => _localizer.GetString("Import_Fet_Step1_Title");
    public string Step1DescriptionText => _localizer.GetString("Import_Fet_Step1_Description");
    public string SaveSubjectMappingsText => _localizer.GetString("Import_Fet_Step1_Confirm");
    public string ShowMatchedSubjectsText => _localizer.GetString("Import_Fet_Step1_MatchedExpander", MatchedSubjectCount);

    public bool HasUnresolvedSubjectsWarning => MappingStep == 2 && UnresolvedSubjectCount > 0;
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

    public bool IsUnresolvedBannerVisible =>
        SelectedCard?.Kind == ImportKind.FetTimetable && (UnresolvedSubjectCount > 0 || FetMappings.Count > 0);

    public string UnresolvedTeacherCountText
    {
        get
        {
            if (UnresolvedSubjectCount > 0 && FetMappings.Count > 0)
            {
                return $"{Step1TabText}  ·  {Step2TabText}";
            }

            if (UnresolvedSubjectCount > 0)
            {
                return Step1TabText;
            }

            return _localizer.GetString("Import_Fet_UnresolvedBanner", FetMappings.Count);
        }
    }

    public string ReviewMappingsText => _localizer.GetString("Import_Fet_Mapping_ReviewButton");
    public string MappingTitleText => _localizer.GetString("Import_Fet_Mapping_Title");
    public string MappingDescriptionText => _localizer.GetString("Import_Fet_Mapping_Description");
    public string MappingTeacherHeaderText => _localizer.GetString("Import_Fet_Mapping_Source");
    public string MappingStatusHeaderText => _localizer.GetString("Import_Fet_Mapping_Status");
    public string MappingChoiceHeaderText => _localizer.GetString("Import_Fet_Mapping_Target");
    public string Step1ContextHeaderText => _localizer.GetString("Import_Fet_Step1_ContextHeader");
    public string Step2SubjectHeaderText => _localizer.GetString("Import_Fet_Step2_SubjectHeader");
    public string SaveMappingsText => _localizer.GetString("Import_Fet_Mapping_Confirm");
    public string SkipMappingsText => _localizer.GetString("Import_Fet_Mapping_Skip");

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
                && _fetTeacherMappingService is not null
                && FetMappings.Any(mapping => mapping.SelectedTeacherId is > 0)
                && !HasDuplicateTeacherSelection);

        _goToStep1Command = GuardedSyncCommand(
            () => MappingStep = 1,
            () => !IsBusy && MappingStep != 1);

        _goToStep2Command = GuardedSyncCommand(
            () => MappingStep = 2,
            () => !IsBusy && MappingStep != 2);

        _reviewMappingsCommand = GuardedSyncCommand(
            () => IsMappingPanelVisible = true,
            () => !IsBusy
                && SelectedCard?.Kind == ImportKind.FetTimetable
                && (UnresolvedSubjectCount > 0 || FetMappings.Count > 0));

        _skipMappingsCommand = GuardedSyncCommand(
            () => IsMappingPanelVisible = false,
            () => !IsBusy && IsMappingPanelVisible);

        FetMappings.CollectionChanged += OnFetMappingsChanged;
        FetSubjectMappings.CollectionChanged += OnFetSubjectMappingsChanged;
        PropertyChanged += OnFetSummarySourceChanged;
    }

    private void OnFetSummarySourceChanged(object? sender, PropertyChangedEventArgs e)
    {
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
            if (SelectedCard?.Kind == ImportKind.FetTimetable)
            {
                if (_fetMappingsNeedRefresh)
                {
                    _loadFetMappingsCommand.Execute(null);
                }
                else
                {
                    ApplyPendingFetMappings();
                    UpdateMappingPanelVisibility(UnresolvedSubjectCount + FetMappings.Count, openWhenUnresolved: true);
                }
            }
            else
            {
                IsMappingPanelVisible = false;
            }

            OnPropertyChanged(nameof(IsUnresolvedBannerVisible));
            NotifyFetMappingCommands();
        }
    }

    private void NotifyFetMappingCommands()
    {
        _saveMappingsCommand?.NotifyCanExecuteChanged();
        _saveSubjectMappingsCommand?.NotifyCanExecuteChanged();
        _reviewMappingsCommand?.NotifyCanExecuteChanged();
        _skipMappingsCommand?.NotifyCanExecuteChanged();
        _goToStep1Command?.NotifyCanExecuteChanged();
        _goToStep2Command?.NotifyCanExecuteChanged();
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

    private async Task RefreshTeacherAndTimetableCardsAsync(CancellationToken ct)
    {
        ImportContext context = Context;
        FetCardSnapshot snapshot = await Task.Run(() => ReadFetCardsAsync(context, ct), ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        ApplyFetCards(snapshot);
        _pendingFetReadData = snapshot.MappingData;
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
        (int TeacherCount, int UnresolvedCount)? counts = timetable is null ? null : ReadFetTeacherCounts(timetable.DataJson);
        FetMappingReadData? mappingData = teachers is not null && _timetableDataStore is not null
            ? new FetMappingReadData(context.SchoolYear, context.CycleCode, timetable, teachers)
            : null;
        return new FetCardSnapshot(ministryTeachers, _timetableDataStore is not null, counts, mappingData);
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
            IsFetTimetableLoaded = snapshot.Counts is not null;
            if (snapshot.Counts is not { } counts)
            {
                SetFetCardNotLoaded(fetCard);
            }
            else
            {
                SetFetCardLoaded(fetCard, counts);
            }
        }
    }

    private sealed record FetCardSnapshot(
        int? MinistryTeachers, bool HasTimetableStore, (int TeacherCount, int UnresolvedCount)? Counts,
        FetMappingReadData? MappingData);

    private void SetFetCardNotLoaded(ImportTypeCardViewModel card)
    {
        card.RecordCount = 0;
        card.RecordCountLabel = _localizer.GetString("Import_Card_Fet_NotLoaded");
        card.DisplayText = _localizer.GetString("Import_Card_Fet_NotLoaded");
        card.Status = ImportCardStatus.NotImported;
    }

    private void SetFetCardLoaded(ImportTypeCardViewModel card, (int TeacherCount, int UnresolvedCount) counts)
    {
        card.RecordCount = counts.TeacherCount;
        card.RecordCountLabel = _localizer.GetString("Import_Card_Fet_CountUnit", counts.UnresolvedCount);
        card.DisplayText = null;
        card.Status = ImportCardStatus.Imported;
    }

    private async Task RefreshFetMappingsAsync(
        bool openWhenUnresolved, CancellationToken ct, FetMappingReadData? snapshot = null, bool acquireGate = false)
    {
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
            UpdateMappingPanelVisibility(UnresolvedSubjectCount + FetMappings.Count, openWhenUnresolved);
        }
        else
        {
            IsMappingPanelVisible = false;
        }
    }

    private async Task LoadFetMappingsOnDemandAsync(CancellationToken ct)
    {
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

        IReadOnlyList<FetUnresolvedTeacher> unresolved = [];
        if (_fetTeacherMappingService is not null)
        {
            unresolved = await (snapshot is null
                ? _fetTeacherMappingService.GetUnresolvedAsync(ct)
                : _fetTeacherMappingService.GetUnresolvedAsync(snapshot, ct)).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
        }

        return new FetMappingSnapshot(subjectReport, unresolved);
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

            foreach (FetUnresolvedTeacher mapping in snapshot.Teachers)
            {
                var mappingItem = new FetTeacherMappingItem(mapping, _localizer);
                mappingItem.PropertyChanged += OnTeacherMappingItemPropertyChanged;
                FetMappings.Add(mappingItem);
            }
        }
        finally
        {
            _replacingFetMappings = false;
        }

        OnFetSubjectMappingsChanged(null, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        OnFetMappingsChanged(null, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        MappingStep = UnmatchedSubjectMappings.Count > 0 ? 1 : 2;
    }

    private void ClearFetMappings()
    {
        foreach (FetSubjectMappingItem mapping in FetSubjectMappings)
        {
            mapping.PropertyChanged -= OnSubjectMappingItemPropertyChanged;
        }

        foreach (FetTeacherMappingItem mapping in FetMappings)
        {
            mapping.PropertyChanged -= OnTeacherMappingItemPropertyChanged;
        }

        _replacingFetMappings = true;
        try
        {
            FetSubjectMappings.Clear();
            UnmatchedSubjectMappings.Clear();
            MatchedSubjectMappings.Clear();
            FetMappings.Clear();
        }
        finally
        {
            _replacingFetMappings = false;
        }

        OnFetSubjectMappingsChanged(null, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        OnFetMappingsChanged(null, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    private sealed record FetMappingSnapshot(
        FetSubjectMappingReport? Subjects, IReadOnlyList<FetUnresolvedTeacher> Teachers);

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
        FetTeacherMappingService? service = _fetTeacherMappingService;
        if (service is null)
        {
            return;
        }

        List<(string Key, int TeacherId)> mappings = GetSelectedTeacherMappings();
        if (mappings.Count == 0)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        await SaveMappingsWithErrorHandlingAsync(service, mappings, ct).ConfigureAwait(true);
    }

    private List<(string Key, int TeacherId)> GetSelectedTeacherMappings() =>
        FetMappings
            .Where(mapping => mapping.SelectedTeacherId is > 0)
            .Select(mapping => (mapping.Key, mapping.SelectedTeacherId!.Value))
            .ToList();

    private async Task SaveMappingsWithErrorHandlingAsync(
        FetTeacherMappingService service,
        IReadOnlyList<(string Key, int TeacherId)> mappings,
        CancellationToken ct)
    {
        try
        {
            await SaveFetMappingsCoreAsync(service, mappings, ct).ConfigureAwait(true);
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
        CancellationToken ct)
    {
        await service.SaveAsync(mappings, ct).ConfigureAwait(true);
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
        IReadOnlyList<ImportRow> rows,
        CancellationToken ct)
    {
        string? targetCycle = FindSkippedCycle(review, rows);
        if (targetCycle is null)
        {
            return;
        }

        string label = await GetCycleLabelAsync(targetCycle, ct).ConfigureAwait(true);
        await PrepareSwitchBannerAsync(
            new DestinationSwitch(TargetSchoolYear: null, TargetCycleCode: targetCycle, TargetCycleLabelAr: label),
            ct).ConfigureAwait(true);
    }

    private string? FindSkippedCycle(ImportReviewReport? review, IReadOnlyList<ImportRow> rows)
    {
        if (review?.Warnings.Any(warning => warning.Code == FetTimetableErrorCodes.OtherCycleSkipped) != true)
        {
            return null;
        }

        return rows
            .Select(row => row.Values.TryGetValue("class_cycle", out string? cycle) ? cycle?.Trim() : null)
            .FirstOrDefault(cycle =>
                !string.IsNullOrWhiteSpace(cycle)
                && CycleCodes.IsKnown(cycle)
                && !string.Equals(cycle, Context.CycleCode, StringComparison.OrdinalIgnoreCase));
    }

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

    private static (int TeacherCount, int UnresolvedCount) ReadFetTeacherCounts(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("The saved FET timetable root is not an object.");
        }

        int teacherCount = ReadRequiredArrayLength(root, "teachers");
        int unresolvedCount = ReadRequiredArrayLength(root, "unresolvedTeacherKeys");
        return (teacherCount, unresolvedCount);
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

        ContextText = localizer.GetString(
            "Import_Fet_Mapping_Context",
            string.Join(", ", mapping.Subjects),
            string.Join(", ", mapping.Classes));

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

        if (mapping.PreselectedTeacherId.HasValue)
        {
            _selectedTeacherId = mapping.PreselectedTeacherId.Value;
        }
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
