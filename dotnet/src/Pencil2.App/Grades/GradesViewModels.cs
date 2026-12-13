// Pencil2 — M4 grades UI (package rules-grades-core).
// GradesSheetsViewModel: grade entry grid (server paging 20, filters).
// GradesResultsViewModel: weighted results + mentions + export gate.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Pencil2.App.InputProtection;
using Pencil2.Contracts;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;

namespace Pencil2.App.Grades;

public sealed class GradeRowViewModel : ObservableObject
{
    private double? grade;
    private bool isDirty;
    private bool suppressDirty;
    private bool hasParseError;
    private readonly Action? onEdited;

    public GradeRowViewModel(Action? onEdited = null)
    {
        this.onEdited = onEdited;
    }

    public int Id { get; set; }

    /// <summary>
    /// Revision stamp (updated_at) of the grade record as loaded from the opened
    /// sheet; carried into the next save so a concurrent edit conflicts instead of
    /// being overwritten. Null for a locally created row with no stored record.
    /// </summary>
    public DateTime? OriginalUpdatedAt { get; set; }

    public string StudentCode { get; set; } = string.Empty;
    public string StudentName { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string? Semester { get; set; }
    public string? Absence { get; set; }

    internal int EditVersion { get; private set; }
    internal double? OriginalGrade { get; set; }
    internal string? Assessment { get; init; }
    internal string? SubjectCode { get; init; }
    private string gradeText = string.Empty;

    // Binding to double? discards incomplete input before the view model sees it.
    public string GradeText
    {
        get => gradeText;
        set
        {
            if (!SetProperty(ref gradeText, value ?? string.Empty)) { return; }
            string raw = gradeText.Trim().Replace(',', '.');
            bool parsed = double.TryParse(raw, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out double number) && double.IsFinite(number)
                && !raw.EndsWith('.');
            SetProperty(ref grade, parsed ? number : null, nameof(Grade));
            SetProperty(ref hasParseError, raw.Length > 0 && !parsed, nameof(HasParseError));
            Edited();
        }
    }

    private void Edited()
    {
        if (suppressDirty) { return; }
        EditVersion++;
        IsDirty = true;
        onEdited?.Invoke();
    }

    public double? Grade
    {
        get => grade;
        set
        {
            if (SetProperty(ref grade, value) || HasParseError)
            {
                SetProperty(ref gradeText, value?.ToString(CultureInfo.InvariantCulture) ?? "", nameof(GradeText));
                HasParseError = false;
                Edited();
            }
        }
    }

    public bool IsDirty
    {
        get => isDirty;
        private set => SetProperty(ref isDirty, value);
    }

    public bool HasParseError
    {
        get => hasParseError;
        set
        {
            if (SetProperty(ref hasParseError, value))
            {
                if (value && !suppressDirty)
                {
                    Edited();
                }
            }
        }
    }

    public void MarkClean()
    {
        suppressDirty = true;
        try
        {
            IsDirty = false;
            HasParseError = false;
        }
        finally
        {
            suppressDirty = false;
        }
    }
}

public sealed class GradeCorrectionEditorViewModel : PageViewModel
{
    private double? proposedGrade;
    private bool isJustifiedAbsence;
    private string proposedGradeText = string.Empty;

    public GradeCorrectionEditorViewModel(
        ICommandErrorSink errorSink,
        GradeCorrectionSnapshot snapshot,
        Func<Task> onConfirm,
        Action onCancel)
        : base(errorSink)
    {
        Snapshot = snapshot;
        ProposedGrade = snapshot.Grade;
        IsJustifiedAbsence = string.Equals(snapshot.Absence, GradeValues.JustifiedAbsence, StringComparison.OrdinalIgnoreCase);
        ConfirmCommand = GuardedCommand(_ => onConfirm());
        CancelCommand = GuardedSyncCommand(onCancel);
    }

    public GradeCorrectionSnapshot Snapshot { get; }
    public int GradeId => Snapshot.GradeId;
    public string StudentCode => Snapshot.StudentCode;
    public string StudentName => Snapshot.StudentName;
    public string Subject => Snapshot.Subject;
    public string? Semester => Snapshot.Semester;
    public string AssessmentText => Pencil2.Application.ImportCenter.NotesCc.NotesCcAssessments
        .ResolveCode(Snapshot.Assessment)?.HeaderAr ?? "تقييم غير محدد";
    public double? OldGrade => Snapshot.Grade;
    public string? OldAbsence => Snapshot.Absence;
    public string OldValueText => OldAbsence is not null ? "غياب مبرر"
        : OldGrade?.ToString(System.Globalization.CultureInfo.CurrentCulture) ?? "بدون نقطة";

    public double? ProposedGrade
    {
        get => proposedGrade;
        set => ProposedGradeText = value?.ToString(System.Globalization.CultureInfo.CurrentCulture) ?? string.Empty;
    }

    public string ProposedGradeText
    {
        get => proposedGradeText;
        set
        {
            if (!SetProperty(ref proposedGradeText, value))
            {
                return;
            }
            bool parsed = double.TryParse(value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.CurrentCulture, out double number)
                || double.TryParse(value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out number);
            HasParseError = !string.IsNullOrWhiteSpace(value) && !parsed;
            SetProperty(ref proposedGrade, parsed ? number : null, nameof(ProposedGrade));
            if (parsed)
            {
                SetProperty(ref isJustifiedAbsence, false, nameof(IsJustifiedAbsence));
            }
            OnPropertyChanged(nameof(HasParseError));
        }
    }

    public bool HasParseError { get; private set; }

    public bool IsJustifiedAbsence
    {
        get => isJustifiedAbsence;
        set
        {
            if (SetProperty(ref isJustifiedAbsence, value) && value)
            {
                ProposedGradeText = string.Empty;
            }
        }
    }

