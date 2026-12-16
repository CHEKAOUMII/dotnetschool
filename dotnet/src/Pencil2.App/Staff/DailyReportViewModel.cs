// M6 staff section: staff-daily-report view-model (rebuild plan §6.5, old plan §5.6).
// Institutional Daily Report covering Teachers, Students, Activities, and Visits in a
// 2-column at-a-glance layout without hidden tabs or redundant tables.
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.InputProtection;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;

namespace Pencil2.App.Staff;

/// <summary>One autocomplete row with its Arabic entity label.</summary>
public sealed record MentionSuggestion(MentionCandidate Candidate, string Display, string TypeLabel);

/// <summary>Grid projections so the XAML needs no list-joining converters.</summary>
public sealed record AbsenceRowView(
    DailyReportAbsenceRow Source,
    string SubjectText,
    string ScheduleText,
    string ReasonText,
    string SectionsText,
    string NotesText,
    string ImpactedSessionsText = "—",
    string LostHoursText = "0 س",
    string StatusLabel = "مُدرجة للتعويض",
    bool IsPersisted = false);

public sealed record SessionRowView(
    DailyReportSessionRow Source,
    string TimeText,
    string SubjectText,
    string StatusLabel,
    bool IsPersisted);

public sealed record HoursRowView(DailyReportSectionHours Source, string HoursText, string TeachersText);

public sealed record CompensatedSessionRowView(
    DailyReportCompensatedSessionRow Source,
    string AbsenceDateText,
    string SlotAndTimeText,
    string SubjectText);

public sealed record StudentSectionRowView(
    DailyReportStudentSectionRow Source,
    string UnjustifiedText,
    string JustifiedText,
    string HighlightsText);

public sealed record TagRowView(
    DailyReportTagRow Source,
    string EventText,
    string TitleText,
    string NoteText,
    string MentionsText,
    string Icon = "📌");

public sealed partial class DailyReportViewModel : PageViewModel, IPageActivation, IDisposable, IProtectedPage
{
    public const int DebounceMs = 200;

    private readonly IDailyReportService _service;
    private readonly ITagNoteService _tagNotes;
    private readonly IMentionIndex _mentions;
    private readonly IDailyReportPrintService _printer;
    private readonly ILocalizer _localizer;
    private readonly IUserPrompts _prompts;
    private readonly IMessageService? _messages;
    private readonly IActorProvider _actor;
    private readonly ISchoolIdentityStore? _identityStore;
    private readonly TimeProvider _clock;
    private readonly Debouncer _loadDebouncer;
    private readonly Debouncer _mentionDebouncer;

    private readonly IAsyncRelayCommand _refreshCommand;
    private readonly IAsyncRelayCommand _printCommand;
    private readonly IAsyncRelayCommand _saveNoteCommand;
    private readonly IRelayCommand _cancelNoteCommand;
    private readonly IAsyncRelayCommand<DailyReportTagRow> _editNoteCommand;
    private readonly IAsyncRelayCommand<DailyReportTagRow> _deleteNoteCommand;
    private readonly IRelayCommand<MentionSuggestion> _insertMentionCommand;
    private readonly IRelayCommand _previousDayCommand;
    private readonly IRelayCommand _nextDayCommand;
    private readonly IRelayCommand _todayCommand;
    private readonly IRelayCommand<string> _openQuickNoteCommand;

    private bool _isActivated;
    private string _reportDate = string.Empty;
    private bool _administrative;
    private bool _showSeal;
    private string? _errorMessage;
    private DailyReportDto? _report;
    private IReadOnlyList<DailyReportTagRow> _tags = [];
    private bool _hasTimetableData = true;

    private string _selectedTagKey = SystemTagTypes.All[0].Key;
    private string _noteEventTime = string.Empty;
    private string _noteTitle = string.Empty;
    private string _noteText = string.Empty;
    private string? _editingNoteGroup;
    private bool _isNoteEditorOpen;
    private string? _noteError;
    private IReadOnlyList<MentionSuggestion> _mentionSuggestions = [];
    private readonly IReadOnlyList<SystemTagType> _tagTypeOptions = SystemTagTypes.All;

