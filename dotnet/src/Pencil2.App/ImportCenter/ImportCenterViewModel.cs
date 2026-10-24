// M11 Import Center ViewModel.
// Implements Card-per-type UI, safe Preview-Review-Commit pipeline, Attadbir safeguards
// (stale-file check, departed students, order prerequisites), report export, and localized resx messages.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.App.ImportCenter;

public sealed class ImportCenterViewModel : PageViewModel, IPageActivation
{
    private readonly ImportPipeline _pipeline;
    private readonly IStudentRepository _studentRepo;
    private readonly IStudentYearClear _studentYearClear;
    private readonly ISchoolIdentityStore _schoolIdentityStore;
    private readonly IActorProvider _actorProvider;
    private readonly ISchoolYearProvider _schoolYearProvider;
    private readonly IAuditReader _auditReader;
    private readonly IUserPrompts _prompts;
    private readonly ILocalizer _localizer;

    private readonly IAsyncRelayCommand _previewCommand;
    private readonly IAsyncRelayCommand _commitCommand;
    private readonly IRelayCommand _pickFileCommand;
    private readonly IAsyncRelayCommand _clearCommand;
    private readonly IRelayCommand _exportReportCommand;
    private readonly IRelayCommand _copyReportCommand;
    private readonly IAsyncRelayCommand<object?> _selectCardCommand;
    private readonly IAsyncRelayCommand _applyDepartedStatusCommand;
    private readonly IRelayCommand _skipDepartedCommand;

    private ImportTypeCardViewModel? _selectedCard;
    private string _filePath = string.Empty;
    private ImportReviewReport? _review;
    private IReadOnlyList<ImportRow> _keptRows = Array.Empty<ImportRow>();
    private DateTime? _previewedFileMtime;

    private string _statusKey = "Import_Idle";
    private string? _failureMessage;
    private bool _destinationContextFailed;
    private string _rejectFilter = string.Empty;

    private bool _isStaleFileWarningVisible;
    private bool _acknowledgeStaleFile;
    private string? _staleFileWarningMessage;

    public ImportCenterViewModel(
        ImportPipeline pipeline,
        IStudentRepository studentRepo,
        IStudentYearClear studentYearClear,
        ISchoolIdentityStore schoolIdentityStore,
        IActorProvider actorProvider,
        IAuditReader auditReader,
        IUserPrompts prompts,
        ILocalizer localizer,
        ISchoolYearProvider schoolYearProvider,
        ICommandErrorSink errors)
        : base(errors)
    {
        _pipeline = pipeline;
        _studentRepo = studentRepo;
        _studentYearClear = studentYearClear;
        _schoolIdentityStore = schoolIdentityStore;
        _actorProvider = actorProvider;
        _schoolYearProvider = schoolYearProvider;
        _auditReader = auditReader;
        _prompts = prompts;
        _localizer = localizer;

        _previewCommand = GuardedCommand(
            ct => PreviewAsync(ct),
            () => !IsBusy && FilePath.Length > 0 && SelectedCard?.IsEnabled == true);
        PreviewCommand = _previewCommand;
        // H4: the view binds SelectCardCommand on every card; without it only the
        // initially selected card could ever be used.
        _selectCardCommand = GuardedCommand<object?>(
            (parameter, _) =>
            {
                if (parameter is ImportTypeCardViewModel { IsEnabled: true } card)
                {
                    SelectedCard = card;
                }

                return Task.CompletedTask;
            },
            parameter => !IsBusy && parameter is ImportTypeCardViewModel { IsEnabled: true });
        SelectCardCommand = _selectCardCommand;
        _commitCommand = GuardedCommand(ct => CommitAsync(ct), () => CanCommit);
        CommitCommand = _commitCommand;
        _pickFileCommand = GuardedSyncCommand(PickFile, () => !IsBusy && SelectedCard?.IsEnabled == true);
        PickFileCommand = _pickFileCommand;
        _clearCommand = GuardedCommand(
            ct => ClearDataAsync(ct),
            () => !IsBusy && SelectedCard is not null && SelectedCard.RecordCount > 0);
        ClearCommand = _clearCommand;
        _exportReportCommand = GuardedSyncCommand(
            ExportReport, () => Review is not null && Review.Rejects.Count > 0);
        ExportReportCommand = _exportReportCommand;
        _copyReportCommand = GuardedSyncCommand(CopyReport, () => Review is not null);
        CopyReportCommand = _copyReportCommand;
        _applyDepartedStatusCommand = GuardedCommand(
            ct => ApplyDepartedStatusAsync(ct), () => !IsBusy && DepartedStudents.Count > 0);
        ApplyDepartedStatusCommand = _applyDepartedStatusCommand;
        _skipDepartedCommand = GuardedSyncCommand(SkipDeparted, () => DepartedStudents.Count > 0);
        SkipDepartedCommand = _skipDepartedCommand;

        InitializeCards();
    }

