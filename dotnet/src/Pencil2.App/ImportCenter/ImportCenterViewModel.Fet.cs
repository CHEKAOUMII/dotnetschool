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
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.ImportCenter;

public sealed partial class ImportCenterViewModel
{
    private IAsyncRelayCommand _saveMappingsCommand = null!;
    private IRelayCommand _reviewMappingsCommand = null!;
    private IRelayCommand _skipMappingsCommand = null!;
    private bool _isMappingPanelVisible;
    private bool _isFetTimetableLoaded;

    public ObservableCollection<FetTeacherMappingItem> FetMappings { get; } = new();

    public ICommand SaveMappingsCommand => _saveMappingsCommand;
    public ICommand ReviewMappingsCommand => _reviewMappingsCommand;
    public ICommand SkipMappingsCommand => _skipMappingsCommand;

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
        SelectedCard?.Kind == ImportKind.FetTimetable && FetMappings.Count > 0;

    public string UnresolvedTeacherCountText =>
        _localizer.GetString("Import_Fet_UnresolvedBanner", FetMappings.Count);

    public string ReviewMappingsText => _localizer.GetString("Import_Fet_Mapping_ReviewButton");
    public string MappingTitleText => _localizer.GetString("Import_Fet_Mapping_Title");
    public string MappingDescriptionText => _localizer.GetString("Import_Fet_Mapping_Description");
    public string MappingTeacherHeaderText => _localizer.GetString("Import_Fet_Mapping_Source");
    public string MappingStatusHeaderText => _localizer.GetString("Import_Fet_Mapping_Status");
    public string MappingChoiceHeaderText => _localizer.GetString("Import_Fet_Mapping_Target");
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
        _saveMappingsCommand = GuardedCommand(
            ct => SaveFetMappingsAsync(ct),
            () => !IsBusy
                && _fetTeacherMappingService is not null
                && FetMappings.Any(mapping => mapping.SelectedTeacherId is > 0));
        _reviewMappingsCommand = GuardedSyncCommand(
            () => IsMappingPanelVisible = true,
            () => !IsBusy
                && SelectedCard?.Kind == ImportKind.FetTimetable
                && FetMappings.Count > 0);
        _skipMappingsCommand = GuardedSyncCommand(
            () => IsMappingPanelVisible = false,
            () => !IsBusy && IsMappingPanelVisible);
        FetMappings.CollectionChanged += OnFetMappingsChanged;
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
                UpdateMappingPanelVisibility(FetMappings.Count, openWhenUnresolved: true);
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
        _reviewMappingsCommand?.NotifyCanExecuteChanged();
        _skipMappingsCommand?.NotifyCanExecuteChanged();
    }

    private void OnFetMappingsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (FetTeacherMappingItem item in e.OldItems)
            {
                item.PropertyChanged -= OnMappingItemPropertyChanged;
            }
        }

        if (e.NewItems is not null)
        {
            foreach (FetTeacherMappingItem item in e.NewItems)
            {
                item.PropertyChanged += OnMappingItemPropertyChanged;
            }
        }

        OnPropertyChanged(nameof(IsUnresolvedBannerVisible));
        OnPropertyChanged(nameof(UnresolvedTeacherCountText));
        NotifyFetMappingCommands();
    }

    private void OnMappingItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FetTeacherMappingItem.SelectedTeacherId))
        {
            NotifyFetMappingCommands();
        }
    }

    private async Task RefreshTeacherAndTimetableCardsAsync(CancellationToken ct)
    {
        await RefreshTeacherCardAsync(ct).ConfigureAwait(true);
        await RefreshFetTimetableCardAsync(ct).ConfigureAwait(true);
        await RefreshFetMappingsAsync(openWhenUnresolved: false, ct).ConfigureAwait(true);
    }

    private async Task RefreshTeacherCardAsync(CancellationToken ct)
    {
        ImportTypeCardViewModel? teachersCard = Cards.FirstOrDefault(card => card.Kind == ImportKind.PprTeachers);
        if (teachersCard is not null && _teacherImportStore is not null)
        {
            IReadOnlyList<Teacher> teachers = await _teacherImportStore
                .ListByYearAsync(Context.SchoolYear, ct)
                .ConfigureAwait(true);
            int ministryTeacherCount = teachers.Count(teacher =>
                string.Equals(teacher.Source, "agent_xml", StringComparison.Ordinal));
            teachersCard.RecordCount = ministryTeacherCount;
            teachersCard.Status = ministryTeacherCount > 0
                ? ImportCardStatus.Imported
                : ImportCardStatus.NotImported;
            teachersCard.RecordCountLabel = _localizer.GetString("Import_Card_Teachers_CountUnit");
        }
    }

    private async Task RefreshFetTimetableCardAsync(CancellationToken ct)
    {
        ImportTypeCardViewModel? fetCard = Cards.FirstOrDefault(card => card.Kind == ImportKind.FetTimetable);
        if (fetCard is not null && _timetableDataStore is not null)
        {
            TimetableDataRow? timetable = await _timetableDataStore
                .GetAsync(Context.SchoolYear, Context.CycleCode, ct)
                .ConfigureAwait(true);
            IsFetTimetableLoaded = timetable is not null;
            if (timetable is null)
            {
                SetFetCardNotLoaded(fetCard);
            }
            else
            {
                SetFetCardLoaded(fetCard, timetable.DataJson);
            }
        }
    }

    private void SetFetCardNotLoaded(ImportTypeCardViewModel card)
    {
        card.RecordCount = 0;
        card.RecordCountLabel = _localizer.GetString("Import_Card_Fet_NotLoaded");
        card.DisplayText = _localizer.GetString("Import_Card_Fet_NotLoaded");
        card.Status = ImportCardStatus.NotImported;
    }

    private void SetFetCardLoaded(ImportTypeCardViewModel card, string json)
    {
        (int teacherCount, int unresolvedCount) = ReadFetTeacherCounts(json);
        card.RecordCount = teacherCount;
        card.RecordCountLabel = _localizer.GetString("Import_Card_Fet_CountUnit", unresolvedCount);
        card.DisplayText = null;
        card.Status = ImportCardStatus.Imported;
    }

    private async Task RefreshFetMappingsAsync(bool openWhenUnresolved, CancellationToken ct)
    {
        FetMappings.Clear();
        if (_fetTeacherMappingService is null)
        {
            IsMappingPanelVisible = false;
            return;
        }

        IReadOnlyList<FetUnresolvedTeacher> unresolved = await LoadFetMappingsAsync(
            _fetTeacherMappingService,
            ct).ConfigureAwait(true);
        UpdateMappingPanelVisibility(unresolved.Count, openWhenUnresolved);
        NotifyFetMappingCommands();
    }

    private async Task<IReadOnlyList<FetUnresolvedTeacher>> LoadFetMappingsAsync(
        FetTeacherMappingService service,
        CancellationToken ct)
    {
        IReadOnlyList<FetUnresolvedTeacher> unresolved = await service.GetUnresolvedAsync(ct)
            .ConfigureAwait(true);
        foreach (FetUnresolvedTeacher mapping in unresolved)
        {
            FetMappings.Add(new FetTeacherMappingItem(mapping, _localizer));
        }

        return unresolved;
    }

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