    public DailyReportViewModel(
        IDailyReportService service,
        ITagNoteService tagNotes,
        IMentionIndex mentions,
        IDailyReportPrintService printer,
        ICommandErrorSink errors,
        ILocalizer localizer,
        IUserPrompts prompts,
        IActorProvider actor,
        TimeProvider? timeProvider = null,
        ISchoolIdentityStore? identityStore = null,
        IMessageService? messages = null,
        PilotSessionState? pilotSession = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(tagNotes);
        ArgumentNullException.ThrowIfNull(mentions);
        ArgumentNullException.ThrowIfNull(printer);
        ArgumentNullException.ThrowIfNull(localizer);
        ArgumentNullException.ThrowIfNull(prompts);
        ArgumentNullException.ThrowIfNull(actor);

        _service = service;
        _tagNotes = tagNotes;
        _mentions = mentions;
        _printer = printer;
        _localizer = localizer;
        _prompts = prompts;
        _messages = messages;
        _draftPilot = pilotSession;
        _actor = actor;
        _identityStore = identityStore;
        _clock = timeProvider ?? TimeProvider.System;
        _loadDebouncer = new Debouncer(TimeSpan.FromMilliseconds(DebounceMs), errors.Report, timeProvider);
        _mentionDebouncer = new Debouncer(TimeSpan.FromMilliseconds(DebounceMs), errors.Report, timeProvider);

        _refreshCommand = GuardedCommand(ct => LoadAsync(ct), () => !IsBusy);
        RefreshCommand = _refreshCommand;
        _printCommand = GuardedCommand(ct => PrintAsync(ct), () => !IsBusy && CanPrint);
        PrintCommand = _printCommand;
        _saveNoteCommand = GuardedCommand(ct => SaveNoteAsync(ct), () => !IsBusy && CanUseNote);
        SaveNoteCommand = _saveNoteCommand;
        _cancelNoteCommand = GuardedCommand(async ct =>
        {
            if (await MayReplaceNoteAsync(ct)) { ResetNote(); }
        }, () => !IsBusy);
        CancelNoteCommand = _cancelNoteCommand;
        _editNoteCommand = GuardedCommand<DailyReportTagRow>(
            (row, ct) => EditNoteAsync(row, ct), row => !IsBusy && CanUseNote && row is not null);
        EditNoteCommand = _editNoteCommand;
        _deleteNoteCommand = GuardedCommand<DailyReportTagRow>(
            (row, ct) => DeleteNoteAsync(row, ct), row => !IsBusy && CanWrite && row is not null);
        DeleteNoteCommand = _deleteNoteCommand;
        _insertMentionCommand = GuardedSyncCommand<MentionSuggestion>(InsertMention);
        InsertMentionCommand = _insertMentionCommand;
        _previousDayCommand = GuardedSyncCommand(() => ShiftDate(-1), () => !IsBusy);
        PreviousDayCommand = _previousDayCommand;
        _nextDayCommand = GuardedSyncCommand(() => ShiftDate(1), () => !IsBusy);
        NextDayCommand = _nextDayCommand;
        _todayCommand = GuardedSyncCommand(() => ReportDate = TodayText(), () => !IsBusy);
        TodayCommand = _todayCommand;
        _openQuickNoteCommand = GuardedSyncCommand<string>(OpenQuickNote, _ => !IsBusy && CanUseNote);
        OpenQuickNoteCommand = _openQuickNoteCommand;

        _reportDate = TodayText();
    }

    internal Task LoadDebouncePending => _loadDebouncer.Pending;

    internal Task MentionDebouncePending => _mentionDebouncer.Pending;

    // ── Controls ──

    public string ReportDate
    {
        get => _reportDate;
        set
        {
            if (IsDirty && value != _reportDate)
            {
                NoteError = _localizer.CurrentCulture.TwoLetterISOLanguageName == "fr"
                    ? "Enregistrez ou annulez la note avant de changer de date."
                    : "احفظ الملاحظة أو ألغها قبل تغيير التاريخ.";
                OnPropertyChanged(nameof(ReportDate));
                OnPropertyChanged(nameof(SelectedDate));
                return;
            }
            if (SetProperty(ref _reportDate, value ?? string.Empty))
            {
                CloseNoteDraft();
                OnPropertyChanged(nameof(SelectedDate));
                if (_isActivated)
                {
                    TriggerLoad();
                }
            }
        }
    }