    public IAsyncRelayCommand ConfirmCommand { get; }
    public IRelayCommand CancelCommand { get; }
}

public sealed record GradesLookupOption(
    string Code,
    string LabelAr,
    string? LabelFr,
    string Value)
{
    public string Label => LabelAr;
    public override string ToString() => LabelAr;
}

public readonly record struct GradesSheetScope(
    string SchoolYear,
    string CycleCode,
    string? ClassName,
    string? Subject,
    string? Semester,
    int Page);

public sealed partial class GradesSheetsViewModel : PageViewModel, IPageActivation, IDisposable, IProtectedPage, IOfficeWatchGrid
{
    private readonly GradeService grades;
    private readonly Pencil2.Application.Auth.IAcademicWriteGuard? guard;
    private readonly ISchoolYearProvider? schoolYears;
    private readonly ICycleProvider? cycles;
    private readonly IReferenceDataService? referenceData;
    private readonly ISectionStore? sectionStore;
    private CancellationTokenSource? loadCts;
    private int total;
    private int page = 1;
    private int totalPages = 1;
    private int loadGeneration;
    private bool isApplyingLoadScope;
    private GradesSheetScope? loadedScope;
    private string? statusMessage;
    private bool isReadOnly;
    private bool filterOptionsLoaded;
    private string? readOnlyReason;
    private readonly IAsyncRelayCommand prevPageCommand;
    private readonly IAsyncRelayCommand nextPageCommand;
    private readonly IAsyncRelayCommand<int> goToPageCommand;

    private readonly IStudentRepository? students;
    private readonly IMessageService? messages;
    private readonly PilotSessionState? _pilotSession;