    /// <summary>Called by the shell each time the page is shown.</summary>
    public Task ActivateAsync(CancellationToken ct = default) => RefreshStateAsync(ct);

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        _previewCommand.NotifyCanExecuteChanged();
        _selectCardCommand.NotifyCanExecuteChanged();
        _commitCommand.NotifyCanExecuteChanged();
        _pickFileCommand.NotifyCanExecuteChanged();
        _clearCommand.NotifyCanExecuteChanged();
        _exportReportCommand.NotifyCanExecuteChanged();
        _copyReportCommand.NotifyCanExecuteChanged();
        _applyDepartedStatusCommand.NotifyCanExecuteChanged();
        _skipDepartedCommand.NotifyCanExecuteChanged();
    }

    public ObservableCollection<ImportTypeCardViewModel> Cards { get; } = new();
    public ObservableCollection<RowReject> Rejects { get; } = new();
    public ObservableCollection<RowReject> FilteredRejects { get; } = new();
    public ObservableCollection<string> UnmappableCodes { get; } = new();
    public ObservableCollection<DepartedStudentItem> DepartedStudents { get; } = new();
    public ObservableCollection<AuditLogEntry> RecentImports { get; } = new();

    public ImportTypeCardViewModel? SelectedCard
    {
        get => _selectedCard;
        set
        {
            if (SetProperty(ref _selectedCard, value))
            {
                foreach (var c in Cards)
                {
                    c.IsSelected = (c == value);
                }
                Review = null;
                _keptRows = Array.Empty<ImportRow>();
                Rejects.Clear();
                FilteredRejects.Clear();
                UnmappableCodes.Clear();
                IsStaleFileWarningVisible = false;
                AcknowledgeStaleFile = false;
                StatusKey = "Import_Idle";
                FailureMessage = null;
            }
        }
    }

    public string FilePath
    {
        get => _filePath;
        set => SetProperty(ref _filePath, value);
    }

    public ImportReviewReport? Review
    {
        get => _review;
        private set
        {
            if (SetProperty(ref _review, value))
            {
                OnPropertyChanged(nameof(HasReview));
                OnPropertyChanged(nameof(CanCommit));
            }
        }
    }

    public bool HasReview => _review is not null;

    internal void SetPreviewForTesting(ImportReviewReport review, IReadOnlyList<ImportRow>? rows = null)
    {
        Review = review;
        _keptRows = rows ?? Array.Empty<ImportRow>();
        OnPropertyChanged(nameof(CanCommit));
    }

    public ImportContext Context { get; set; } = new(string.Empty, string.Empty, string.Empty, 0);

    public string StatusKey
    {
        get => _statusKey;
        private set
        {
            if (SetProperty(ref _statusKey, value))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    public string StatusText => _localizer.GetString(StatusKey);

    public string? FailureMessage
    {
        get => _failureMessage;
        private set => SetProperty(ref _failureMessage, value);
    }

    public string RejectFilter
    {
        get => _rejectFilter;
        set
        {
            if (SetProperty(ref _rejectFilter, value))
            {
                ApplyRejectFilter();
            }
        }
    }

    public bool IsStaleFileWarningVisible
    {
        get => _isStaleFileWarningVisible;
        set
        {
            if (SetProperty(ref _isStaleFileWarningVisible, value))
            {
                OnPropertyChanged(nameof(CanCommit));
            }
        }
    }

    public bool AcknowledgeStaleFile
    {
        get => _acknowledgeStaleFile;
        set
        {
            if (SetProperty(ref _acknowledgeStaleFile, value))
            {
                OnPropertyChanged(nameof(CanCommit));
            }
        }
    }

    public string? StaleFileWarningMessage
    {
        get => _staleFileWarningMessage;
        set => SetProperty(ref _staleFileWarningMessage, value);
    }

    public bool HasDepartedStudents => DepartedStudents.Count > 0;

    public bool CanWrite
    {
        get
        {
            try
            {
                return AccessPolicy.IsAllowed(_actorProvider.Current, Capability.ImportWrite);
            }
            catch (UnauthorizedAccessException)
            {
                // No session yet: the page stays read-only instead of crashing on a getter.
                return false;
            }
        }
    }

    public bool CanCommit => !IsBusy && CanCommitCore;

    private bool CanCommitCore => CanWrite &&
                                  Review?.CanCommit == true &&
                                  (!IsStaleFileWarningVisible || AcknowledgeStaleFile);

    public ICommand PreviewCommand { get; }
    public ICommand SelectCardCommand { get; }
    public ICommand CommitCommand { get; }
    public ICommand PickFileCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand ExportReportCommand { get; }
    public ICommand CopyReportCommand { get; }
    public ICommand ApplyDepartedStatusCommand { get; }
    public ICommand SkipDepartedCommand { get; }

    private void InitializeCards()
    {
        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.MassarStudents,
            order: 1,
            title: _localizer.GetString("Import_Card_Students_Title"),
            description: _localizer.GetString("Import_Card_Students_Desc"),
            iconKey: "School",
            fileFilter: "Excel & CSV files (*.xlsx;*.xls;*.csv;*.tsv)|*.xlsx;*.xls;*.csv;*.tsv"));

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.PprTeachers,
            order: 2,
            title: _localizer.GetString("Import_Card_Teachers_Title"),
            description: _localizer.GetString("Import_Card_Teachers_Desc"),
            iconKey: "AccountTie",
            fileFilter: "XML files (*.xml)|*.xml")
        {
            IsEnabled = false,
            DisabledReason = _localizer.GetString("Import_Error_TEACHERS_UNAVAILABLE")
        });

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.FetTimetable,
            order: 3,
            title: _localizer.GetString("Import_Card_Fet_Title"),
            description: _localizer.GetString("Import_Card_Fet_Desc"),
            iconKey: "CalendarClock",
            fileFilter: "XML files (*.xml)|*.xml")
        {
            IsEnabled = false,
            DisabledReason = _localizer.GetString("Import_Error_TIMETABLE_UNAVAILABLE")
        });

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.Grades,
            order: 4,
            title: _localizer.GetString("Import_Card_Grades_Title"),
            description: _localizer.GetString("Import_Card_Grades_Desc"),
            iconKey: "Certificate",
            fileFilter: "Excel files (*.xlsx;*.xls)|*.xlsx;*.xls"));

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.Absences,
            order: 5,
            title: _localizer.GetString("Import_Card_Absences_Title"),
            description: _localizer.GetString("Import_Card_Absences_Desc"),
            iconKey: "CalendarRemove",
            fileFilter: "Excel & CSV files (*.xlsx;*.xls;*.csv)|*.xlsx;*.xls;*.csv"));

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.StudentStatus,
            order: 6,
            title: _localizer.GetString("Import_Card_StudentStatus_Title"),
            description: _localizer.GetString("Import_Card_StudentStatus_Desc"),
            iconKey: "AccountCheck",
            fileFilter: "Excel & CSV files (*.xlsx;*.xls;*.csv)|*.xlsx;*.xls;*.csv"));

        Cards.Add(new ImportTypeCardViewModel(
            kind: ImportKind.Orientation,
            order: 7,
            title: _localizer.GetString("Import_Card_Orientation_Title"),
            description: _localizer.GetString("Import_Card_Orientation_Desc"),
            iconKey: "CompassOutline",
            fileFilter: "Excel & CSV files (*.xlsx;*.xls;*.csv)|*.xlsx;*.xls;*.csv")
        {
            IsEnabled = false,
            DisabledReason = _localizer.GetString("Import_Error_ORIENTATION_UNAVAILABLE")
        });

        ApplyCommitterAvailability();
        SelectedCard = Cards.FirstOrDefault();
    }

    private bool HasCommitter(ImportKind kind) => _pipeline.Committers.Any(c => c.Kind == kind);

    /// <summary>
    /// A card whose kind has no registered committer must not be selectable: previewing it would only end
    /// in IMPORT_UNAVAILABLE with no explanation.
    /// </summary>
    private void ApplyCommitterAvailability()
    {
        foreach (ImportTypeCardViewModel card in Cards)
        {
            if (!HasCommitter(card.Kind))
            {
                card.IsEnabled = false;
                card.DisabledReason ??= _localizer.GetString("Import_Error_IMPORT_UNAVAILABLE");
            }
        }
    }

    public async Task RefreshStateAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            SchoolIdentity identity = await _schoolIdentityStore.GetAsync(ct).ConfigureAwait(true);
            ActorContext actor = _actorProvider.Current;
            string? activeYear = await _schoolYearProvider.GetActiveAsync(ct).ConfigureAwait(true);

            Context = new ImportContext(
                SchoolYear: activeYear ?? string.Empty,
                InstitutionCode: identity.SchoolCode,
                CycleCode: actor.CycleCode,
                ActorUserId: actor.UserId,
                InstitutionName: identity.SchoolName);
            OnPropertyChanged(nameof(CanWrite));
            OnPropertyChanged(nameof(CanCommit));

            bool yearMissing = string.IsNullOrWhiteSpace(Context.SchoolYear);
            bool cycleMissing = string.IsNullOrWhiteSpace(Context.CycleCode);

            if (yearMissing || cycleMissing)
            {
                _destinationContextFailed = true;
                StatusKey = "Import_Failed";
                if (cycleMissing && !yearMissing)
                {
                    FailureMessage = _localizer.GetString("Import_Error_NO_USABLE_CYCLE");
                }
                else
                {
                    var details = ImportPipeline.DestinationUnavailableDetails(Context, _localizer.GetString);
                    FailureMessage = details.Count > 0 ? details[0] : _localizer.GetString("Import_Error_DESTINATION_CONTEXT_UNAVAILABLE");
                }

                foreach (var card in Cards)
                {
                    card.IsEnabled = false;
                    card.DisabledReason = FailureMessage;
                }

                // Load recent audit entries for imports even if destination is unavailable
                RecentImports.Clear();
                var auditLogs = await _auditReader.ListAsync(entityType: "Student", pageSize: 15, cancellationToken: ct).ConfigureAwait(true);
                foreach (var log in auditLogs)
                {
                    RecentImports.Add(log);
                }
                return;
            }

            if (_destinationContextFailed)
            {
                _destinationContextFailed = false;
                StatusKey = "Import_Idle";
                FailureMessage = null;
            }

            int studentCount = await _studentRepo.CountTotalAsync(Context.SchoolYear, Context.CycleCode, ct).ConfigureAwait(true);

            var studentCard = Cards.FirstOrDefault(c => c.Kind == ImportKind.MassarStudents);
            if (studentCard is not null)
            {
                studentCard.RecordCount = studentCount;
                studentCard.Status = studentCount > 0 ? ImportCardStatus.Imported : ImportCardStatus.NotImported;
                studentCard.IsEnabled = true;
                studentCard.DisabledReason = null;
            }

            // Prerequisites update
            foreach (ImportKind dependent in new[] { ImportKind.Grades, ImportKind.Absences, ImportKind.StudentStatus })
            {
                var card = Cards.FirstOrDefault(c => c.Kind == dependent);
                if (card is not null)
                {
                    card.IsEnabled = studentCount > 0;
                    card.DisabledReason = studentCount == 0 ? _localizer.GetString("Import_Error_STUDENTS_REQUIRED") : null;
                }
            }

            ApplyCommitterAvailability();

            // Load recent audit entries for imports
            RecentImports.Clear();
            var logs = await _auditReader.ListAsync(entityType: "Student", pageSize: 15, cancellationToken: ct).ConfigureAwait(true);
            foreach (var log in logs)
            {
                RecentImports.Add(log);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Fail closed: leave the context empty (preview/commit report DESTINATION_CONTEXT_UNAVAILABLE)
            // and tell the user instead of hiding the problem.
            StatusKey = "Import_Failed";
            FailureMessage = _localizer.GetString("Import_Error_DESTINATION_CONTEXT_UNAVAILABLE");
        }
    }

    private void PickFile()
    {
        var dlg = new OpenFileDialog
        {
            Filter = SelectedCard?.FileFilter ?? "All files (*.*)|*.*",
            Multiselect = false
        };

        if (dlg.ShowDialog() == true)
        {
            FilePath = dlg.FileName;
            _previewCommand.Execute(null);
        }
    }

    public void HandleFileDrop(string[] files)
    {
        if (files is not null && files.Length > 0 && SelectedCard?.IsEnabled == true)
        {
            FilePath = files[0];
            _previewCommand.Execute(null);
        }
    }

    public async Task PreviewAsync(CancellationToken ct)
    {
        if (SelectedCard is null || string.IsNullOrWhiteSpace(FilePath))
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        IsStaleFileWarningVisible = false;
        AcknowledgeStaleFile = false;
        FailureMessage = null;

        try
        {
            if (File.Exists(FilePath))
            {
                _previewedFileMtime = File.GetLastWriteTimeUtc(FilePath);
            }

            ImportPreview preview = await _pipeline.PreviewWithRowsAsync(SelectedCard.Kind, FilePath, Context, ct)
                .ConfigureAwait(true);
            var review = preview.Review;
            var failure = preview.Failure;
            _keptRows = preview.Rows;
            Review = review;
            Rejects.Clear();
            FilteredRejects.Clear();
            UnmappableCodes.Clear();

            if (review is not null)
            {
                foreach (var r in review.Rejects)
                {
                    Rejects.Add(r);
                }

                foreach (var w in review.Warnings)
                {
                    if (w.Code == "STALE_FILE")
                    {
                        IsStaleFileWarningVisible = true;
                        StaleFileWarningMessage = w.Detail ?? _localizer.GetString("Import_StaleFile_Warning");
                    }
                }

                foreach (string c in review.UnmappableCodes)
                {
                    UnmappableCodes.Add(c);
                }

                ApplyRejectFilter();

                StatusKey = review.CanCommit ? "Import_ReviewReady" : "Import_ReviewBlocked";
                FailureMessage = null;
            }
            else if (failure is not null)
            {
                _keptRows = Array.Empty<ImportRow>();
                StatusKey = "Import_Failed";
                FailureMessage = _localizer.GetString(ImportErrorCodes.MessageKey(failure.Code));
                if (failure.Details.Count > 0)
                {
                    FailureMessage += "\n" + string.Join("\n", failure.Details);
                }
            }
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind != ErrorKind.Cancelled)
            {
                StatusKey = "Import_Failed";
                FailureMessage = error.Message;
            }
        }
        finally
        {
            OnPropertyChanged(nameof(CanCommit));
        }
    }

    public async Task CommitAsync(CancellationToken ct)
    {
        if (SelectedCard is null || Review is null || !CanCommitCore)
        {
            return;
        }

        // Verify file unchanged since preview (D3)
        if (File.Exists(FilePath) && _previewedFileMtime.HasValue)
        {
            DateTime currentMtime = File.GetLastWriteTimeUtc(FilePath);
            if (currentMtime != _previewedFileMtime.Value)
            {
                FailureMessage = "تم تعديل الملف بعد المعاينة! يرجى إعادة المعاينة قبل الاعتماد.";
                StatusKey = "Import_Failed";
                return;
            }
        }

        using IDisposable busy = BeginBusy();
        try
        {
            // Filter valid rows from kept rows
            var invalidRowNumbers = new HashSet<int>(Review.Rejects.Where(r => r.RowNumber > 0).Select(r => r.RowNumber));
            var validRowsToCommit = _keptRows.Where(r => !invalidRowNumbers.Contains(r.RowNumber)).ToList();

            var (result, failure) = await _pipeline.CommitAsync(
                SelectedCard.Kind, validRowsToCommit, Review, Context, ct).ConfigureAwait(true);

            if (result is not null)
            {
                StatusKey = "Import_Committed";
                FailureMessage = null;
                _prompts.Toast(_localizer.GetString("Import_Committed"));

                // Refresh counts and card states
                await RefreshStateAsync(ct).ConfigureAwait(true);

                // Phase C.2: Check for departed students if MassarStudents was committed
                if (SelectedCard.Kind == ImportKind.MassarStudents)
                {
                    await CheckDepartedStudentsAsync(_keptRows, ct).ConfigureAwait(true);
                }
            }
            else if (failure is not null)
            {
                StatusKey = "Import_Failed";
                FailureMessage = _localizer.GetString(ImportErrorCodes.MessageKey(failure.Code));
                if (failure.Details.Count > 0)
                {
                    FailureMessage += "\n" + string.Join("\n", failure.Details);
                }

                _prompts.Toast(FailureMessage, isError: true);
            }
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind != ErrorKind.Cancelled)
            {
                StatusKey = "Import_Failed";
                FailureMessage = error.Message;
                _prompts.Toast(error.Message, isError: true);
            }
        }
        finally
        {
            OnPropertyChanged(nameof(CanCommit));
        }
    }

    private async Task CheckDepartedStudentsAsync(IReadOnlyList<ImportRow> importedRows, CancellationToken ct)
    {
        DepartedStudents.Clear();

        var existingActive = await _studentRepo.GetActiveCodesAsync(Context.SchoolYear, Context.CycleCode, ct)
            .ConfigureAwait(true);

        // importedRows = every row of the file (rejected ones included); see DepartedStudentsDetector.
        foreach (var student in DepartedStudentsDetector.Find(importedRows, existingActive))
        {
            DepartedStudents.Add(new DepartedStudentItem(
                id: student.Id,
                code: student.Code,
                fullName: student.FullName,
                section: student.Section));
        }

        OnPropertyChanged(nameof(HasDepartedStudents));
    }

    private async Task ApplyDepartedStatusAsync(CancellationToken ct)
    {
        if (!EnsureCanWrite())
        {
            return;
        }

        var itemsToUpdate = DepartedStudents
            .Where(d => d.IsSelected)
            .Select(d => (StudentId: d.Id, Status: d.SelectedStatus))
            .ToList();

        if (itemsToUpdate.Count > 0)
        {
            using IDisposable busy = BeginBusy();
            int count = await _studentRepo.UpdateStatusBulkAsync(itemsToUpdate, Context.CycleCode, ct)
                .ConfigureAwait(true);
            _prompts.Toast($"تم تحديث وضعية {count} تلميذ بنجاح.");
            DepartedStudents.Clear();
            OnPropertyChanged(nameof(HasDepartedStudents));
            await RefreshStateAsync(ct).ConfigureAwait(true);
        }
    }

    private bool EnsureCanWrite()
    {
        if (CanWrite)
        {
            return true;
        }

        FailureMessage = _localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.Forbidden));
        _prompts.Toast(FailureMessage, isError: true);
        return false;
    }

    private void SkipDeparted()
    {
        DepartedStudents.Clear();
        OnPropertyChanged(nameof(HasDepartedStudents));
    }

    private async Task ClearDataAsync(CancellationToken ct)
    {
        if (SelectedCard is null || !EnsureCanWrite())
        {
            return;
        }

        string title = _localizer.GetString("Import_Clear_ConfirmTitle");
        string message = _localizer.GetString("Import_Clear_ConfirmMessage", SelectedCard.Title);

        bool confirmed = await _prompts.ConfirmAsync(title, message, ct).ConfigureAwait(true);
        if (!confirmed)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        if (SelectedCard.Kind == ImportKind.MassarStudents)
        {
            int deleted = await _studentYearClear.DeleteByYearAsync(Context.SchoolYear, ct).ConfigureAwait(true);
            _prompts.Toast($"تم حذف بيانات {deleted} تلميذ بنجاح.");
        }

        await RefreshStateAsync(ct).ConfigureAwait(true);
        Review = null;
        Rejects.Clear();
        FilteredRejects.Clear();
    }

    private void ApplyRejectFilter()
    {
        FilteredRejects.Clear();
        string filter = RejectFilter.Trim();
        foreach (var r in Rejects)
        {
            if (string.IsNullOrEmpty(filter) ||
                r.Code.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                (r.Detail is not null && r.Detail.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            {
                FilteredRejects.Add(r);
            }
        }
    }

    internal Func<string?>? SaveFilePicker { get; set; }

    private void ExportReport()
    {
        if (Review is null)
        {
            return;
        }

        string? fileName = SaveFilePicker is not null
            ? SaveFilePicker()
            : PromptSaveFilePath();

        if (!string.IsNullOrEmpty(fileName))
        {
            var sb = new StringBuilder();
            sb.AppendLine("رقم الصف,رمز الخطأ,التفاصيل");
            foreach (var r in Review.Rejects)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"{r.RowNumber},\"{r.Code}\",\"{r.Detail?.Replace("\"", "\"\"")}\"");
            }
            File.WriteAllText(fileName, sb.ToString(), Encoding.UTF8);
            _prompts.Toast("تم حفظ التقرير بنجاح.");
        }
    }

    private static string? PromptSaveFilePath()
    {
        var sfd = new SaveFileDialog
        {
            FileName = string.Create(CultureInfo.InvariantCulture, $"تقرير_استيراد_{DateTime.Now:yyyyMMdd_HHmm}.csv"),
            Filter = "CSV files (*.csv)|*.csv"
        };
        return sfd.ShowDialog() == true ? sfd.FileName : null;
    }

    private void CopyReport()
    {
        if (Review is null)
        {
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"ملف الاستيراد: {Review.FileName}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"إجمالي الصفوف: {Review.TotalRows}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"الصفوف الصالحة: {Review.ValidRows}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"الصفوف المرفوضة: {Review.Rejects.Count}");
        sb.AppendLine();
        sb.AppendLine("الأخطاء والصفوف المرفوضة:");
        foreach (var r in Review.Rejects)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"الصف {r.RowNumber}: [{r.Code}] {r.Detail}");
        }

        try
        {
            Clipboard.SetText(sb.ToString());
            _prompts.Toast("تم نسخ ملخص التقرير للحافظة.");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Clipboard can be locked by another process; never crash the page.
            _prompts.Toast("تعذر النسخ إلى الحافظة. حاول مرة أخرى.");
        }
    }
}