    /// <summary>DateTime projection for WPF DatePicker two-way binding.</summary>
    public DateTime? SelectedDate
    {
        get => TryParseDate(_reportDate, out DateOnly day)
            ? day.ToDateTime(TimeOnly.MinValue)
            : null;
        set
        {
            if (value.HasValue)
            {
                ReportDate = DateOnly.FromDateTime(value.Value)
                    .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>Legacy reportContext.administrative: skips compensation seeding and counts.</summary>
    public bool IsAdministrative
    {
        get => _administrative;
        set
        {
            if (SetProperty(ref _administrative, value) && _isActivated)
            {
                TriggerLoad();
            }
        }
    }

    public string SchoolYear => Report?.SchoolYear ?? string.Empty;

    public string ContextLabel
    {
        get
        {
            string cycle = _actor.Current.CycleCode?.Trim() ?? string.Empty;
            return cycle.Length == 0
                ? _localizer.GetString("DailyReport.ActiveCycle")
                : DailyReportService.FormatCycleLabel(cycle);
        }
    }

    public bool CanWrite => AccessPolicy.IsAllowed(_actor.Current, Capability.StaffWrite);

    public bool CanPrint => Report is not null
        && (Absences.Count + Tardiness.Count + Tags.Count + HoursBySection.Count + AbsentStudents + CompensatedTodayCount) > 0;

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool HasTimetableData
    {
        get => _hasTimetableData;
        private set
        {
            if (SetProperty(ref _hasTimetableData, value))
            {
                OnPropertyChanged(nameof(ShowNoTimetable));
            }
        }
    }

    public bool ShowNoTimetable => !HasTimetableData && Report is not null;

    public string NoTimetableText => _localizer.GetString("Staff.NoTimetable");

    // ── Report state ──

    public DailyReportDto? Report
    {
        get => _report;
        private set
        {
            if (SetProperty(ref _report, value))
            {
                OnPropertyChanged(nameof(SchoolYear));
                OnPropertyChanged(nameof(AbsentTeachers));
                OnPropertyChanged(nameof(Lates));
                OnPropertyChanged(nameof(AffectedSections));
                OnPropertyChanged(nameof(LostHours));
                OnPropertyChanged(nameof(CompensatedText));
                OnPropertyChanged(nameof(CompensatedTodayCount));
                OnPropertyChanged(nameof(CompensationSummaryText));
                OnPropertyChanged(nameof(Absences));
                OnPropertyChanged(nameof(Sessions));
                OnPropertyChanged(nameof(Tardiness));
                OnPropertyChanged(nameof(HoursBySection));
                OnPropertyChanged(nameof(AbsenceRows));
                OnPropertyChanged(nameof(SessionRows));
                OnPropertyChanged(nameof(HoursRows));
                OnPropertyChanged(nameof(CompensatedTodayRows));
                OnPropertyChanged(nameof(HasAbsences));
                OnPropertyChanged(nameof(HasNoAbsences));
                OnPropertyChanged(nameof(HasTardiness));
                OnPropertyChanged(nameof(HasNoTardiness));
                OnPropertyChanged(nameof(HasCompensatedToday));
                OnPropertyChanged(nameof(AbsentStudents));
                OnPropertyChanged(nameof(StudentUnjustifiedHours));
                OnPropertyChanged(nameof(StudentJustifiedHours));
                OnPropertyChanged(nameof(StudentHoursSummaryText));
                OnPropertyChanged(nameof(StudentSectionRows));
                OnPropertyChanged(nameof(HasStudentAbsences));
                OnPropertyChanged(nameof(HasNoStudentAbsences));
                OnPropertyChanged(nameof(ShowNoTimetable));
                OnPropertyChanged(nameof(HasNoData));
                OnPropertyChanged(nameof(CanPrint));
                OnPropertyChanged(nameof(CompensationPersistence));
                OnPropertyChanged(nameof(HasCompensationPersistence));
                OnPropertyChanged(nameof(CompensationPersistenceText));
            }
        }
    }

    public int AbsentTeachers => Report?.AbsentTeachers ?? 0;

    public int Lates => Report?.Lates ?? 0;

    public int AffectedSections => Report?.AffectedSections ?? 0;

    public double LostHours => Report?.LostHours ?? 0;

    public string CompensatedText
    {
        get
        {
            int total = Report?.CompensatedTotal ?? 0;
            return total == 0 ? "0" : $"{Report?.CompensatedDone ?? 0}/{total}";
        }
    }

    public int CompensatedTodayCount => (Report?.CompensatedToday ?? []).Count;

    public string CompensationSummaryText =>
        $"منجز اليوم: {CompensatedTodayCount} · ضائع: {LostHours:0}";

    /// <summary>Typed outcome of the report's compensation auto-seed (seeded / skipped / failed).</summary>
    public DailyReportCompensationPersistence? CompensationPersistence => Report?.CompensationPersistence;

    public bool HasCompensationPersistence => CompensationPersistence is not null;

    /// <summary>Header chip text describing the compensation persistence outcome of the loaded report.</summary>
    public string CompensationPersistenceText
    {
        get
        {
            DailyReportCompensationPersistence? persistence = CompensationPersistence;
            return persistence?.Status switch
            {
                DailyReportPersistenceStatus.Seeded => _localizer.GetString(
                    "DailyReport.PersistenceSeeded", persistence.Inserted, persistence.Ignored),
                DailyReportPersistenceStatus.Skipped => _localizer.GetString("DailyReport.PersistenceSkipped"),
                DailyReportPersistenceStatus.Failed => _localizer.GetString("DailyReport.PersistenceFailed"),
                _ => string.Empty,
            };
        }
    }

    public int AbsentStudents => Report?.AbsentStudents ?? 0;

    public double StudentUnjustifiedHours => Report?.StudentUnjustifiedHours ?? 0;

    public double StudentJustifiedHours => Report?.StudentJustifiedHours ?? 0;

    public string StudentHoursSummaryText =>
        $"غير مبرر: {StudentUnjustifiedHours:0.#} س · مبرر: {StudentJustifiedHours:0.#} س";

    public IReadOnlyList<DailyReportAbsenceRow> Absences => Report?.Absences ?? [];

    public IReadOnlyList<DailyReportSessionRow> Sessions => Report?.SessionsNeedingCompensation ?? [];

    public IReadOnlyList<DailyReportTardinessRow> Tardiness => Report?.Tardiness ?? [];

    public IReadOnlyList<DailyReportSectionHours> HoursBySection => Report?.HoursBySection ?? [];

    public bool HasAbsences => Absences.Count > 0;

    public bool HasNoAbsences => !HasAbsences;

    public bool HasTardiness => Tardiness.Count > 0;

    public bool HasNoTardiness => !HasTardiness;

    public bool HasCompensatedToday => CompensatedTodayRows.Count > 0;

    public bool HasStudentAbsences => StudentSectionRows.Count > 0;

    public bool HasNoStudentAbsences => !HasStudentAbsences;

    public IReadOnlyList<AbsenceRowView> AbsenceRows => Absences
        .Select(row =>
        {
            List<DailyReportSessionRow> teacherSessions = Sessions
                .Where(s => string.Equals(s.TeacherName, row.TeacherName, StringComparison.Ordinal))
                .ToList();
            string impactedSummary = teacherSessions.Count > 0
                ? string.Join(" · ", teacherSessions.Select(s => $"{s.PeriodSlot} ({s.Section})"))
                : (row.AffectedSections.Count > 0 ? Join(row.AffectedSections) : "—");
            string lostHoursText = $"{teacherSessions.Count} س";
            bool anyPersisted = teacherSessions.Any(s => s.Persisted);
            string statusLabel = IsAdministrative
                ? "سياق إداري"
                : (anyPersisted
                    ? _localizer.GetString("DailyReport.SessionQueued")
                    : (teacherSessions.Count == 0 ? "بدون حصص" : _localizer.GetString("DailyReport.SessionNotPersisted")));

            return new AbsenceRowView(
                row,
                string.IsNullOrWhiteSpace(row.Subject) ? "—" : row.Subject,
                Join(row.ScheduleBlocks),
                row.Reason ?? "—",
                Join(row.AffectedSections),
                row.Notes ?? string.Empty,
                impactedSummary,
                lostHoursText,
                statusLabel,
                anyPersisted);
        })
        .ToList();

    public IReadOnlyList<SessionRowView> SessionRows => Sessions
        .Select(row => new SessionRowView(
            row,
            row.PeriodTime ?? row.PeriodSlot,
            string.IsNullOrWhiteSpace(row.Subject) ? "—" : row.Subject,
            row.Persisted
                ? _localizer.GetString("DailyReport.SessionPersisted")
                : _localizer.GetString("DailyReport.SessionNotPersisted"),
            row.Persisted))
        .ToList();

    public IReadOnlyList<HoursRowView> HoursRows => HoursBySection
        .Select(row => new HoursRowView(row, $"{row.Hours:0}", Join(row.AbsentTeachers)))
        .ToList();

    public IReadOnlyList<CompensatedSessionRowView> CompensatedTodayRows => (Report?.CompensatedToday ?? [])
        .Select(row => new CompensatedSessionRowView(
            row,
            row.AbsenceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            string.IsNullOrWhiteSpace(row.PeriodTime) ? row.PeriodSlot : $"{row.PeriodSlot} ({row.PeriodTime})",
            string.IsNullOrWhiteSpace(row.Subject) ? "—" : row.Subject))
        .ToList();

    public IReadOnlyList<StudentSectionRowView> StudentSectionRows => (Report?.StudentSections ?? [])
        .Select(row =>
        {
            List<string> highlights = [];
            if (row.UnheldSlots.Count > 0)
            {
                highlights.Add($"حصص غير منجزة: {string.Join("، ", row.UnheldSlots)}");
            }

            if (row.FullDayStudents.Count > 0)
            {
                highlights.Add($"يوم كامل: {string.Join("، ", row.FullDayStudents)}");
            }

            return new StudentSectionRowView(
                row,
                $"{row.UnjustifiedHours:0.#} س",
                $"{row.JustifiedHours:0.#} س",
                highlights.Count == 0 ? "—" : string.Join(" | ", highlights));
        })
        .ToList();

    public bool HasNoData => Report is not null
        && Absences.Count == 0
        && Tardiness.Count == 0
        && HoursBySection.Count == 0
        && AbsentStudents == 0;

    // ── Day log (tags) ──

    public IReadOnlyList<DailyReportTagRow> Tags
    {
        get => _tags;
        private set
        {
            if (SetProperty(ref _tags, value))
            {
                OnPropertyChanged(nameof(HasTags));
                OnPropertyChanged(nameof(HasNoTags));
                OnPropertyChanged(nameof(TagsCount));
                OnPropertyChanged(nameof(TagRows));
                OnPropertyChanged(nameof(CanPrint));
            }
        }
    }

    public bool HasTags => Tags.Count > 0;

    public bool HasNoTags => !HasTags;

    public int TagsCount => Tags.Count;

    public IReadOnlyList<TagRowView> TagRows => Tags
        .Select(row => new TagRowView(
            row,
            row.EventTime ?? "—",
            row.Title ?? "—",
            row.NoteText ?? string.Empty,
            Join(row.Mentions),
            SystemTagTypes.Find(row.TagKey)?.Icon ?? "📌"))
        .ToList();

    public IReadOnlyList<SystemTagType> TagTypeOptions => _tagTypeOptions;

    public IReadOnlyList<MentionSuggestion> MentionSuggestions
    {
        get => _mentionSuggestions;
        private set
        {
            if (SetProperty(ref _mentionSuggestions, value))
            {
                OnPropertyChanged(nameof(HasMentionSuggestions));
            }
        }
    }

    public bool HasMentionSuggestions => MentionSuggestions.Count > 0;

    public bool IsNoteEditorOpen
    {
        get => _isNoteEditorOpen;
        set => SetProperty(ref _isNoteEditorOpen, value);
    }

    public string SelectedTagKey
    {
        get => _selectedTagKey;
        set
        {
            string key = SystemTagTypes.Find(value) is null ? _selectedTagKey : value;
            if (SetProperty(ref _selectedTagKey, key))
            {
                OnPropertyChanged(nameof(TagDetailLabel));
                OnPropertyChanged(nameof(TagDetailPlaceholder));
                NoteEdited();
            }
        }
    }

    public string TagDetailLabel => SystemTagTypes.Detail(SelectedTagKey).Label;

    public string TagDetailPlaceholder => SystemTagTypes.Detail(SelectedTagKey).Placeholder;

    public string NoteEventTime
    {
        get => _noteEventTime;
        set
        {
            if (SetProperty(ref _noteEventTime, value ?? string.Empty))
            {
                NoteEdited();
            }
        }
    }

    public string NoteTitle
    {
        get => _noteTitle;
        set
        {
            if (SetProperty(ref _noteTitle, value ?? string.Empty))
            {
                NoteEdited();
            }
        }
    }

    public string NoteText
    {
        get => _noteText;
        set
        {
            if (SetProperty(ref _noteText, value ?? string.Empty))
            {
                NoteEdited();
                TriggerMentionSuggestions();
            }
        }
    }

    public string? EditingNoteGroup
    {
        get => _editingNoteGroup;
        private set
        {
            if (SetProperty(ref _editingNoteGroup, value))
            {
                OnPropertyChanged(nameof(IsEditingNote));
                OnPropertyChanged(nameof(NoteFormTitle));
            }
        }
    }

    public bool IsEditingNote => EditingNoteGroup is not null;

    public string NoteFormTitle => IsEditingNote
        ? _localizer.GetString("DailyReport.EditNoteTitle")
        : _localizer.GetString("DailyReport.AddNoteTitle");

    public string? NoteError
    {
        get => _noteError;
        private set
        {
            if (SetProperty(ref _noteError, value))
            {
                OnPropertyChanged(nameof(HasNoteError));
            }
        }
    }

    public bool HasNoteError => !string.IsNullOrEmpty(NoteError);

    // ── Commands ──

    public IRelayCommand RefreshCommand { get; }
    public IRelayCommand PrintCommand { get; }
    public IRelayCommand SaveNoteCommand { get; }
    public IRelayCommand CancelNoteCommand { get; }
    public IRelayCommand<DailyReportTagRow> EditNoteCommand { get; }
    public IRelayCommand<DailyReportTagRow> DeleteNoteCommand { get; }
    public IRelayCommand<MentionSuggestion> InsertMentionCommand { get; }
    public IRelayCommand PreviousDayCommand { get; }
    public IRelayCommand NextDayCommand { get; }
    public IRelayCommand TodayCommand { get; }
    public IRelayCommand<string> OpenQuickNoteCommand { get; }

    // ── Lifecycle ──

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        _isActivated = true;
        await LoadAsync(ct).ConfigureAwait(true);
    }

    public async Task RefreshAsync(CancellationToken ct = default) =>
        await LoadAsync(ct).ConfigureAwait(true);

    public override void Dispose()
    {
        CloseNoteDraft();
        _loadDebouncer.Dispose();
        _mentionDebouncer.Dispose();
        base.Dispose();
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsBusy) or nameof(CanWrite) or nameof(CanUseNote))
        {
            OnPropertyChanged(nameof(CanEditNote));
        }
        if (e.PropertyName is null
            or nameof(CanUseNote)
            or nameof(IsBusy)
            or nameof(CanWrite)
            or nameof(CanPrint)
            or nameof(IsEditingNote))
        {
            _refreshCommand.NotifyCanExecuteChanged();
            _printCommand.NotifyCanExecuteChanged();
            _saveNoteCommand.NotifyCanExecuteChanged();
            _cancelNoteCommand.NotifyCanExecuteChanged();
            _editNoteCommand.NotifyCanExecuteChanged();
            _deleteNoteCommand.NotifyCanExecuteChanged();
            _previousDayCommand.NotifyCanExecuteChanged();
            _nextDayCommand.NotifyCanExecuteChanged();
            _todayCommand.NotifyCanExecuteChanged();
            _openQuickNoteCommand.NotifyCanExecuteChanged();
        }
    }