    public GradesSheetsViewModel(
        GradeService grades,
        ICommandErrorSink errors,
        Pencil2.Application.Auth.IAcademicWriteGuard? guard = null,
        IStudentRepository? students = null,
        IMessageService? messages = null,
        ISchoolYearProvider? schoolYears = null,
        ICycleProvider? cycles = null,
        Pencil2.Application.Auth.ICorrectionSession? correctionSession = null,
        Pencil2.Application.Auth.CorrectionExecution? corrections = null,
        TimeProvider? clock = null,
        IReferenceDataService? referenceData = null,
        ISectionStore? sectionStore = null,
        INavigationService? navigation = null,
        PilotSessionState? pilotSession = null,
        ILocalizer? localizer = null)
        : base(errors)
    {
        _pilotSession = pilotSession;
        _draftLocalizer = localizer ?? new ResxLocalizer();
        this.grades = grades;
        this.guard = guard;
        this.students = students;
        this.messages = messages;
        this.schoolYears = schoolYears;
        this.cycles = cycles;
        this.referenceData = referenceData;
        this.sectionStore = sectionStore;
        this.correctionSession = correctionSession;
        this.corrections = corrections;
        this.clock = clock ?? TimeProvider.System;
        Rows = new ObservableCollection<GradeRowViewModel>();
        LoadCommand = GuardedCommand(
            ct => LoadAsync(ct),
            () => CanLoad,
            options: AsyncRelayCommandOptions.AllowConcurrentExecutions);
        SaveCommand = GuardedCommand(ct => SaveAsync(ct), () => CanSave);
        var openImport = GuardedCommand(
            ct => navigation?.NavigateAsync("settings-imports", ImportKind.Grades, ct) ?? Task.CompletedTask,
            () => navigation is not null && CanOpenImportCenter);
        OpenImportCommand = openImport;
        PilotImportAccess.Observe(_pilotSession, () =>
        {
            OnPropertyChanged(nameof(CanOpenImportCenter));
            openImport.NotifyCanExecuteChanged();
        }, PageToken);
        BeginCorrectionCommand = GuardedCommand(BeginCorrectionAsync, () => CanCorrect);
        BeginTeacherCorrectionCommand = GuardedCommand(BeginTeacherCorrectionAsync, () => CanCorrectTeacher);
        prevPageCommand = GuardedCommand(
            ct => GoToPageAsync(Page - 1, ct),
            () => CanGoPrevious);
        PrevPageCommand = prevPageCommand;
        nextPageCommand = GuardedCommand(
            ct => GoToPageAsync(Page + 1, ct),
            () => CanGoNext);
        NextPageCommand = nextPageCommand;
        goToPageCommand = GuardedCommand<int>(
            (target, ct) => GoToPageAsync(target, ct),
            target => target >= 1 && target <= TotalPages && target != Page && CanLoad);
        GoToPageCommand = goToPageCommand;
        SemesterOptions.Add(new GradesLookupOption("1", "الدورة الأولى", null, "1"));
        SemesterOptions.Add(new GradesLookupOption("2", "الدورة الثانية", null, "2"));
        Filter.PropertyChanged += OnFilterPropertyChanged;
        if (schoolYears is not null)
        {
            schoolYears.ActiveYearChanged += InvalidateCorrectionForYear;
        }
        if (correctionSession is AppSession appSession)
        {
            appSession.ContextChanged += InvalidateCorrectionContext;
        }
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (schoolYears != null)
        {
            Filter.SchoolYear = await schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        if (cycles != null)
        {
            Filter.CycleCode = await cycles.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        OnPropertyChanged(nameof(Filter));
        OnPropertyChanged(nameof(SchoolYear));
        OnPropertyChanged(nameof(SchoolYearLabel));
        OnPropertyChanged(nameof(CycleLabel));
        await RefreshFilterOptionsAsync(ct).ConfigureAwait(true);
        if (CanLoad)
        {
            await LoadAsync(ct).ConfigureAwait(true);
        }
    }

    public bool IsReadOnly
    {
        get => isReadOnly;
        private set
        {
            if (SetProperty(ref isReadOnly, value))
            {
                OnPropertyChanged(nameof(CanSave));
                OnPropertyChanged(nameof(IsEditingBlocked));
                RaisePagingCommandsChanged();
                RaiseCorrectionState();
                RaiseTeacherCorrectionState();
            }
        }
    }

    public bool CanSave =>
        !IsReadOnly && !_saving && !_loadingSheet && (_draft?.CanEdit ?? true)
        && IsScopeComplete
        && IsScopeValid
        && LoadedScopeMatches
        && Rows.Count > 0;

    public bool IsEditingBlocked => IsReadOnly || !LoadedScopeMatches || _draft is { CanEdit: false } || _loadingSheet;

    public string? ReadOnlyReason
    {
        get => readOnlyReason;
        private set => SetProperty(ref readOnlyReason, value);
    }

    public ObservableCollection<GradeRowViewModel> Rows { get; }

    public bool IsEmpty => Rows.Count == 0;

    public bool HasLoadedCurrentScope => loadedScope is not null && LoadedScopeMatches;

    public string CycleLabel => AppSession.GetCycleLabel(Filter.CycleCode) ?? "غير محدد";

    public GradeFilter Filter { get; } = new() { PageSize = 20 };

    public string SchoolYear => Filter.SchoolYear;
    public string SchoolYearLabel => string.IsNullOrWhiteSpace(SchoolYear)
        ? string.Empty
        : $"سنة البيانات {SchoolYear}";

    public ObservableCollection<GradesLookupOption> SectionOptions { get; } = [];
    public ObservableCollection<GradesLookupOption> SubjectOptions { get; } = [];
    public ObservableCollection<GradesLookupOption> SemesterOptions { get; } = [];

    public int Page
    {
        get => page;
        set
        {
            if (SetProperty(ref page, value))
            {
                Filter.Page = value;
                OnPropertyChanged(nameof(IsEditingBlocked));
                OnPropertyChanged(nameof(HasLoadedCurrentScope));
                RaisePagingCommandsChanged();
                RaiseCorrectionState();
                RaiseTeacherCorrectionState();
            }
        }
    }

    public int Total
    {
        get => total;
        private set => SetProperty(ref total, value);
    }

    public int PageSize => Filter.PageSize;

    public int TotalPages
    {
        get => totalPages;
        private set
        {
            if (SetProperty(ref totalPages, value))
            {
                RaisePagingCommandsChanged();
            }
        }
    }

    public bool IsScopeComplete =>
        IsValidSchoolYear(Filter.SchoolYear)
        && !string.IsNullOrWhiteSpace(Filter.ClassName)
        && !string.IsNullOrWhiteSpace(Filter.Subject)
        && !string.IsNullOrWhiteSpace(Filter.Semester);

    public bool IsScopeValid =>
        OptionMatches(SectionOptions, Filter.ClassName)
        && OptionMatches(SubjectOptions, Filter.Subject)
        && OptionMatches(SemesterOptions, Filter.Semester);

    public bool CanOpenImportCenter => _pilotSession is not { IsPilotMode: true }
        || PilotImportAccess.AllowsImport(_pilotSession.Bootstrap);

    public bool CanLoad => IsScopeComplete && IsScopeValid && !IsBusy && !_saving;
    public bool CanGoPrevious => CanLoad && Page > 1;
    public bool CanGoNext => CanLoad && Page < TotalPages;

    public string? StatusMessage
    {
        get => statusMessage;
        private set => SetProperty(ref statusMessage, value);
    }

    public ICommand LoadCommand { get; }

    public ICommand OpenImportCommand { get; }

    public ICommand SaveCommand { get; }

    public IAsyncRelayCommand PrevPageCommand { get; }
    public IAsyncRelayCommand NextPageCommand { get; }
    public IAsyncRelayCommand<int> GoToPageCommand { get; }

    public Task LoadAsync(CancellationToken ct = default) => LoadSheetAsync(ct);

    private async Task<bool> LoadSheetAsync(CancellationToken ct, Func<bool>? mayApply = null)
    {
        bool automatic = mayApply is not null;
        if (!IsScopeComplete)
        {
            StatusMessage = "يرجى إكمال السنة والسلك والقسم والمادة والدورة قبل التحميل";
            RaisePagingCommandsChanged();
            return false;
        }

        if (!IsScopeValid)
        {
            StatusMessage = "معايير كشف النقط غير صالحة؛ يرجى الاختيار من القوائم المتاحة";
            RaisePagingCommandsChanged();
            return false;
        }

        if (_saving || _draft is { CanEdit: false } && _loadingSheet || automatic && !mayApply!()) { return false; }
        GradesSheetScope scope = CaptureScope();
        int generation = ++loadGeneration;
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken loadToken = loadCts.Token;

        if (!automatic && IsDirty && _draft is not null)
        {
            if (!await TryLeaveAsync(ct))
            {
                RestoreFilters();
                return false;
            }
        }
        else if (!automatic && IsDirty && messages is not null)
        {
            var answer = await messages.ConfirmAsync(new ConfirmRequest(
                "تغييرات غير محفوظة",
                "توجد تغييرات غير محفوظة، هل تريد المتابعة وتجاهل التغييرات؟",
                ConfirmType.Warning), ct).ConfigureAwait(true);
            if (!answer.Confirmed)
            {
                RestoreFilters();
                return false;
            }
        }

        if (!IsCurrentLoad(generation, scope))
        {
            return false;
        }

        if (!automatic)
        {
            StopRealtime();
            CancelCorrection();
            SelectedRow = null;
            _loadingSheet = true;
            OnPropertyChanged(nameof(IsEditingBlocked));
        }
        using IDisposable? busy = automatic ? null : BeginBusy();
        try
        {
            if (!automatic) { Filter.Page = Page; }
            Task<GradePage> listTask;
            isApplyingLoadScope = true;
            try
            {
                listTask = grades.ListAsync(Filter, loadToken);
            }
            finally
            {
                isApplyingLoadScope = false;
            }
            scope = CaptureScope();
            var result = await listTask.ConfigureAwait(true);
            if (!IsCurrentLoad(generation, scope))
            {
                return false;
            }

            Dictionary<string, string> studentNames = new(StringComparer.OrdinalIgnoreCase);
            if (students is not null && result.Rows.Count > 0
                && !string.IsNullOrWhiteSpace(scope.SchoolYear) && !string.IsNullOrWhiteSpace(scope.CycleCode))
            {
                string[] codes = result.Rows
                    .Select(row => row.StudentCode)
                    .Where(code => !string.IsNullOrWhiteSpace(code))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var pageNames = await students
                    .ListDisplayNamesAsync(codes, scope.SchoolYear, scope.CycleCode, loadToken).ConfigureAwait(true);
                foreach ((string code, string name) in pageNames)
                {
                    studentNames[code] = name;
                }
            }

            if (!IsCurrentLoad(generation, scope) || !(mayApply?.Invoke() ?? true))
            {
                return false;
            }

            GradeRowViewModel? selected = automatic ? SelectedRow : null;
            Action restoreScroll = OfficeWatchGrid.CaptureScroll(automatic ? _realtimeGrid : null);
            if (!automatic)
            {
                _draft?.Dispose();
                _draft = null;
                _pendingGrades = null;
                DraftStatus = null;
            }
            Rows.Clear();
            foreach (var row in result.Rows)
            {
                studentNames.TryGetValue(row.StudentCode, out string? studentName);
                var vm = new GradeRowViewModel(OnGradeEdited)
                {
                    Id = row.Id,
                    OriginalUpdatedAt = row.UpdatedAt,
                    OriginalGrade = row.Grade,
                    Absence = row.Absence,
                    Assessment = row.Assessment,
                    SubjectCode = row.SubjectCode,
                    StudentCode = row.StudentCode,
                    StudentName = studentName ?? string.Empty,
                    Subject = row.Subject,
                    Semester = row.Semester,
                    Grade = row.Grade,
                };
                vm.MarkClean();
                Rows.Add(vm);
            }
            ClearDirty();

            Total = result.Total;
            TotalPages = Math.Max(1, (int)Math.Ceiling((double)Total / PageSize));
            if (!automatic && Page > TotalPages) { Page = TotalPages; }
            if (selected is not null)
            {
                SelectedRow = Rows.FirstOrDefault(row => selected.Id > 0 ? row.Id == selected.Id
                    : row.StudentCode == selected.StudentCode && row.Assessment == selected.Assessment);
                if (SelectedRow is null) { _realtime?.SelectedRowRemoved(); }
            }
            restoreScroll();

            loadedScope = CaptureScope();
            if (guard is not null)
            {
                var decision = guard.Evaluate(Pencil2.Application.Auth.AcademicWriteIntent.ForGradeEntry(
                    Filter.SchoolYear,
                    section: Filter.ClassName,
                    subjectCode: Filter.Subject,
                    termCode: Filter.Semester));
                IsReadOnly = decision.IsRefused;
                ReadOnlyReason = decision.Reason;
                if (IsReadOnly)
                {
                    StatusMessage = ReadOnlyReason;
                }
                else
                {
                    StatusMessage = Total == 0 ? null : $"{Total} نتيجة";
                }
                OnPropertyChanged(nameof(CanSave));
                OnPropertyChanged(nameof(IsEditingBlocked));
                RaiseCorrectionState();
                RaiseTeacherCorrectionState();
            }
            else
            {
                StatusMessage = Total == 0 ? null : $"{Total} نتيجة";
            }
            if (!automatic)
            {
                await OpenDraftAsync(loadedScope.Value, loadToken);
                if (IsCurrentLoad(generation, loadedScope.Value)) { StartRealtime(loadedScope.Value); }
            }
            return true;
        }
        catch (OperationCanceledException) when (!automatic || loadToken.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            if (!automatic && !correctionDisposed && loadCts?.Token == loadToken) { _loadingSheet = false; }
            OnPropertyChanged(nameof(IsEditingBlocked));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(HasLoadedCurrentScope));
            RaisePagingCommandsChanged();
        }
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        if (!IsScopeComplete)
        {
            StatusMessage = "يرجى إكمال السنة والسلك والقسم والمادة والدورة قبل الحفظ";
            return;
        }

        if (!IsScopeValid)
        {
            StatusMessage = "معايير كشف النقط غير صالحة؛ يرجى الاختيار من القوائم المتاحة";
            return;
        }

        if (IsReadOnly)
        {
            StatusMessage = ReadOnlyReason ?? "الموسم الدراسي مغلق ولا يقبل التعديل.";
            return;
        }

        if (Rows.Count == 0)
        {
            StatusMessage = "لا توجد درجات للحفظ";
            return;
        }

        if (!LoadedScopeMatches)
        {
            StatusMessage = "غيّرت معايير التصفية؛ أعد تحميل كشف النقط قبل الحفظ.";
            return;
        }

        if (_saving || _loadingSheet || _draft is { CanEdit: false }) { return; }
        if (_pendingGrades is { } pending)
        {
            await SendGradesAsync(pending, ct);
            return;
        }

        var dirtyRows = Rows.Where(r => r.IsDirty).ToList();
        if (dirtyRows.Count == 0)
        {
            StatusMessage = "لا توجد تغييرات للحفظ";
            return;
        }

        if (_pilotSession is { IsPilotMode: true }
            && dirtyRows.Any(r => r.Id > 0 && (r.OriginalUpdatedAt is null || r.OriginalUpdatedAt == DateTime.MinValue)))
        {
            StatusMessage = Local("مراجعة السجل غير متاحة. أعد تحميل الكشف قبل الحفظ.",
                "Révision indisponible. Rechargez la feuille avant de sauvegarder.");
            return;
        }
        if (dirtyRows.Any(r => r.HasParseError))
        {
            StatusMessage = "النقطة المدخلة غير صالحة؛ يرجى تصحيح الخطأ قبل الحفظ";
            return;
        }

        // M14: validate all dirty rows before writing. One invalid row must not
        // leave the rows before it persisted.
        var records = new List<GradeRecord>(dirtyRows.Count);
        foreach (var row in dirtyRows)
        {
            var record = new GradeRecord
            {
                Id = row.Id,
                SchoolYear = Filter.SchoolYear,
                CycleCode = Filter.CycleCode,
                StudentCode = row.StudentCode,
                Subject = row.Subject,
                Semester = row.Semester,
                Grade = row.Grade,
                Section = Filter.ClassName,
                SubjectCode = row.SubjectCode,
                Assessment = row.Assessment,
            };

            // DB-03: carry the revision opened with this sheet into the write.
            // A row with no stored record must still be absent when it lands.
            if (row.Id > 0)
            {
                record.ExpectedUpdatedAt =
                    row.OriginalUpdatedAt is { } stamp && stamp != DateTime.MinValue
                        ? stamp
                        : null;
            }
            else
            {
                record.ExpectAbsent = true;
            }
            string? code = GradeEntryValidation.Validate(record);
            if (code is not null)
            {
                StatusMessage = code == StageRuleErrorCodes.InvalidAverage
                    ? $"أدخل نقطة بين 0 و{GradeValues.MaximumForCycle(record.CycleCode)} أو غياباً مبرراً."
                    : StageRuleErrorCodes.GetMessage(code);
                return;
            }

            records.Add(record);
        }

        await SendGradesAsync(new(_draft?.NewOperationId() ?? Guid.NewGuid().ToString("N"), dirtyRows, records,
            dirtyRows.Select(row => row.EditVersion).ToArray()), ct);
    }

    public async Task RefreshFilterOptionsAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(Filter.SchoolYear) && schoolYears is not null)
        {
            Filter.SchoolYear = await schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(Filter.CycleCode) && cycles is not null)
        {
            Filter.CycleCode = await cycles.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        string year = Filter.SchoolYear.Trim();
        string cycle = Filter.CycleCode.Trim();
        IReadOnlyList<GradeRecord> gradeRows = [];

        if (!string.IsNullOrWhiteSpace(year) && !string.IsNullOrWhiteSpace(cycle))
        {
            gradeRows = await grades.ListByYearAsync(year, ct).ConfigureAwait(true);
        }

        Dictionary<string, GradesLookupOption> sections =
            new(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(year) && !string.IsNullOrWhiteSpace(cycle) && sectionStore is not null)
        {
            IReadOnlyList<Pencil2.Domain.Lookups.Section> rows =
                await sectionStore.ListActiveByYearAndCycleAsync(year, cycle, ct).ConfigureAwait(true);
            foreach (Pencil2.Domain.Lookups.Section row in rows)
            {
                string code = row.SectionCode.Trim();
                if (code.Length == 0)
                {
                    continue;
                }

                string label = !string.IsNullOrWhiteSpace(row.RawName)
                    ? row.RawName.Trim()
                    : code;
                sections[code] = new GradesLookupOption(code, label, label, code);
            }
        }

        if (!string.IsNullOrWhiteSpace(year) && !string.IsNullOrWhiteSpace(cycle) && students is not null)
        {
            // Phase 3 (page-data-loading): the roster was read in full only for
            // its distinct section codes. ListSectionLevelsAsync returns the
            // same live (ArchivedAt == null) section set as a distinct server-side
            // projection instead of every student record in the year.
            IReadOnlyList<(string Section, string? Level)> sectionLevels =
                await students.ListSectionLevelsAsync(year, cycle, ct).ConfigureAwait(true);
            foreach ((string section, string? _) in sectionLevels)
            {
                string code = section.Trim();
                if (code.Length > 0)
                {
                    sections.TryAdd(code, new GradesLookupOption(code, code, null, code));
                }
            }
        }

        foreach (GradeRecord row in gradeRows)
        {
            string code = row.Section?.Trim() ?? string.Empty;
            if (code.Length > 0)
            {
                sections.TryAdd(code, new GradesLookupOption(code, code, null, code));
            }
        }

        SectionOptions.Clear();
        foreach (GradesLookupOption option in sections.Values
                     .OrderBy(option => option.LabelAr, StringComparer.OrdinalIgnoreCase))
        {
            SectionOptions.Add(option);
        }

        Dictionary<string, GradesLookupOption> subjects =
            new(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(cycle) && referenceData is not null)
        {
            ReferenceDataCatalogs catalogs =
                await referenceData.GetCatalogsAsync(cycle, ct).ConfigureAwait(true);
            foreach (ReferenceDataSubjectOption subject in catalogs.Subjects)
            {
                string code = subject.Code.Trim();
                string label = subject.Label.Trim();
                if (code.Length == 0 && label.Length == 0)
                {
                    continue;
                }

                string key = label.Length > 0 ? label : code;
                subjects[key] = new GradesLookupOption(
                    code.Length > 0 ? code : key,
                    key,
                    null,
                    key);
            }
        }

        foreach (GradeRecord row in gradeRows)
        {
            string label = row.Subject.Trim();
            if (label.Length == 0)
            {
                continue;
            }

            string code = !string.IsNullOrWhiteSpace(row.SubjectCode)
                ? row.SubjectCode.Trim()
                : SubjectCatalog.ResolveCode(label) ?? string.Empty;
            if (code.Length > 0)
            {
                string? catalogLabel = SubjectCatalog.GetLabel(code);
                if (!string.IsNullOrWhiteSpace(catalogLabel))
                {
                    label = catalogLabel;
                }
            }

            string key = label;
            subjects[key] = new GradesLookupOption(
                code.Length > 0 ? code : key,
                label,
                null,
                label);
        }

        SubjectOptions.Clear();
        foreach (GradesLookupOption option in subjects.Values
                     .OrderBy(option => option.LabelAr, StringComparer.OrdinalIgnoreCase))
        {
            SubjectOptions.Add(option);
        }

        Dictionary<string, GradesLookupOption> semesters = new(StringComparer.OrdinalIgnoreCase)
        {
            ["1"] = new GradesLookupOption("1", "الدورة الأولى", null, "1"),
            ["2"] = new GradesLookupOption("2", "الدورة الثانية", null, "2"),
        };
        foreach (GradeRecord row in gradeRows)
        {
            string semester = row.Semester?.Trim() ?? string.Empty;
            if (semester.Length == 0)
            {
                continue;
            }

            if (!semesters.ContainsKey(semester))
            {
                semesters[semester] = new GradesLookupOption(
                    semester,
                    $"الدورة {semester}",
                    null,
                    semester);
            }
        }

        SemesterOptions.Clear();
        foreach (GradesLookupOption option in semesters.Values
                     .OrderBy(option => option.Value, StringComparer.OrdinalIgnoreCase))
        {
            SemesterOptions.Add(option);
        }

        filterOptionsLoaded = true;
        OnPropertyChanged(nameof(IsScopeComplete));
        OnPropertyChanged(nameof(IsScopeValid));
        OnPropertyChanged(nameof(CanLoad));
        OnPropertyChanged(nameof(CanSave));
        RaisePagingCommandsChanged();
    }

