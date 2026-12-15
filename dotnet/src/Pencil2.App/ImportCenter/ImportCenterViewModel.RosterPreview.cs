using Pencil2.Application.ImportCenter;
using Pencil2.Application.Levels;
using Pencil2.Domain.Grading;

namespace Pencil2.App.ImportCenter;

public sealed partial class ImportCenterViewModel
{
    public bool IsRosterReview =>
        SelectedCard?.Kind == ImportKind.MassarStudents && Review?.Kind == ImportKind.MassarStudents;

    public bool IsRosterSelected => SelectedCard?.Kind == ImportKind.MassarStudents;

    private bool _isImportDialogOpen;
    public bool IsImportDialogOpen
    {
        get => _isImportDialogOpen;
        private set => SetProperty(ref _isImportDialogOpen, value);
    }

    private ImportCommitResult? _importResult;
    public ImportCommitResult? ImportResult
    {
        get => _importResult;
        private set
        {
            if (SetProperty(ref _importResult, value))
            {
                NotifyImportCompletionChanged();
            }
        }
    }

    /// <summary>
    /// The last successful commit outcome for the current staged preview.
    /// Kept separately from <see cref="ImportResult"/> (the dialog display
    /// value) so post-commit reporting stays authoritative even when the
    /// dialog was closed at commit time. Cleared when the staged preview is
    /// discarded or reset.
    /// </summary>
    private ImportCommitResult? _committedImportResult;

    private bool _isCommitOutcomeUncertain;

    public string UncertainCommitMessage => _localizer.GetString("Import_OutcomeUncertain");

    public bool IsCommitOutcomeUncertain
    {
        get => _isCommitOutcomeUncertain;
        private set => SetProperty(ref _isCommitOutcomeUncertain, value);
    }

    /// <summary>
    /// Effective rejected-row count from the shared report data: the commit
    /// result after a commit (including persistence-time rejects that follow
    /// a clean preview), otherwise the preview rejects.
    /// </summary>
    public int ReportRejectCount => BuildCurrentReport()?.Rejects.Count ?? 0;

    public string ReportRowCountsText => BuildCurrentReport() switch
    {
        { CommittedRows: int saved, SkippedRows: int skipped } =>
            _localizer.GetString("Import_Batch_PerFileSaved", saved, skipped),
        { } preview => $"{_localizer.GetString("Import_ValidRows")} {preview.ValidRows}",
        null => string.Empty,
    };

    public bool IsImportSaved => ImportResult is { SaveState: ImportSaveState.FullySaved } or { IsNoOp: true }
        || ImportResult is null && IsImportComplete;

    public bool IsImportComplete =>
        !IsPilotQueueInProgress && (
            ImportResult is not null
            || IsStudentAccessCodesCard && HasStudentAccessResult
            || HasBatch && !IsBatchRunning && BatchFiles.All(file => file.Status == BatchFileStatus.Committed)
            || HasAbsenceBatch && !IsAbsenceBatchRunning
                && AbsenceBatchFiles.All(file => file.Status == AbsenceBatchStatus.Committed));

    public string ImportResultText => ImportResult switch
    {
        { } result => ImportReportBuilder.CompletionMessage(result, _localizer),
        null => IsStudentAccessCodesCard ? StudentAccessResultText
            : HasBatch ? BatchNotice
            : HasAbsenceBatch ? AbsenceBatchToast
            : string.Empty
    };

    private void NotifyImportCompletionChanged()
    {
        OnPropertyChanged(nameof(IsImportComplete));
        OnPropertyChanged(nameof(IsImportSaved));
        OnPropertyChanged(nameof(ImportResultText));
        OnPropertyChanged(nameof(ReportRejectCount));
        OnPropertyChanged(nameof(ReportRowCountsText));
        OnPropertyChanged(nameof(ReviewFindingsVisible));
        OnPropertyChanged(nameof(ExpandReviewDetails));
        _exportReportCommand?.NotifyCanExecuteChanged();
        _copyReportCommand?.NotifyCanExecuteChanged();
    }

    private void CloseImportDialog()
    {
        CancelPilotQueueWaitingOnClose();
        ClearSchoolNameSuggestion();
        IsImportDialogOpen = false;
    }