    // ── Loading ──

    private void ShiftDate(int days)
    {
        DateOnly current = ParseDateOrDefault();
        ReportDate = current.AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private void OpenQuickNote(string? tagKey)
    {
        if (!CanUseNote)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(tagKey) && SystemTagTypes.Find(tagKey) is not null)
        {
            SelectedTagKey = tagKey;
        }

        if (string.IsNullOrWhiteSpace(NoteEventTime))
        {
            NoteEventTime = _clock.GetLocalNow().ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        IsNoteEditorOpen = true;
    }

    private void TriggerLoad()
    {
        _loadDebouncer.Debounce(async ct =>
        {
            using IDisposable busy = BeginBusy();
            await LoadAsync(ct).ConfigureAwait(true);
        });
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        if (!TryParseDate(ReportDate, out DateOnly day))
        {
            ErrorMessage = _localizer.GetString("DailyReport.InvalidDate");
            return;
        }

        try
        {
            bool administrative = IsAdministrative;
            DailyReportDto report = await _service.BuildAsync(day, administrative, ct).ConfigureAwait(true);
            if (ct.IsCancellationRequested || administrative != IsAdministrative
                || !TryParseDate(ReportDate, out DateOnly current) || current != day) { return; }
            Report = report;
            HasTimetableData = report.HasTimetableData;
            Tags = report.Tags;
            ErrorMessage = null;
            if (!IsDirty)
            {
                ResetNote();
                await OpenNoteDraftAsync(report, ct);
            }
            OnPropertyChanged(nameof(ContextLabel));
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return;
            }

            ErrorMessage = error.Kind is ErrorKind.Expected or ErrorKind.Known
                ? error.Message
                : _localizer.GetString("DailyReport.LoadError") + error.ReferenceSuffix;
        }
    }