    private async Task GoToPageAsync(int targetPage, CancellationToken ct)
    {
        if (targetPage < 1 || targetPage > TotalPages || targetPage == Page)
        {
            return;
        }

        Page = targetPage;
        await LoadAsync(ct).ConfigureAwait(true);
    }

    private void OnFilterPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GradeFilter.Page))
        {
            if (Filter.Page != page)
            {
                SetProperty(ref page, Filter.Page, nameof(Page));
                if (!isApplyingLoadScope)
                {
                    OnRealtimeSheetScopeChanged();
                }
                OnPropertyChanged(nameof(CanSave));
                OnPropertyChanged(nameof(IsEditingBlocked));
                OnPropertyChanged(nameof(HasLoadedCurrentScope));
                RaiseCorrectionState();
                RaiseTeacherCorrectionState();
            }
        }

        if (e.PropertyName == nameof(GradeFilter.SchoolYear)
            || e.PropertyName == nameof(GradeFilter.CycleCode)
            || e.PropertyName == nameof(GradeFilter.ClassName)
            || e.PropertyName == nameof(GradeFilter.Subject)
            || e.PropertyName == nameof(GradeFilter.Semester))
        {
            if (!isApplyingLoadScope)
            {
                OnRealtimeSheetScopeChanged();
            }
            OnPropertyChanged(nameof(Filter));
            OnPropertyChanged(nameof(SchoolYear));
            OnPropertyChanged(nameof(SchoolYearLabel));
            OnPropertyChanged(nameof(CycleLabel));
            OnPropertyChanged(nameof(HasLoadedCurrentScope));
            OnPropertyChanged(nameof(IsScopeComplete));
            OnPropertyChanged(nameof(IsScopeValid));
            OnPropertyChanged(nameof(CanLoad));
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(IsEditingBlocked));
            RaiseCorrectionState();
            RaiseTeacherCorrectionState();
            if (loadedScope is not null && !LoadedScopeMatches)
            {
                StatusMessage = "غيّرت معايير التصفية؛ أعد تحميل كشف النقط قبل الحفظ.";
            }
            RaisePagingCommandsChanged();
        }
    }

    private static void RefreshRowRevisions(
        List<GradeRowViewModel> rows,
        List<GradeRecord> records,
        IReadOnlyList<GradeWriteResult> results)
    {
        if (results.Count == 0)
        {
            return;
        }

        var byGradeId = new Dictionary<int, GradeWriteResult>();
        foreach (GradeWriteResult result in results)
        {
            if (result.GradeId > 0)
            {
                byGradeId[result.GradeId] = result;
            }
        }

        for (int i = 0; i < rows.Count; i++)
        {
            GradeWriteResult? result = null;
            if (records[i].Id > 0)
            {
                byGradeId.TryGetValue(records[i].Id, out result);
            }

            result ??= i < results.Count ? results[i] : null;
            if (result is null)
            {
                continue;
            }

            if (result.GradeId > 0)
            {
                rows[i].Id = result.GradeId;
            }

            if (result.UpdatedAt is { } stamp)
            {
                rows[i].OriginalUpdatedAt = stamp;
            }
        }
    }

    private GradesSheetScope CaptureScope() => new(
        Filter.SchoolYear,
        Filter.CycleCode,
        Filter.ClassName,
        Filter.Subject,
        Filter.Semester,
        Page);

    private bool LoadedScopeMatches =>
        loadedScope is null || loadedScope.Value == CaptureScope();

    private bool IsCurrentLoad(int generation, GradesSheetScope scope) =>
        generation == loadGeneration
        && scope == CaptureScope()
        && !(loadCts?.IsCancellationRequested ?? true);

    private static bool IsValidSchoolYear(string? value)
    {
        try
        {
            StudentValidation.RequireSchoolYear(value);
            return true;
        }
        catch (Pencil2.Domain.Students.StudentValidationException)
        {
            return false;
        }
    }

    private bool OptionMatches(
        ObservableCollection<GradesLookupOption> options,
        string? selected)
    {
        if (options.Count == 0)
        {
            return !filterOptionsLoaded;
        }

        if (string.IsNullOrWhiteSpace(selected))
        {
            return false;
        }

        return options.Any(option =>
            string.Equals(option.Value, selected, StringComparison.OrdinalIgnoreCase)
            || string.Equals(option.Code, selected, StringComparison.OrdinalIgnoreCase)
            || string.Equals(option.LabelAr, selected, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(option.LabelFr)
                && string.Equals(option.LabelFr, selected, StringComparison.OrdinalIgnoreCase)));
    }

    private void RaisePagingCommandsChanged()
    {
        OnPropertyChanged(nameof(IsScopeComplete));
        OnPropertyChanged(nameof(IsScopeValid));
        OnPropertyChanged(nameof(CanLoad));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
        (LoadCommand as IRelayCommand)?.NotifyCanExecuteChanged();
        (SaveCommand as IRelayCommand)?.NotifyCanExecuteChanged();
        prevPageCommand.NotifyCanExecuteChanged();
        nextPageCommand.NotifyCanExecuteChanged();
        goToPageCommand.NotifyCanExecuteChanged();
    }

    public override void Dispose()
    {
        StopRealtime();
        _draft?.Dispose();
        Filter.PropertyChanged -= OnFilterPropertyChanged;
        correctionDisposed = true;
        CancelCorrection();
        CancelTeacherCorrection();
        if (schoolYears is not null)
        {
            schoolYears.ActiveYearChanged -= InvalidateCorrectionForYear;
        }
        if (correctionSession is AppSession appSession)
        {
            appSession.ContextChanged -= InvalidateCorrectionContext;
        }
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = null;
        base.Dispose();
    }
}