public sealed class FetTeacherMappingItem : ObservableObject
{
    private int? _selectedTeacherId;

    public FetTeacherMappingItem(FetUnresolvedTeacher mapping, Pencil2.App.Services.ILocalizer localizer)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(localizer);
        Key = mapping.Key;
        SourceName = mapping.SourceName;
        MatchStatus = mapping.MatchStatus;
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
        CandidateOptions = CreateCandidateOptions(mapping.Candidates, localizer);
    }

    private static ICollectionView CreateCandidateOptions(
        IReadOnlyList<FetTeacherCandidate> candidates,
        Pencil2.App.Services.ILocalizer localizer)
    {
        ObservableCollection<FetTeacherCandidateOption> options = [];
        foreach (FetTeacherCandidate candidate in candidates)
        {
            options.Add(new FetTeacherCandidateOption(
                candidate.TeacherId,
                candidate.FullName,
                GetCandidateGroupLabel(candidate, localizer)));
        }

        ICollectionView view = CollectionViewSource.GetDefaultView(options);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FetTeacherCandidateOption.GroupLabel)));
        return view;
    }

    private static string GetCandidateGroupLabel(
        FetTeacherCandidate candidate,
        Pencil2.App.Services.ILocalizer localizer) =>
        candidate.Group switch
        {
            "automatic" => localizer.GetString("Import_Fet_CandidateGroup_Automatic"),
            "same-subject" => localizer.GetString(
                "Import_Fet_CandidateGroup_SameSubject",
                candidate.GroupSubject ?? string.Empty),
            _ => localizer.GetString(
                "Import_Fet_CandidateGroup_Subject",
                candidate.GroupSubject ?? localizer.GetString("Import_Fet_CandidateGroup_Other")),
        };

    public string Key { get; }
    public string SourceName { get; }
    public string MatchStatus { get; }
    public string ContextText { get; }
    public string StatusText { get; }
    public string AutomationName { get; }
    public ICollectionView CandidateOptions { get; }

    public int? SelectedTeacherId
    {
        get => _selectedTeacherId;
        set => SetProperty(ref _selectedTeacherId, value);
    }
}

public sealed record FetTeacherCandidateOption(int TeacherId, string DisplayText, string GroupLabel);
