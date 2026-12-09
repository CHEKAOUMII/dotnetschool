using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Absences.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Timetable;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;

namespace Pencil2.App.Absences;

/// <summary>
/// Builds the weekly absence register consumed by both the on-screen grid and
/// the printable A4 document.
/// </summary>
public sealed class AbsenceWeeklyViewModel : PageViewModel, IPageActivation
{
    public const string AllSectionsToken = "*";
    public const string UnjustifiedMark = "غ";
    public const string JustifiedMark = "م";

    public static readonly IReadOnlyList<DayOfWeek> SchoolDays =
    [
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
    ];

    public static readonly IReadOnlyList<string> SchoolDayNames =
        ["الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت"];

    public static readonly IReadOnlyList<WeeklyOption<WeeklyScheduleMode>> ScheduleModes =
    [
        new(WeeklyScheduleMode.SplitMorningAfternoon, "صباحاً / مساءً — 4 + 4 حصص"),
        new(WeeklyScheduleMode.Continuous, "توقيت مستمر — 8 حصص"),
    ];

    public static readonly IReadOnlyList<WeeklyOption<WeeklyRecordedAbsenceMode>> RecordedAbsenceModes =
    [
        new(WeeklyRecordedAbsenceMode.Show, "عرض علامة الغياب"),
        new(WeeklyRecordedAbsenceMode.Shade, "تظليل الغياب"),
        new(WeeklyRecordedAbsenceMode.Hide, "إخفاء الغياب المسجل"),
    ];