public sealed class StudentResultRow
{
    public string StudentCode { get; set; } = string.Empty;
    public string StudentName { get; set; } = string.Empty;
    public string Term1Text { get; set; } = GradeValues.AveragePlaceholder;
    public string Term2Text { get; set; } = GradeValues.AveragePlaceholder;
    public string GeneralText { get; set; } = GradeValues.AveragePlaceholder;
    public string? Mention { get; set; }
    public string? Comment { get; set; }
    public string? PassingText { get; set; }
    public ResultMetadata? Metadata { get; set; }
    public bool IsIncomplete { get; set; }
    public string? Section { get; init; }
    public string? LevelCode { get; init; }
    public double? GeneralAverage { get; init; }
    public IReadOnlyList<double?> SubjectAverages { get; init; } = [];
    public double? this[int index] => index >= 0 && index < SubjectAverages.Count ? SubjectAverages[index] : null;
    public double AveragePercent { get; init; }
    public IReadOnlyList<ZeroAssessment> ZeroAssessments { get; init; } = [];
    public bool HasZeroAssessments => ZeroAssessments.Count > 0;
    public string ZeroAssessmentText => HasZeroAssessments
        ? $"{ZeroAssessments.Count} · {string.Join("، ", ZeroAssessments.Select(exam => $"{exam.Subject} د{exam.Semester}"))}"
        : GradeValues.AveragePlaceholder;
}