    public bool ShowSeal
    {
        get => _showSeal;
        set => SetProperty(ref _showSeal, value);
    }

    private async Task PrintAsync(CancellationToken ct)
    {
        DailyReportDto? report = Report;
        if (!CanPrint || report is null)
        {
            return;
        }

        try
        {
            DocumentBrandingSnapshot? branding = _identityStore is null
                ? null
                : DocumentBrandingSnapshot.FromIdentity(
                    await _identityStore.GetAsync(ct).ConfigureAwait(true),
                    documentSchoolYear: report.SchoolYear,
                    showSeal: ShowSeal);

            await _printer.PrintAsync(
                new DailyReportPrintRequest(report, ContextLabel, _clock.GetLocalNow().DateTime)
                {
                    Branding = branding,
                    ShowSeal = ShowSeal,
                },
                ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    // ── Tag note editor ──

    public void ResetNote()
    {
        EditingNoteGroup = null;
        _isNoteEditorOpen = false;
        _noteEventTime = string.Empty;
        _noteTitle = string.Empty;
        _noteText = string.Empty;
        _noteError = null;
        MentionSuggestions = [];
        OnPropertyChanged(nameof(IsNoteEditorOpen));
        OnPropertyChanged(nameof(NoteEventTime));
        OnPropertyChanged(nameof(NoteTitle));
        OnPropertyChanged(nameof(NoteText));
        OnPropertyChanged(nameof(NoteError));
        MarkClean();
    }

    private async Task SaveNoteAsync(CancellationToken ct)
    {
        if (!CanUseNote)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(NoteText) && string.IsNullOrWhiteSpace(NoteTitle))
        {
            NoteError = _localizer.GetString("DailyReport.NoteRequired");
            return;
        }

        NoteError = null;
        try
        {
            var submitted = (SelectedTagKey, NoteEventTime, NoteTitle, NoteText, EditingNoteGroup);
            var request = new TagNoteSaveRequest(
                ParseDateOrDefault(),
                SelectedTagKey,
                BlankToNull(NoteEventTime),
                BlankToNull(NoteTitle),
                NoteText.Trim());

            bool editing = IsEditingNote;
            if (editing)
            {
                await _tagNotes.UpdateAsync(EditingNoteGroup!, request, ct).ConfigureAwait(true);
            }
            else
            {
                if (!await SubmitNewNoteAsync(request, ct)) { return; }
            }

            if (submitted == (SelectedTagKey, NoteEventTime, NoteTitle, NoteText, EditingNoteGroup))
            {
                ResetNote();
            }
            _prompts.Toast(_localizer.GetString(
                editing ? "DailyReport.NoteUpdated" : "DailyReport.NoteSaved"));
            await LoadAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            UserError err = DescribeError(ex);
            if (err.Kind == ErrorKind.Cancelled)
            {
                return;
            }

            NoteError = err.Message;
        }
    }

    private async Task<bool> MayReplaceNoteAsync(CancellationToken ct)
    {
        if (!IsDirty) { return true; }
        bool french = _localizer.CurrentCulture.TwoLetterISOLanguageName == "fr";
        string title = french ? "Note modifiée" : "ملاحظة غير محفوظة";
        string message = french ? "Abandonner les modifications de cette note ?" : "هل تريد تجاهل تعديلات الملاحظة الحالية؟";
        if (_noteDraft?.Pending is not null)
        {
            message = french ? "Supprimer le brouillon ne révoque pas la note reçue par le serveur. Continuer ?"
                : "قد يكون الخادم قد حفظ الملاحظة. حذف المسودة لا يلغيها من السجل. هل تريد المتابعة؟";
        }
        var before = (SelectedTagKey, NoteEventTime, NoteTitle, NoteText, EditingNoteGroup);
        bool discard = _messages is not null
            ? (await _messages.ConfirmAsync(new(title, message, ConfirmType.Warning), ct)).Confirmed
            : await _prompts.ConfirmAsync(title, message, ct);
        return discard && !ct.IsCancellationRequested
            && before == (SelectedTagKey, NoteEventTime, NoteTitle, NoteText, EditingNoteGroup)
            && (IsEditingNote || _noteDraft is null || await _noteDraft.DiscardAsync());
    }

    private async Task EditNoteAsync(DailyReportTagRow? row, CancellationToken ct)
    {
        if (row is null || !CanUseNote || !await MayReplaceNoteAsync(ct))
        {
            return;
        }

        _selectedTagKey = SystemTagTypes.Find(row.TagKey)?.Key ?? SystemTagTypes.All[0].Key;
        _noteEventTime = row.EventTime ?? string.Empty;
        _noteTitle = row.Title ?? string.Empty;
        _noteText = row.NoteText ?? string.Empty;
        _noteError = null;
        MentionSuggestions = [];
        EditingNoteGroup = row.NoteGroup;
        _isNoteEditorOpen = true;
        OnPropertyChanged(nameof(IsNoteEditorOpen));
        OnPropertyChanged(nameof(SelectedTagKey));
        OnPropertyChanged(nameof(TagDetailLabel));
        OnPropertyChanged(nameof(TagDetailPlaceholder));
        OnPropertyChanged(nameof(NoteEventTime));
        OnPropertyChanged(nameof(NoteTitle));
        OnPropertyChanged(nameof(NoteText));
        OnPropertyChanged(nameof(NoteError));
        MarkClean();
    }

    private async Task DeleteNoteAsync(DailyReportTagRow? row, CancellationToken ct)
    {
        if (row is null || !CanWrite)
        {
            return;
        }

        string title = _localizer.GetString("DailyReport.DeleteNoteTitle");
        string message = _localizer.GetString("DailyReport.DeleteNoteMessage");
        bool confirmed = _messages is not null
            ? (await _messages.ConfirmAsync(
                new ConfirmRequest(title, message, ConfirmType.Danger, ConfirmText: "حذف الوسم"), ct)
                .ConfigureAwait(true)).Confirmed
            : await _prompts.ConfirmAsync(title, message, ct).ConfigureAwait(true);
        if (!confirmed)
        {
            return;
        }

        try
        {
            await _tagNotes.DeleteAsync(row.NoteGroup, ct).ConfigureAwait(true);
            _prompts.Toast(_localizer.GetString("DailyReport.NoteDeleted"));
            if (string.Equals(EditingNoteGroup, row.NoteGroup, StringComparison.Ordinal))
            {
                ResetNote();
            }

            await LoadAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
        {
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    // ── Mentions ──

    private void TriggerMentionSuggestions()
    {
        string? token = ActiveMentionToken(NoteText);
        if (token is null)
        {
            MentionSuggestions = [];
            return;
        }

        _mentionDebouncer.Debounce(async ct =>
        {
            try
            {
                if (_mentions is IDailyReportMentionBatchSearcher batchSearcher)
                {
                    IReadOnlyList<MentionCandidate> candidates = await batchSearcher
                        .SearchAllAsync(token, ct).ConfigureAwait(true);
                    MentionSuggestions = candidates
                        .Select(candidate => new MentionSuggestion(
                            candidate,
                            string.Concat("@", candidate.Name),
                            MentionTypeLabel(candidate.Type)))
                        .ToList();
                    return;
                }

                List<MentionSuggestion> suggestions = [];
                suggestions.AddRange(ToSuggestions(
                    await _mentions.SearchAsync(token, MentionIndex.Teacher, MentionLimits.Teachers, ct)
                        .ConfigureAwait(true),
                    _localizer.GetString("DailyReport.TeacherEntity")));
                suggestions.AddRange(ToSuggestions(
                    await _mentions.SearchAsync(token, MentionIndex.Inspector, MentionLimits.Inspectors, ct)
                        .ConfigureAwait(true),
                    _localizer.GetString("DailyReport.InspectorEntity")));
                suggestions.AddRange(ToSuggestions(
                    await _mentions.SearchAsync(token, MentionIndex.Student, MentionLimits.Students, ct)
                        .ConfigureAwait(true),
                    _localizer.GetString("DailyReport.StudentEntity")));
                suggestions.AddRange(ToSuggestions(
                    await _mentions.SearchAsync(token, MentionIndex.Subject, MentionLimits.Subjects, ct)
                        .ConfigureAwait(true),
                    _localizer.GetString("DailyReport.SubjectEntity")));
                suggestions.AddRange(ToSuggestions(
                    await _mentions.SearchAsync(token, MentionIndex.Section, MentionLimits.Sections, ct)
                        .ConfigureAwait(true),
                    _localizer.GetString("DailyReport.SectionEntity")));
                MentionSuggestions = suggestions;
            }
            catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
            {
            }
            catch (Exception ex)
            {
                ReportError(ex);
            }
        });
    }

    private static IEnumerable<MentionSuggestion> ToSuggestions(
        IReadOnlyList<MentionCandidate> candidates, string typeLabel) =>
        candidates.Select(candidate => new MentionSuggestion(
            candidate, string.Concat("@", candidate.Name), typeLabel));

    private string MentionTypeLabel(string type) => type switch
    {
        MentionIndex.Teacher => _localizer.GetString("DailyReport.TeacherEntity"),
        MentionIndex.Inspector => _localizer.GetString("DailyReport.InspectorEntity"),
        MentionIndex.Student => _localizer.GetString("DailyReport.StudentEntity"),
        MentionIndex.Subject => _localizer.GetString("DailyReport.SubjectEntity"),
        MentionIndex.Section => _localizer.GetString("DailyReport.SectionEntity"),
        _ => type,
    };

    private static string? ActiveMentionToken(string text)
    {
        int at = text.LastIndexOf('@');
        if (at < 0 || at == text.Length - 1)
        {
            return null;
        }

        string token = text[(at + 1)..];
        return token.Any(char.IsWhiteSpace) ? null : token;
    }

    private void InsertMention(MentionSuggestion? suggestion)
    {
        if (suggestion is null)
        {
            return;
        }

        int at = NoteText.LastIndexOf('@');
        string prefix = at < 0 ? NoteText : NoteText[..at];
        NoteText = string.Concat(prefix, "@", suggestion.Candidate.Name, " ");
        MentionSuggestions = [];
    }

    // ── Helpers ──

    private DateOnly ParseDateOrDefault() =>
        TryParseDate(ReportDate, out DateOnly day) ? day : DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);

    private static bool TryParseDate(string? value, out DateOnly date)
    {
        string text = value?.Trim() ?? string.Empty;
        return DateOnly.TryParseExact(
                   text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
               || DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Join(IReadOnlyList<string> values) =>
        values.Count == 0 ? "—" : string.Join("، ", values);

    private string TodayText() =>
        DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