    private static readonly StringComparer ArabicComparer =
        StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), ignoreCase: true);

    private readonly string _cycleCode;
    private readonly IStudentRepository? _students;
    private readonly AbsenceService? _absences;
    private readonly IAbsenceRepository? _absenceRepo;
    private readonly PilotWeeklyAbsenceReader? _remote;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly ITimetableQuery? _timetable;
    private readonly IAbsenceDocumentOutput? _documents;
    private readonly ISchoolIdentityStore? _identities;
    private readonly TimeProvider _clock;

    private sealed record LoadedSectionData(
        string Section,
        string? Level,
        Student[] Roster,
        IReadOnlyList<LessonCell> Lessons,
        IReadOnlyList<AbsenceDay> DayRows);

    private IReadOnlyList<(string Section, string? Level)> _sectionCatalog = [];
    private List<LoadedSectionData> _loadedSections = [];
    private IReadOnlyDictionary<(string StudentCode, DateOnly Date), AbsenceType> _lastLegacyMarks =
        new Dictionary<(string StudentCode, DateOnly Date), AbsenceType>();

    private DateOnly _weekStart;
    private string _level = AbsenceSectionOptions.AllLevels;
    private string _className = string.Empty;
    private string _schoolYear = string.Empty;
    private bool _includeSubjects;
    private WeeklyScheduleMode _scheduleMode = WeeklyScheduleMode.SplitMorningAfternoon;
    private WeeklyRecordedAbsenceMode _recordedAbsenceMode = WeeklyRecordedAbsenceMode.Show;
    private IReadOnlyList<WeeklySlot> _slots = [];
    private IReadOnlyList<WeeklySheetRow> _sheet = [];
    private IReadOnlyList<WeeklyAbsenceSheetData> _sheets = [];
    private int _currentSheetIndex;
    private DocumentBrandingSnapshot? _previewBranding;
    private string? _notice;
    private string? _statusMessage;

    public AbsenceWeeklyViewModel(
        ICommandErrorSink errors,
        [CycleCode] string cycleCode = "",
        IStudentRepository? students = null,
        AbsenceService? absences = null,
        ISchoolYearProvider? schoolYears = null,
        IAbsenceRepository? absenceRepo = null,
        ITimetableQuery? timetable = null,
        IAbsenceDocumentOutput? documents = null,
        TimeProvider? clock = null,
        ISchoolIdentityStore? identities = null,
        PilotWeeklyAbsenceReader? remote = null)
        : base(errors)
    {
        _cycleCode = cycleCode;
        _students = students;
        _absences = absences;
        _absenceRepo = absenceRepo;
        _remote = remote;
        _schoolYears = schoolYears;
        _timetable = timetable;
        _documents = documents;
        _clock = clock ?? TimeProvider.System;
        _identities = identities;
        _weekStart = MondayOfWeek(DateOnly.FromDateTime(_clock.GetLocalNow().DateTime));

        RefreshCommand = GuardedCommand(
            LoadSheetAsync,
            () => CanLoadSheet,
            options: AsyncRelayCommandOptions.AllowConcurrentExecutions);
        PreviewPdfCommand = GuardedCommand(PreviewPdfAsync, () => !IsBusy && CanOutput);
        PrintCommand = GuardedCommand(PrintAsync, () => !IsBusy && CanOutput);
        PreviousSheetCommand = GuardedSyncCommand(() => CurrentSheetIndex--, () => CurrentSheetIndex > 0);
        NextSheetCommand = GuardedSyncCommand(() => CurrentSheetIndex++, () => CurrentSheetIndex + 1 < Sheets.Count);

        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsBusy))
            {
                RaiseCommandStates();
            }
        };
    }

    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand PreviewPdfCommand { get; }
    public IAsyncRelayCommand PrintCommand { get; }
    public IRelayCommand PreviousSheetCommand { get; }
    public IRelayCommand NextSheetCommand { get; }

    public ObservableCollection<string> Levels { get; } = [];
    public ObservableCollection<string> Sections { get; } = [];

    public DateOnly WeekStart
    {
        get => _weekStart;
        set
        {
            DateOnly normalized = MondayOfWeek(value);
            if (SetProperty(ref _weekStart, normalized))
            {
                OnPropertyChanged(nameof(WeekStartDate));
                OnPropertyChanged(nameof(WeekEnd));
                ReloadForScope();
            }
        }
    }

    public DateTime? WeekStartDate
    {
        get => WeekStart.ToDateTime(TimeOnly.MinValue);
        set
        {
            if (value is not null)
            {
                WeekStart = DateOnly.FromDateTime(value.Value);
            }
        }
    }

    public DateOnly WeekEnd => WeekStart.AddDays(SchoolDays.Count - 1);

    public string Level
    {
        get => _level;
        set
        {
            if (SetProperty(ref _level, value ?? AbsenceSectionOptions.AllLevels))
            {
                ClassName = string.Empty;
                PopulateSections();
            }
        }
    }

    public string ClassName
    {
        get => _className;
        set
        {
            if (SetProperty(ref _className, value?.Trim() ?? string.Empty))
            {
                OnPropertyChanged(nameof(HasSelectedSection));
                OnPropertyChanged(nameof(IsAllSectionsSelected));
                OnPropertyChanged(nameof(ScopeSummary));
                RaiseCommandStates();
                ReloadForScope();
            }
        }
    }

    public bool HasSelectedSection => ClassName.Length > 0;
    public bool IsAllSectionsSelected => string.Equals(ClassName, AllSectionsToken, StringComparison.Ordinal);

    public string SchoolYear
    {
        get => _schoolYear;
        private set => SetProperty(ref _schoolYear, value);
    }

    public string SchoolYearBadge => SchoolYear.Length == 0
        ? string.Empty
        : $"سنة البيانات: {SchoolYear}";

    public bool IncludeSubjects
    {
        get => _includeSubjects;
        set
        {
            if (SetProperty(ref _includeSubjects, value))
            {
                ReloadForScope();
            }
        }
    }

    public WeeklyScheduleMode ScheduleMode
    {
        get => _scheduleMode;
        set
        {
            if (SetProperty(ref _scheduleMode, value))
            {
                ReloadForScope();
            }
        }
    }

    public WeeklyRecordedAbsenceMode RecordedAbsenceMode
    {
        get => _recordedAbsenceMode;
        set
        {
            if (SetProperty(ref _recordedAbsenceMode, value))
            {
                RebuildFromLoadedData();
            }
        }
    }

    public IReadOnlyList<WeeklySlot> Slots
    {
        get => _slots;
        private set
        {
            if (SetProperty(ref _slots, value))
            {
                OnPropertyChanged(nameof(ColumnCount));
                OnPropertyChanged(nameof(SheetMinimumWidth));
            }
        }
    }

    public IReadOnlyList<WeeklySheetRow> Sheet
    {
        get => _sheet;
        private set
        {
            if (SetProperty(ref _sheet, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(CanOutput));
                RaiseCommandStates();
            }
        }
    }

    public IReadOnlyList<WeeklyAbsenceSheetData> Sheets
    {
        get => _sheets;
        private set
        {
            if (SetProperty(ref _sheets, value))
            {
                _currentSheetIndex = 0;
                OnPropertyChanged(nameof(CurrentSheetIndex));
                OnPropertyChanged(nameof(CurrentSheet));
                OnPropertyChanged(nameof(HasMultipleSheets));
                OnPropertyChanged(nameof(CurrentSheetPageText));
                OnPropertyChanged(nameof(TotalStudentCount));
                OnPropertyChanged(nameof(ScopeSummary));
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(CanOutput));
                RaiseCommandStates();
            }
        }
    }

    public int CurrentSheetIndex
    {
        get => _currentSheetIndex;
        set
        {
            int clamped = Sheets.Count == 0 ? 0 : Math.Clamp(value, 0, Sheets.Count - 1);
            if (SetProperty(ref _currentSheetIndex, clamped))
            {
                OnPropertyChanged(nameof(CurrentSheet));
                OnPropertyChanged(nameof(HasMultipleSheets));
                OnPropertyChanged(nameof(CurrentSheetPageText));
                RaiseCommandStates();
            }
        }
    }

    public WeeklyAbsenceSheetData? CurrentSheet =>
        Sheets.Count > 0 && CurrentSheetIndex >= 0 && CurrentSheetIndex < Sheets.Count
            ? Sheets[CurrentSheetIndex]
            : null;

    public bool HasMultipleSheets => Sheets.Count > 1;

    public string CurrentSheetPageText =>
        CurrentSheet is null
            ? string.Empty
            : $"ورقة {CurrentSheetIndex + 1} من {Sheets.Count} — {CurrentSheet.Section}";

    public DocumentBrandingSnapshot? PreviewBranding
    {
        get => _previewBranding;
        private set => SetProperty(ref _previewBranding, value);
    }

    public int TotalStudentCount => Sheets.Sum(s => s.Rows.Count);

    public string ScopeSummary => IsAllSectionsSelected
        ? string.Equals(Level, AbsenceSectionOptions.AllLevels, StringComparison.Ordinal)
            ? $"جميع أقسام السلك ({Sheets.Count})"
            : $"جميع أقسام {Level} ({Sheets.Count})"
        : $"القسم: {ClassName}";

    public int ColumnCount => Slots.Count;
    public double SheetMinimumWidth => 300 + Slots.Count * 58;

    public bool IsEmpty => Sheets.Count == 0 && Sheet.Count == 0 && string.IsNullOrEmpty(Notice);

    public bool CanOutput => (Sheets.Count > 0 || Sheet.Count > 0) && _documents is not null;

    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (!HasDataSource)
        {
            return;
        }

        ClassName = string.Empty;
        _sectionCatalog = [];
        Levels.Clear();
        Sections.Clear();
        using IDisposable busy = BeginBusy();
        string? year = _schoolYears is null
            ? null
            : await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        SchoolYear = year ?? string.Empty;
        OnPropertyChanged(nameof(SchoolYearBadge));
        RaiseCommandStates();
        if (string.IsNullOrWhiteSpace(year))
        {
            Notice = "السنة الدراسية غير محددة";
            return;
        }

        IReadOnlyList<(string Section, string? Level)> catalog = _remote is null
            ? await _students!.ListSectionLevelsAsync(year, _cycleCode, ct).ConfigureAwait(true)
            : await _remote.GetCatalogAsync(year, _cycleCode, ct).ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();
        _sectionCatalog = catalog;
        foreach (string level in AbsenceSectionOptions.Levels(catalog))
        {
            Levels.Add(level);
        }

        SetProperty(ref _level, AbsenceSectionOptions.AllLevels, nameof(Level));
        PopulateSections();
        Notice = null;
    }

    private bool CanLoadSheet => HasSelectedSection
        && SchoolYear.Length > 0
        && HasDataSource;

    private bool HasDataSource => _remote is not null || (_students is not null && (_absences is not null || _absenceRepo is not null));

    private void PopulateSections()
    {
        Sections.Clear();
        string[] available = AbsenceSectionOptions.Sections(_sectionCatalog, Level).ToArray();
        if (available.Length > 0)
        {
            Sections.Add(AllSectionsToken);
        }
        foreach (string section in available)
        {
            Sections.Add(section);
        }
    }

    private void ReloadForScope()
    {
        RefreshCommand.Cancel();
        ClearLoadedData();
        if (CanLoadSheet)
        {
            RefreshCommand.Execute(null);
        }
    }

    private void ClearLoadedData()
    {
        _loadedSections = [];
        _lastLegacyMarks = new Dictionary<(string StudentCode, DateOnly Date), AbsenceType>();
        Sheets = [];
        Sheet = [];
        Slots = [];
        StatusMessage = null;
    }

    private async Task LoadSheetAsync(CancellationToken ct)
    {
        if (!CanLoadSheet)
        {
            return;
        }

        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken token = linked.Token;

        string[] targetSections = IsAllSectionsSelected
            ? AbsenceSectionOptions.Sections(_sectionCatalog, Level).ToArray()
            : [ClassName];
        if (targetSections.Length == 0)
        {
            ClearLoadedData();
            return;
        }

        if (_identities is not null
            && (_previewBranding is null || !string.Equals(_previewBranding.DocumentSchoolYear, SchoolYear, StringComparison.Ordinal)))
        {
            SchoolIdentity identity = await _identities.GetAsync(token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            PreviewBranding = DocumentBrandingSnapshot.FromIdentity(identity, SchoolYear, showSeal: false);
        }

        List<LoadedSectionData> loaded = [];
        Dictionary<(string StudentCode, DateOnly Date), AbsenceType> remoteLegacyMarks = [];
        foreach (string section in targetSections)
        {
            WeeklyAbsenceSectionResponse? remoteSection = _remote is null ? null
                : await _remote.GetSectionAsync(SchoolYear, _cycleCode, section, WeekStart, token).ConfigureAwait(true);
            IEnumerable<Student> students = remoteSection is null
                ? await _students!.SearchAsync(SchoolYear, _cycleCode, string.Empty, section, string.Empty, token).ConfigureAwait(true)
                : remoteSection.Students.Select(student => new Student { Code = student.Code, FullName = student.FullName });
            Student[] roster = students
                .OrderBy(s => s.FullName, ArabicComparer)
                .ToArray();
            token.ThrowIfCancellationRequested();

            if (IsAllSectionsSelected && roster.Length == 0)
            {
                continue;
            }

            IReadOnlyList<LessonCell> lessons = await LoadLessonsAsync(section, token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();

            IReadOnlyList<AbsenceDay> dayRows = [];
            if (remoteSection is not null)
            {
                dayRows = remoteSection.Days.Select(row => new AbsenceDay
                {
                    StudentCode = row.StudentCode, AbsenceDate = row.Date, AbsenceType = row.Type,
                    IsFullDay = row.IsFullDay, Slots = row.Slots,
                }).ToArray();
                foreach (WeeklyLegacyAbsenceMark mark in remoteSection.LegacyMarks)
                {
                    SetLegacyMark(remoteLegacyMarks, (mark.StudentCode, mark.Date), mark.Type);
                }
            }
            else if (_absenceRepo is not null)
            {
                dayRows = await _absenceRepo.ListDaysInRangeAsync(
                    SchoolYear, _cycleCode, section, WeekStart, WeekEnd, token).ConfigureAwait(true);
            }
            else if (_absences is not null)
            {
                dayRows = await _absences
                    .ListDaysAsync(SchoolYear, section, null, token)
                    .ConfigureAwait(true);
            }
            token.ThrowIfCancellationRequested();

            string? sectionLevel = string.Equals(Level, AbsenceSectionOptions.AllLevels, StringComparison.Ordinal)
                ? _sectionCatalog.FirstOrDefault(entry =>
                    string.Equals(entry.Section, section, StringComparison.Ordinal)).Level
                : Level;

            loaded.Add(new LoadedSectionData(section, sectionLevel, roster, lessons, dayRows));
        }

        var legacyMarks = _remote is null
            ? await LoadLegacyMarksAsync(loaded, token).ConfigureAwait(true)
            : remoteLegacyMarks;
        token.ThrowIfCancellationRequested();
        _loadedSections = loaded;
        _lastLegacyMarks = legacyMarks;
        RebuildFromLoadedData();
    }

    private async Task<IReadOnlyList<LessonCell>> LoadLessonsAsync(
        string section,
        CancellationToken ct)
    {
        if (!_includeSubjects
            || _timetable is null
            || _timetable is UnavailablePort
            || string.IsNullOrWhiteSpace(section))
        {
            return [];
        }

        try
        {
            return await _timetable
                .GetLessonsAsync(TimetableViewKind.Class, section, ct)
                .ConfigureAwait(true);
        }
        catch (ModuleNotAvailableException)
        {
            return [];
        }
        catch (AuthorizationException ex) when (_remote is not null && ex.Code == AuthorizationErrorCodes.Forbidden)
        {
            return [];
        }
    }

    private async Task<IReadOnlyDictionary<(string StudentCode, DateOnly Date), AbsenceType>>
        LoadLegacyMarksAsync(List<LoadedSectionData> loadedSections, CancellationToken ct)
    {
        AbsenceService? absences = _absences;
        if (absences is null || loadedSections.All(section => section.Roster.Length == 0))
        {
            return new Dictionary<(string StudentCode, DateOnly Date), AbsenceType>();
        }

        HashSet<string> rosterCodes = loadedSections
            .SelectMany(section => section.Roster)
            .Select(student => student.Code)
            .ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<AbsenceDto> rows = await absences.ListByYearAsync(SchoolYear, ct)
            .ConfigureAwait(true);
        ct.ThrowIfCancellationRequested();

        Dictionary<(string StudentCode, DateOnly Date), AbsenceType> legacyMarks = [];
        foreach (AbsenceDto row in rows)
        {
            if (row.AbsenceDate is not { } date
                || date < WeekStart
                || date > WeekEnd
                || !rosterCodes.Contains(row.StudentCode))
            {
                continue;
            }

            SetLegacyMark(legacyMarks, (row.StudentCode, date), row.AbsenceType);
        }

        return legacyMarks;
    }

    private static void SetLegacyMark(Dictionary<(string StudentCode, DateOnly Date), AbsenceType> marks,
        (string StudentCode, DateOnly Date) key, AbsenceType type)
    {
        if (!marks.TryGetValue(key, out AbsenceType current) || current == AbsenceType.Justified)
        {
            marks[key] = type;
        }
    }

    private void RebuildFromLoadedData()
    {
        if (_loadedSections.Count == 0)
        {
            Slots = BuildSlots([]);
            Sheets = [];
            Sheet = [];
            Notice = null;
            return;
        }

        List<WeeklyAbsenceSheetData> builtSheets = [];
        string cycleLabel = AppSession.GetCycleLabel(_cycleCode) ?? _cycleCode;
        DateTimeOffset now = _clock.GetLocalNow();

        foreach (LoadedSectionData sectionData in _loadedSections)
        {
            List<WeeklySlot> sectionSlots = BuildSlots(sectionData.Lessons);
            if (sectionData.Roster.Length == 0)
            {
                if (!IsAllSectionsSelected)
                {
                    Slots = sectionSlots;
                    Sheet = [];
                    Sheets = [];
                    Notice = null;
                }
                continue;
            }

            Dictionary<(string StudentCode, DateOnly Date), List<AbsenceDay>> dayRows =
                sectionData.DayRows
                    .Where(row => row.AbsenceDate >= WeekStart && row.AbsenceDate <= WeekEnd)
                    .GroupBy(row => (row.StudentCode, row.AbsenceDate))
                    .ToDictionary(
                        group => group.Key,
                        group => group.ToList());

            WeeklySheetRow[] rows = sectionData.Roster
                .Select((student, index) => BuildWeeklyRow(student, index + 1, sectionSlots, dayRows))
                .ToArray();

            builtSheets.Add(new WeeklyAbsenceSheetData(
                SchoolYear,
                cycleLabel,
                sectionData.Section,
                sectionData.Level,
                WeekStart,
                WeekEnd,
                sectionSlots,
                rows,
                ScheduleMode,
                RecordedAbsenceMode,
                now,
                PreviewBranding));
        }

        if (builtSheets.Count == 0)
        {
            Slots = BuildSlots([]);
            Sheets = [];
            Sheet = [];
            Notice = null;
            return;
        }

        Slots = builtSheets[0].Slots;
        Sheet = builtSheets[0].Rows;
        Sheets = builtSheets;
        Notice = null;
        StatusMessage = IsAllSectionsSelected
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"تم تجهيز {builtSheets.Count} ورقات غياب أسبوعية من {WeekStart:dd/MM/yyyy} إلى {WeekEnd:dd/MM/yyyy}.")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"تم تجهيز ورقة {ClassName} من {WeekStart:dd/MM/yyyy} إلى {WeekEnd:dd/MM/yyyy}.");
    }

    private WeeklySheetRow BuildWeeklyRow(
        Student student,
        int orderNumber,
        IReadOnlyList<WeeklySlot> slots,
        Dictionary<(string StudentCode, DateOnly Date), List<AbsenceDay>> dayRows)
    {
        List<string> dayMarks = [];
        List<WeeklySheetCell> slotCells = [];
        for (int dayIndex = 0; dayIndex < SchoolDays.Count; dayIndex++)
        {
            DateOnly date = WeekStart.AddDays(dayIndex);
            dayRows.TryGetValue(
                (student.Code, date),
                out List<AbsenceDay>? registeredRows);
            AbsenceType? absenceType = ResolveAbsenceType(
                student.Code,
                date,
                registeredRows,
                _lastLegacyMarks);
            dayMarks.Add(AbsenceMark(absenceType));
            foreach (WeeklySlot slot in slots.Where(slot => slot.DayIndex == dayIndex))
            {
                bool isAbsent = IsSlotAbsent(slot, absenceType, registeredRows);
                slotCells.Add(new WeeklySheetCell(
                    slot,
                    isAbsent ? absenceType : null,
                    isAbsent,
                    RecordedAbsenceMode));
            }
        }

        return new WeeklySheetRow(
            student.Code,
            student.FullName,
            dayMarks,
            orderNumber,
            slotCells);
    }

    private static string AbsenceMark(AbsenceType? absenceType) =>
        absenceType is null
            ? string.Empty
            : absenceType == global::Pencil2.Domain.Absences.AbsenceType.Justified
                ? JustifiedMark
                : UnjustifiedMark;

    private static AbsenceType? ResolveAbsenceType(
        string studentCode,
        DateOnly date,
        IReadOnlyList<AbsenceDay>? dayRows,
        IReadOnlyDictionary<(string StudentCode, DateOnly Date), AbsenceType> legacyMarks)
    {
        IEnumerable<AbsenceType> types = dayRows is null
            ? []
            : dayRows.Select(row => row.AbsenceType);
        if (types.Any(type => type == global::Pencil2.Domain.Absences.AbsenceType.Unjustified))
        {
            return global::Pencil2.Domain.Absences.AbsenceType.Unjustified;
        }

        if (types.Any(type => type == global::Pencil2.Domain.Absences.AbsenceType.Justified))
        {
            return global::Pencil2.Domain.Absences.AbsenceType.Justified;
        }

        return legacyMarks.TryGetValue((studentCode, date), out AbsenceType legacy)
            ? legacy
            : null;
    }

    private static bool IsSlotAbsent(
        WeeklySlot slot,
        AbsenceType? absenceType,
        List<AbsenceDay>? dayRows)
    {
        if (absenceType is null)
        {
            return false;
        }

        if (dayRows is null || dayRows.Count == 0)
        {
            return true;
        }

        foreach (AbsenceDay row in dayRows)
        {
            if (row.IsFullDay || string.IsNullOrWhiteSpace(row.Slots))
            {
                return true;
            }

            HashSet<string> recorded = AbsenceSlotMapping.ParseRecordedSlots(row.Slots);
            if (slot.AttendanceSlots.Any(recorded.Contains))
            {
                return true;
            }
        }

        return false;
    }

    private List<WeeklySlot> BuildSlots(IReadOnlyList<LessonCell> lessons)
    {
        Dictionary<(int Day, DayPeriod Period, string Key), LessonCell> bySlot = lessons
            .Where(lesson => lesson.DayIndex is >= 0 and <= 5)
            .GroupBy(lesson => (lesson.DayIndex, lesson.Period, lesson.SlotKey.ToUpperInvariant()))
            .ToDictionary(group => group.Key, group => group.First());

        List<WeeklySlot> slots = [];
        for (int dayIndex = 0; dayIndex < SchoolDays.Count; dayIndex++)
        {
            for (int periodIndex = 0; periodIndex < 2; periodIndex++)
            {
                DayPeriod period = periodIndex == 0 ? DayPeriod.Morning : DayPeriod.Afternoon;
                for (int hour = 1; hour <= 4; hour++)
                {
                    string slotKey = $"H{hour}";
                    bySlot.TryGetValue((dayIndex, period, slotKey), out LessonCell? lesson);
                    int displayHour = ScheduleMode == WeeklyScheduleMode.Continuous
                        ? periodIndex * 4 + hour
                        : hour;
                    string periodName = ScheduleMode == WeeklyScheduleMode.Continuous
                        ? $"ح{displayHour}"
                        : $"{(period == DayPeriod.Morning ? "ص" : "م")}{hour}";
                    string startTime = ScheduleMode == WeeklyScheduleMode.Continuous
                        ? $"{7 + displayHour:00}:30-{8 + displayHour:00}:30"
                        : TimetableSlots.SlotLabel(slotKey, period);

                    slots.Add(new WeeklySlot(
                        SchoolDayNames[dayIndex],
                        WeekStart.AddDays(dayIndex),
                        dayIndex,
                        periodName,
                        startTime,
                        IncludeSubjects ? lesson?.Subject ?? string.Empty : string.Empty,
                        AbsenceSlotMapping.WeeklyAttendanceSlotsFor(period, slotKey),
                        period,
                        displayHour));
                }
            }
        }

        return slots;
    }

    /// <summary>
    /// Pure builder retained for page tests and imports that already provide
    /// per-day marks. Timetable/slot-aware loads call the richer internal path.
    /// </summary>
    public void Generate(
        IReadOnlyList<(string StudentCode, string FullName)> roster,
        IReadOnlyDictionary<(string StudentCode, DateOnly Date), string>? marksByStudentDay = null)
    {
        ArgumentNullException.ThrowIfNull(roster);
        Slots = BuildSlots([]);
        if (roster.Count == 0)
        {
            Sheet = [];
            Notice = null;
            return;
        }

        List<WeeklySheetRow> generatedRows = [];
        for (int rowIndex = 0; rowIndex < roster.Count; rowIndex++)
        {
            var student = roster[rowIndex];
            List<string> dayMarks = [];
            List<WeeklySheetCell> cells = [];
            for (int dayIndex = 0; dayIndex < SchoolDays.Count; dayIndex++)
            {
                DateOnly date = WeekStart.AddDays(dayIndex);
                string mark = marksByStudentDay is not null
                    && marksByStudentDay.TryGetValue((student.StudentCode, date), out string? found)
                        ? found
                        : string.Empty;
                dayMarks.Add(mark);
                AbsenceType? type = mark == JustifiedMark
                    ? global::Pencil2.Domain.Absences.AbsenceType.Justified
                    : mark == UnjustifiedMark
                        ? global::Pencil2.Domain.Absences.AbsenceType.Unjustified
                        : null;
                foreach (WeeklySlot slot in Slots.Where(s => s.DayIndex == dayIndex))
                {
                    cells.Add(new WeeklySheetCell(
                        slot, type, type is not null, RecordedAbsenceMode));
                }
            }

            generatedRows.Add(new WeeklySheetRow(
                student.StudentCode,
                student.FullName,
                dayMarks,
                rowIndex + 1,
                cells));
        }

        Sheet = generatedRows;
        Sheets = [CreateDocumentData()];
        Notice = null;
    }

    private async Task PreviewPdfAsync(CancellationToken ct)
    {
        if (_documents is null || !CanOutput)
        {
            return;
        }

        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        IReadOnlyList<WeeklyAbsenceSheetData> sheets = Sheets.Count > 0 ? Sheets : [CreateDocumentData()];
        if (sheets.Count == 1)
        {
            await _documents.PreviewWeeklyAsync(sheets[0], linked.Token).ConfigureAwait(true);
        }
        else
        {
            await _documents.PreviewWeeklyBatchAsync(sheets, linked.Token).ConfigureAwait(true);
        }

        StatusMessage = sheets.Count > 1
            ? $"تم فتح معاينة {sheets.Count} ورقات غياب."
            : "تم فتح معاينة ورقة الغياب.";
    }

    private async Task PrintAsync(CancellationToken ct)
    {
        if (_documents is null || !CanOutput)
        {
            return;
        }

        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        IReadOnlyList<WeeklyAbsenceSheetData> sheets = Sheets.Count > 0 ? Sheets : [CreateDocumentData()];
        bool submitted = sheets.Count == 1
            ? await _documents.PrintWeeklyAsync(sheets[0], linked.Token).ConfigureAwait(true)
            : await _documents.PrintWeeklyBatchAsync(sheets, linked.Token).ConfigureAwait(true);

        StatusMessage = submitted
            ? (sheets.Count > 1
                ? $"تم إرسال {sheets.Count} ورقات غياب إلى الطابعة."
                : "تم إرسال ورقة الغياب إلى الطابعة.")
            : "ألغيت الطباعة.";
    }

    private WeeklyAbsenceSheetData CreateDocumentData()
    {
        string? level = string.Equals(Level, AbsenceSectionOptions.AllLevels, StringComparison.Ordinal)
            ? _sectionCatalog.FirstOrDefault(entry =>
                string.Equals(entry.Section, ClassName, StringComparison.Ordinal)).Level
            : Level;
        return new WeeklyAbsenceSheetData(
            SchoolYear,
            AppSession.GetCycleLabel(_cycleCode) ?? _cycleCode,
            ClassName,
            level,
            WeekStart,
            WeekEnd,
            Slots,
            Sheet,
            ScheduleMode,
            RecordedAbsenceMode,
            _clock.GetLocalNow());
    }

    private void RaiseCommandStates()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        PreviewPdfCommand.NotifyCanExecuteChanged();
        PrintCommand.NotifyCanExecuteChanged();
        PreviousSheetCommand.NotifyCanExecuteChanged();
        NextSheetCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanOutput));
    }

    public static DateOnly MondayOfWeek(DateOnly from)
    {
        int mondayDelta = ((int)from.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        return from.AddDays(-mondayDelta);
    }

    public static DateOnly NextMonday(DateOnly from)
    {
        int delta = ((int)DayOfWeek.Monday - (int)from.DayOfWeek + 7) % 7;
        return from.AddDays(delta == 0 ? 7 : delta);
    }
}