public sealed partial class GradesResultsViewModel : PageViewModel, IPageActivation
{
    private readonly IGradeGroupedResultsQuery calculationService;
    private readonly ISchoolYearProvider? schoolYears;
    private readonly ICycleProvider? cycles;
    private string schoolYear = string.Empty;
    private string cycleCode = string.Empty;
    private string? statusMessage;
    private string? referencePreviewLabel;
    private bool officialExportBlocked = true;
    private DateOnly? referenceDate;
    private string? referenceDateText;
    private CalculationReferenceDateSelection? referenceDateSelection;
    private string? referenceDateLabel;

    public GradesResultsViewModel(
        IGradeStore gradeStore,
        IStageRuleSetStore ruleStore,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null,
        ICycleProvider? cycles = null,
        TimeProvider? clock = null,
        IStudentRepository? students = null,
        IGradeGroupedResultsQuery? calculationService = null,
        IMassarAverageComparisonService? massarComparisonService = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(gradeStore);
        ArgumentNullException.ThrowIfNull(ruleStore);
        this.calculationService = calculationService
            ?? new ClassResultsCalculationService(gradeStore, ruleStore, students, clock: clock);
        this.massarComparisonService = massarComparisonService;
        this.schoolYears = schoolYears;
        this.cycles = cycles;
        Results = new ObservableCollection<StudentResultRow>();
        RefreshResultsPresentation();
        ComputeCommand = GuardedCommand(
            ct => ComputeAsync(ct), () => !IsBusy && !IsMassarComparisonBusy);
        CompareMassarCommand = GuardedCommand(
            CompareMassarAsync,
            () => !IsBusy && !IsMassarComparisonBusy && this.massarComparisonService is not null);
        CancelMassarComparisonCommand = GuardedSyncCommand(CancelMassarComparison, () => IsMassarComparisonBusy);
        ShowMassarComparisonCommand = GuardedSyncCommand(
            ShowMassarComparison,
            () => HasMassarComparisonReport && !IsMassarComparisonReportVisible
                && !IsBusy && !IsMassarComparisonBusy);
        CloseMassarComparisonCommand = GuardedSyncCommand(
            CloseMassarComparison, () => IsMassarComparisonReportVisible && !IsBusy && !IsMassarComparisonBusy);
        InitializeMassarComparison();
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (schoolYears != null)
        {
            SchoolYear = await schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        if (cycles != null)
        {
            CycleCode = await cycles.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        OnPropertyChanged(nameof(SchoolYear));
        OnPropertyChanged(nameof(CycleCode));
        await ComputeAsync(ct).ConfigureAwait(true);
    }

    public ObservableCollection<StudentResultRow> Results { get; }

    public bool IsEmpty => Results.Count == 0;

    public string SchoolYear
    {
        get => schoolYear;
        set
        {
            if (SetProperty(ref schoolYear, value ?? string.Empty))
            {
                InvalidateMassarComparison();
            }
        }
    }

    public string CycleCode
    {
        get => cycleCode;
        set
        {
            if (SetProperty(ref cycleCode, value ?? string.Empty))
            {
                InvalidateMassarComparison();
            }
        }
    }

    public string? ClassName { get; set; }

    public DateOnly? ReferenceDate
    {
        get => referenceDate;
        set
        {
            if (SetProperty(ref referenceDate, value))
            {
                referenceDateText = value?.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
                OnPropertyChanged(nameof(ReferenceDateText));
                InvalidateMassarComparison();
            }
        }
    }

    public string? ReferenceDateText
    {
        get => referenceDateText;
        set
        {
            if (SetProperty(ref referenceDateText, value))
            {
                DateOnly? parsed = CalculationReferenceDate.TryParseDate(value);
                if (parsed != referenceDate)
                {
                    referenceDate = parsed;
                    OnPropertyChanged(nameof(ReferenceDate));
                }
                InvalidateMassarComparison();
            }
        }
    }

    public CalculationReferenceDateSelection? ReferenceDateSelection
    {
        get => referenceDateSelection;
        private set => SetProperty(ref referenceDateSelection, value);
    }

    public string? ReferenceDateLabel
    {
        get => referenceDateLabel;
        private set => SetProperty(ref referenceDateLabel, value);
    }

    /// <summary>True when ANY row is incomplete or mentions are unavailable: blocks official export.</summary>
    public bool OfficialExportBlocked
    {
        get => officialExportBlocked;
        private set
        {
            if (SetProperty(ref officialExportBlocked, value))
            {
                OnPropertyChanged(nameof(ExportStatusLabel));
            }
        }
    }

    public string ExportStatusLabel => referencePreviewLabel is not null
        ? "معاينة مرجعية · التصدير الرسمي محظور"
        : OfficialExportBlocked ? "التصدير الرسمي: محظور" : "التصدير الرسمي: متاح";

    private void SetReferencePreviewLabel(string? label) =>
        SetProperty(ref referencePreviewLabel, label, nameof(ExportStatusLabel));

    public string? StatusMessage
    {
        get => statusMessage;
        private set => SetProperty(ref statusMessage, value);
    }

    public ICommand ComputeCommand { get; }

    public async Task ComputeAsync(CancellationToken ct = default)
    {
        InvalidateMassarComparison();
        using IDisposable busy = BeginBusy();
        OfficialExportBlocked = true;
        SetReferencePreviewLabel(null);
        try
        {
            ClassResultsOutput output = await calculationService.ComputeGradeGroupedResultsAsync(
                new ClassResultsQuery(SchoolYear, CycleCode, ClassName, ReferenceDate, ReferenceDateText),
                ct).ConfigureAwait(true);

            if (output.IsInvalidReferenceDate)
            {
                Results.Clear();
                ReferenceDateSelection = null;
                ReferenceDateLabel = "تاريخ غير صالح";
                OfficialExportBlocked = true;
                StatusMessage = "أدخل تاريخاً صالحاً للحساب، أو اترك الحقل فارغاً لاستخدام التاريخ الافتراضي المبيّن.";
                return;
            }

            ReferenceDateSelection = output.ReferenceDateSelection;
            ReferenceDateLabel = output.ReferenceDateLabel;
            OnPropertyChanged(nameof(ReferenceDateLabel));
            OnPropertyChanged(nameof(ReferenceDateSelection));
            sectionLevels = output.SectionLevels;

            if (output.GradeReadException is { } gradeReadException)
            {
                Results.Clear();
                UserError gradeReadError = DescribeError(gradeReadException);
                StatusMessage = "تعذر تحميل جميع النقط اللازمة للحساب." + gradeReadError.ReferenceSuffix;
                return;
            }

            UserError? lookupError = null;
            if (output.StudentLookupException is not null)
            {
                UserError lookupErr = DescribeError(output.StudentLookupException);
                if (lookupErr.Kind != ErrorKind.Cancelled)
                {
                    lookupError = lookupErr;
                    StatusMessage = lookupErr.Message;
                }
            }

            Results.Clear();
            AnnualSubjectAverage[] subjects = output.Rows.SelectMany(row => row.AnnualSubjectAverages)
                .DistinctBy(subject => subject.Key, StringComparer.Ordinal)
                .OrderBy(subject => subject.SubjectCode switch { "ARABIC" => 0, "FRENCH" => 1, _ => 2 })
                .ThenBy(subject => subject.Subject, StringComparer.Create(CultureInfo.GetCultureInfo("ar"), true))
                .ToArray();
            foreach (ComputedStudentResult row in output.Rows)
            {
                var subjectAverages = row.AnnualSubjectAverages.ToDictionary(subject => subject.Key, StringComparer.Ordinal);
                Results.Add(new StudentResultRow
                {
                    StudentCode = row.StudentCode,
                    StudentName = row.StudentName,
                    Term1Text = row.Term1Text,
                    Term2Text = row.Term2Text,
                    GeneralText = row.GeneralText,
                    Mention = row.Mention,
                    Comment = row.Comment,
                    PassingText = row.PassingText,
                    Metadata = row.Metadata,
                    IsIncomplete = row.IsIncomplete,
                    Section = row.Section,
                    LevelCode = row.LevelCode,
                    GeneralAverage = row.GeneralAverage,
                    SubjectAverages = subjects.Select(subject =>
                        subjectAverages.GetValueOrDefault(subject.Key)?.Average is { } average
                            && GradeValues.IsInRange(average, CycleCode) ? (double?)average : null).ToArray(),
                    AveragePercent = 100 * Math.Clamp((row.GeneralAverage ?? 0) / GradeValues.MaximumForCycle(CycleCode), 0, 1),
                    ZeroAssessments = row.ZeroAssessments,
                });
            }
            SubjectColumns = subjects.Select(subject => subject.Subject).ToArray();

            OfficialExportBlocked = output.OfficialExportBlocked || lookupError is not null;
            if (lookupError is not null)
            {
                StatusMessage = lookupError.Message;
            }
            else if (Results.Count == 0)
            {
                StatusMessage = "لا توجد نقط للمراقبة المستمرة في السنة الدراسية والسلك المحددين.";
            }
            else if (output.RuleSet?.ReferencePreviewLabel is { } previewLabel)
            {
                SetReferencePreviewLabel(previewLabel);
                StatusMessage = previewLabel + ". التصدير الرسمي يتطلب قواعد محفوظة لهذه السنة.";
            }
            else if (OfficialExportBlocked)
            {
                if (output.ReferenceDateSelection?.IsHistoricalDefault == true
                    && output.RulesAvailable
                    && output.PolicyAvailable
                    && Results.All(r => !r.IsIncomplete))
                {
                    StatusMessage = $"{Results.Count} نتيجة جاهزة (معاينة تاريخية — التصدير الرسمي محظور: يتطلب تاريخ حساب صريح)";
                }
                else
                {
                    StatusMessage = "التصدير الرسمي محظور: نتائج ناقصة أو قواعد غير متوفرة";
                }
            }
            else
            {
                StatusMessage = $"{Results.Count} نتيجة جاهزة";
            }
        }
        finally
        {
            if (Results.Count == 0)
            {
                SubjectColumns = [];
            }
            OnPropertyChanged(nameof(SubjectColumns));
            RefreshResultsPresentation();
            OnPropertyChanged(nameof(IsEmpty));
        }
    }
}