    /// <summary>
    /// Resets the current card to its picker state through that card's existing
    /// cleanup: batch stages for grades/absence batches, the access-codes
    /// hand-off for the student-access card, and the single staged preview
    /// otherwise. Pending post-commit work is deliberately kept: unresolved
    /// FET mappings (including unsaved selections) and departed-student
    /// decisions belong to records already committed, not to the file being
    /// reset, so they survive for the user to finish.
    /// </summary>
    private void ResetImportFile()
    {
        if (!CanEditPilotQueueConfirmation)
        {
            return;
        }

        if (HasPilotQueue)
        {
            ClearPilotQueue();
        }

        if (IsStudentAccessCodesCard)
        {
            ClearStudentAccessResultOnly();
            StudentAccessError = string.Empty;
            StudentAccessStatusText = string.Empty;
        }
        else if (HasBatch)
        {
            ClearBatch();
        }
        else if (HasAbsenceBatch)
        {
            ClearAbsenceBatch();
        }

        FilePath = string.Empty;
        ImportResult = null;
        _committedImportResult = null;
        _pilotCommitCoordinator.ClearPending();
        IsCommitOutcomeUncertain = false;
        Review = null;
        UnmappableCodes.Clear();
        ClearSwitchBanner();
        Rejects.Clear();
        ReviewWarnings.Clear();
        FilteredRejects.Clear();
        RejectFilter = string.Empty;
        FailureMessage = null;
        ChangesConfirmed = false;
        IsStaleFileWarningVisible = false;
        AcknowledgeStaleFile = false;
        StatusKey = "Import_Idle";
    }

    private async Task OpenStudentListAsync(CancellationToken ct)
    {
        if (_navigation?.CurrentViewModel == this)
        {
            if (IsContextualImport && _navigation.CanGoBack)
            {
                await _navigation.GoBackAsync(ct).ConfigureAwait(true);
            }
            else
            {
                await _navigation.NavigateAsync("students-list", ct).ConfigureAwait(true);
            }
        }
    }

    public bool ReviewFindingsVisible => ReportRejectCount > 0 || Review?.Warnings.Count > 0;

    public bool ExpandReviewDetails => ReportRejectCount > 0;

    public string RosterSections => IsRosterReview && Review?.StudentCoverage is { } coverage
        ? string.Join("، ", coverage.CoveredSections)
        : string.Empty;

    public bool HasStudentRosterExclusions =>
        SelectedCard?.Kind == ImportKind.MassarStudents
        && ReviewHasStudentRosterExclusions(Review);

    public IReadOnlyList<string> StudentRosterExclusionMessages
    {
        get
        {
            ImportReviewReport? review = Review;
            if (SelectedCard?.Kind != ImportKind.MassarStudents
                || review?.Kind != ImportKind.MassarStudents
                || review.StudentRosterScope?.ExcludedCycles is not { Count: > 0 } exclusions)
            {
                return [];
            }

            return exclusions
                .Select(exclusion => _localizer.GetString(
                    "Import_StudentRoster_ExcludedCycle",
                    GetStudentRosterCycleLabel(exclusion.CycleCode),
                    exclusion.RowCount,
                    exclusion.SectionCount))
                .ToArray();
        }
    }

    private string GetStudentRosterCycleLabel(string cycleCode) =>
        EducationCycles.CanonicalizeCycleCode(cycleCode) switch
        {
            CycleCodes.Collegial => _localizer.GetString("Import_StudentRoster_Cycle_Collegial"),
            CycleCodes.Qualifiant => _localizer.GetString("Import_StudentRoster_Cycle_Qualifiant"),
            CycleCodes.Primary => _localizer.GetString("Import_StudentRoster_Cycle_Primary"),
            _ => string.IsNullOrWhiteSpace(cycleCode)
                ? _localizer.GetString("Import_StudentRoster_Cycle_Unknown")
                : cycleCode.Trim(),
        };

    private void NotifyStudentRosterScopeChanged()
    {
        OnPropertyChanged(nameof(IsRosterSelected));
        OnPropertyChanged(nameof(IsRosterReview));
        OnPropertyChanged(nameof(ReviewFindingsVisible));
        OnPropertyChanged(nameof(ExpandReviewDetails));
        OnPropertyChanged(nameof(RosterSections));
        OnPropertyChanged(nameof(HasStudentRosterExclusions));
        OnPropertyChanged(nameof(StudentRosterExclusionMessages));
        NotifyImportCompletionChanged();
    }

    private static bool ReviewHasStudentRosterExclusions(ImportReviewReport? review) =>
        review?.Kind == ImportKind.MassarStudents
        && review.StudentRosterScope?.ExcludedCycles is { Count: > 0 };
}
