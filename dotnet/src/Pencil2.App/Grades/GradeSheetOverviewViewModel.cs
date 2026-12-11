using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;

namespace Pencil2.App.Grades;

/// <summary>Read-only server overview of one section's grade records for a data school year and semester.</summary>
public sealed class GradeSheetOverviewViewModel : PageViewModel, IPageActivation
{
    /// <summary>Local picker value meaning "no subject filter". It is never sent to the server.</summary>
    public const string AllSubjectsValue = "*";

    private readonly IGradeSheetOverviewClient _client;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly ICycleProvider? _cycles;
    private readonly IAsyncRelayCommand _loadCommand;
    private readonly RelayCommand _saveCommand;
    private readonly RelayCommand _issueResultsCommand;
    private readonly RelayCommand _openResultsCommand;
    private CancellationTokenSource? _loadCts;
    private int _generation;
    private bool _disposed;
    private string _schoolYear = string.Empty;
    private string _cycleCode = string.Empty;
    private string? _selectedSection;
    private string _selectedSubject = AllSubjectsValue;
    private string? _selectedSemester;
    private string? _statusMessage;
    private int _totalStudents;
    private int _recordedMarksCount;
    private LoadedOverview? _loaded;

    public GradeSheetOverviewViewModel(
        IGradeSheetOverviewClient client,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null,
        ICycleProvider? cycles = null)
        : base(errors)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _schoolYears = schoolYears;
        _cycles = cycles;
        _loadCommand = GuardedCommand(LoadAsync, () => CanLoad);
        LoadCommand = _loadCommand;
        _saveCommand = new RelayCommand(() => { }, () => false);
        _issueResultsCommand = new RelayCommand(() => { }, () => false);
        _openResultsCommand = new RelayCommand(() => { }, () => false);
        SaveCommand = _saveCommand;
        IssueResultsCommand = _issueResultsCommand;
        OpenResultsCommand = _openResultsCommand;
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        CancellationToken token = BeginOperation(ct);
        int generation = _generation;
        if (_schoolYears is not null)
        {
            SchoolYear = await _schoolYears.GetActiveAsync(token).ConfigureAwait(true) ?? string.Empty;
        }

        if (_cycles is not null)
        {
            CycleCode = await _cycles.GetActiveAsync(token).ConfigureAwait(true) ?? string.Empty;
        }

        if (!IsCurrent(generation))
        {
            return;
        }

        await RefreshScopeAsync(generation, token).ConfigureAwait(true);
    }

    // The commands are always present and disabled. Touching them keeps these
    // bindings as instance properties without opening a write path.
    public bool IsReadOnly => _saveCommand is not null;

    public bool IsEditingBlocked => _saveCommand is not null;

    public bool SupportsWrites => PilotGradeSheetCapabilities.WritesSupported && _saveCommand is null;

    public bool SupportsResults => PilotGradeSheetCapabilities.ResultsSupported && _saveCommand is null;

    public bool SupportsIssuance => PilotGradeSheetCapabilities.IssuanceSupported && _saveCommand is null;

    public bool CanSave => _saveCommand is null;

    public bool CanIssueResults => _issueResultsCommand is null;

    public bool CanOpenResults => _openResultsCommand is null;

    public ObservableCollection<GradesLookupOption> SectionOptions { get; } = [];

    public ObservableCollection<GradesLookupOption> SubjectOptions { get; } = [];

    public ObservableCollection<GradesLookupOption> SemesterOptions { get; } = [];

    public ObservableCollection<GradeSheetOverviewRow> OverviewRows { get; } = [];

    public bool IsEmpty => OverviewRows.Count == 0;

    public bool HasLoadedCurrentScope => _loaded is not null && LoadedScopeMatches;

    public string SchoolYear
    {
        get => _schoolYear;
        private set
        {
            if (SetProperty(ref _schoolYear, value))
            {
                OnPropertyChanged(nameof(SchoolYearLabel));
                OnPropertyChanged(nameof(CanLoad));
                OnPropertyChanged(nameof(ScopeSummary));
                _loadCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string SchoolYearLabel => string.IsNullOrWhiteSpace(SchoolYear)
        ? string.Empty
        : $"سنة البيانات {SchoolYear}";

    public string CycleCode
    {
        get => _cycleCode;
        private set
        {
            if (SetProperty(ref _cycleCode, value))
            {
                OnPropertyChanged(nameof(CycleLabel));
                OnPropertyChanged(nameof(ScopeSummary));
            }
        }
    }

    public string CycleLabel => AppSession.GetCycleLabel(CycleCode)
        ?? (string.IsNullOrWhiteSpace(CycleCode) ? "غير محدد" : CycleCode);

    public string? SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (SetProperty(ref _selectedSection, value))
            {
                NotifySelectionChanged();
            }
        }
    }

    public string SelectedSubject
    {
        get => _selectedSubject;
        set
        {
            string resolved = string.IsNullOrWhiteSpace(value) ? AllSubjectsValue : value;
            if (SetProperty(ref _selectedSubject, resolved))
            {
                NotifySelectionChanged();
            }
        }
    }

    public string? SelectedSemester
    {
        get => _selectedSemester;
        set
        {
            if (SetProperty(ref _selectedSemester, value))
            {
                NotifySelectionChanged();
            }
        }
    }

    public int TotalStudents
    {
        get => _totalStudents;
        private set
        {
            if (SetProperty(ref _totalStudents, value))
            {
                OnPropertyChanged(nameof(ScopeSummary));
            }
        }
    }

    public int RecordedMarksCount
    {
        get => _recordedMarksCount;
        private set
        {
            if (SetProperty(ref _recordedMarksCount, value))
            {
                OnPropertyChanged(nameof(ScopeSummary));
            }
        }
    }

    public string ScopeSummary => HasLoadedCurrentScope
        ? $"السلك: {CycleLabel} · عدد التلاميذ: {TotalStudents} · النقط المسجلة: {RecordedMarksCount}"
        : $"السلك: {CycleLabel}";

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool CanLoad => HasCompleteSelection && !IsBusy;

    public ICommand LoadCommand { get; }

    public ICommand SaveCommand { get; }

    public ICommand IssueResultsCommand { get; }

    public ICommand OpenResultsCommand { get; }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        CancellationToken token = BeginOperation(ct);
        if (!HasCompleteSelection)
        {
            StatusMessage = "اختر القسم والدورة من القوائم المسجلة.";
            return;
        }

        using IDisposable busy = BeginBusy();
        _loadCommand.NotifyCanExecuteChanged();
        try
        {
            await LoadOverviewCoreAsync(_generation, token).ConfigureAwait(true);
        }
        finally
        {
            _loadCommand.NotifyCanExecuteChanged();
        }
    }

    public override void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        base.Dispose();
    }

    private async Task RefreshScopeAsync(int generation, CancellationToken ct)
    {
        if (!IsValidSchoolYear(SchoolYear))
        {
            StatusMessage = "يرجى تحديد سنة البيانات قبل تحميل كشف النقط.";
            ClearSheet();
            return;
        }

        using IDisposable busy = BeginBusy();
        _loadCommand.NotifyCanExecuteChanged();
        try
        {
            GradeSheetOverviewScopeResponse scope = await _client.GetScopeAsync(SchoolYear, ct).ConfigureAwait(true);
            if (!IsCurrent(generation))
            {
                return;
            }

            ApplyScope(scope);
            if (TryApplyBundledSheet(scope))
            {
                StatusMessage = OverviewRows.Count == 0
                    ? "لا توجد نقط للنطاق المحدد."
                    : "تم تحميل كشف النقط.";
                return;
            }

            ClearSheet();
            if (HasCompleteSelection)
            {
                await LoadOverviewCoreAsync(generation, ct).ConfigureAwait(true);
                return;
            }

            StatusMessage = SectionOptions.Count == 0
                ? "لا توجد أقسام مسجلة لهذا السلك والسنة."
                : SemesterOptions.Count == 0
                    ? "لا توجد دورة مسجلة للنقط في هذا النطاق."
                    : "اختر القسم والدورة من القوائم المسجلة، ثم حمّل الكشف.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Pencil2ApiException ex)
        {
            if (IsCurrent(generation))
            {
                ClearSheet();
                StatusMessage = Describe(ex);
            }
        }
        catch (AuthorizationException ex)
        {
            if (IsCurrent(generation))
            {
                ClearSheet();
                StatusMessage = string.IsNullOrWhiteSpace(ex.Message)
                    ? "يلزم تسجيل الدخول إلى الخادم قبل تحميل كشف النقط."
                    : ex.Message;
            }
        }
        finally
        {
            _loadCommand.NotifyCanExecuteChanged();
        }
    }

    private async Task LoadOverviewCoreAsync(int generation, CancellationToken ct)
    {
        if (!HasCompleteSelection || SelectedSection is null || SelectedSemester is null)
        {
            return;
        }

        if (!int.TryParse(SelectedSemester, NumberStyles.Integer, CultureInfo.InvariantCulture, out int semester))
        {
            StatusMessage = "اختر الدورة الأولى أو الدورة الثانية.";
            return;
        }

        string? subject = string.Equals(SelectedSubject, AllSubjectsValue, StringComparison.Ordinal)
            ? null
            : SelectedSubject;
        try
        {
            GradesSheetOverviewResponse sheet = await _client.GetOverviewAsync(
                SchoolYear,
                SelectedSection,
                semester,
                subject,
                ct).ConfigureAwait(true);
            if (!IsCurrent(generation))
            {
                return;
            }

            ApplySheet(sheet, subject);
            StatusMessage = OverviewRows.Count == 0
                ? "لا توجد نقط للنطاق المحدد."
                : "تم تحميل كشف النقط.";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Pencil2ApiException ex)
        {
            if (IsCurrent(generation))
            {
                ClearSheet();
                StatusMessage = Describe(ex);
            }
        }
        catch (AuthorizationException ex)
        {
            if (IsCurrent(generation))
            {
                ClearSheet();
                StatusMessage = string.IsNullOrWhiteSpace(ex.Message)
                    ? "يلزم تسجيل الدخول إلى الخادم قبل تحميل كشف النقط."
                    : ex.Message;
            }
        }
    }

    private void ApplyScope(GradeSheetOverviewScopeResponse scope)
    {
        if (!string.IsNullOrWhiteSpace(scope.CycleCode))
        {
            CycleCode = scope.CycleCode;
        }

        if (!string.IsNullOrWhiteSpace(scope.SchoolYear))
        {
            SchoolYear = scope.SchoolYear;
        }

        string? previousSection = SelectedSection;
        string? previousSemester = SelectedSemester;
        string previousSubject = SelectedSubject;

        Replace(SectionOptions, scope.Sections
            .Select(section => new GradesLookupOption(section.Code, section.Label, null, section.Code)));
        Replace(SubjectOptions, new[] { new GradesLookupOption(AllSubjectsValue, "كل المواد", null, AllSubjectsValue) }
            .Concat(scope.Subjects.Select(subject => new GradesLookupOption(subject.Code, subject.Label, null, subject.Code))));
        Replace(SemesterOptions, scope.Semesters
            .Select(semester => new GradesLookupOption(
                semester.Semester.ToString(CultureInfo.InvariantCulture),
                semester.Label,
                null,
                semester.Semester.ToString(CultureInfo.InvariantCulture))));

        SelectedSection = ChooseSelection(SectionOptions, previousSection, scope.Sections.Count == 1);
        SelectedSemester = ChooseSemester(previousSemester, scope.Semesters);
        SelectedSubject = OptionMatches(SubjectOptions, previousSubject) ? previousSubject : AllSubjectsValue;
    }

    private bool TryApplyBundledSheet(GradeSheetOverviewScopeResponse scope)
    {
        GradesSheetOverviewResponse? bundled = scope.DefaultSheet;
        if (bundled is null || scope.Sections.Count != 1)
        {
            return false;
        }

        if (!string.Equals(SelectedSubject, AllSubjectsValue, StringComparison.Ordinal))
        {
            return false;
        }

        string semester = bundled.Semester.ToString(CultureInfo.InvariantCulture);
        if (!string.Equals(SelectedSection, bundled.Section, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(SelectedSemester, semester, StringComparison.Ordinal))
        {
            return false;
        }

        ApplySheet(bundled, subject: null);
        return true;
    }

    private void ApplySheet(GradesSheetOverviewResponse sheet, string? subject)
    {
        if (!string.IsNullOrWhiteSpace(sheet.CycleCode))
        {
            CycleCode = sheet.CycleCode;
        }

        if (!string.IsNullOrWhiteSpace(sheet.SchoolYear))
        {
            SchoolYear = sheet.SchoolYear;
        }

        OverviewRows.Clear();
        foreach (GradeSheetRowDto row in sheet.Rows)
        {
            OverviewRows.Add(GradeSheetOverviewRow.FromDto(row));
        }

        TotalStudents = sheet.TotalStudents;
        RecordedMarksCount = sheet.RecordedMarksCount;
        _loaded = new LoadedOverview(sheet.SchoolYear, sheet.Section, sheet.Semester, subject);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasLoadedCurrentScope));
        OnPropertyChanged(nameof(ScopeSummary));
    }

    private void ClearSheet()
    {
        if (OverviewRows.Count > 0)
        {
            OverviewRows.Clear();
        }

        TotalStudents = 0;
        RecordedMarksCount = 0;
        _loaded = null;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasLoadedCurrentScope));
        OnPropertyChanged(nameof(ScopeSummary));
    }

    private string? ChooseSemester(string? previous, IReadOnlyList<GradeSheetSemesterOptionDto> semesters)
    {
        if (OptionMatches(SemesterOptions, previous))
        {
            return SemesterOptions.First(option =>
                string.Equals(option.Value, previous, StringComparison.OrdinalIgnoreCase)).Value;
        }

        if (semesters.Count == 0)
        {
            return null;
        }

        if (semesters.Count == 1)
        {
            return semesters[0].Semester.ToString(CultureInfo.InvariantCulture);
        }

        GradeSheetSemesterOptionDto chosen = semesters
            .OrderByDescending(semester => semester.RecordedMarksCount)
            .ThenBy(semester => semester.Semester)
            .First();
        return chosen.Semester.ToString(CultureInfo.InvariantCulture);
    }

    private static string? ChooseSelection(
        ObservableCollection<GradesLookupOption> options,
        string? previous,
        bool selectWhenSingle)
    {
        GradesLookupOption? match = options.FirstOrDefault(option =>
            string.Equals(option.Value, previous, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            return match.Value;
        }

        if (selectWhenSingle && options.Count == 1)
        {
            return options[0].Value;
        }

        return null;
    }

    private bool HasCompleteSelection =>
        IsValidSchoolYear(SchoolYear)
        && OptionMatches(SectionOptions, SelectedSection)
        && OptionMatches(SemesterOptions, SelectedSemester)
        && OptionMatches(SubjectOptions, SelectedSubject);

    private bool LoadedScopeMatches =>
        _loaded is not null
        && string.Equals(_loaded.SchoolYear, SchoolYear, StringComparison.Ordinal)
        && string.Equals(_loaded.Section, SelectedSection, StringComparison.OrdinalIgnoreCase)
        && string.Equals(
            _loaded.Semester.ToString(CultureInfo.InvariantCulture),
            SelectedSemester,
            StringComparison.Ordinal)
        && string.Equals(_loaded.Subject ?? AllSubjectsValue, SelectedSubject, StringComparison.OrdinalIgnoreCase);

    private void NotifySelectionChanged()
    {
        OnPropertyChanged(nameof(CanLoad));
        OnPropertyChanged(nameof(HasLoadedCurrentScope));
        OnPropertyChanged(nameof(ScopeSummary));
        _loadCommand.NotifyCanExecuteChanged();
    }

    private CancellationToken BeginOperation(CancellationToken ct)
    {
        _generation++;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        return _loadCts.Token;
    }

    private bool IsCurrent(int generation) => !_disposed && generation == _generation;

    private static void Replace(ObservableCollection<GradesLookupOption> target, IEnumerable<GradesLookupOption> options)
    {
        target.Clear();
        foreach (GradesLookupOption option in options)
        {
            target.Add(option);
        }
    }

    private static bool OptionMatches(IEnumerable<GradesLookupOption> options, string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && options.Any(option => string.Equals(option.Value, value, StringComparison.OrdinalIgnoreCase));

    private static bool IsValidSchoolYear(string? value)
    {
        try
        {
            StudentValidation.RequireSchoolYear(value);
            return true;
        }
        catch (StudentValidationException)
        {
            return false;
        }
    }

    private static string Describe(Pencil2ApiException ex) => ex.ErrorCode switch
    {
        "SCHOOL_YEAR_REQUIRED" => "يرجى تحديد سنة البيانات قبل تحميل كشف النقط.",
        "SECTION_REQUIRED" => "اختر قسمًا من الأقسام المسجلة.",
        "INVALID_SEMESTER" => "اختر الدورة الأولى أو الدورة الثانية.",
        "CYCLE_REQUIRED" or "AUTH_REQUIRED" => "يلزم تحديد السلك قبل تحميل كشف النقط.",
        "UNAUTHENTICATED" => "انتهت جلسة الخادم. أعد تسجيل الدخول.",
        _ when (int)ex.StatusCode >= 500 => "تعذر الاتصال بالخادم المركزي.",
        _ when !string.IsNullOrWhiteSpace(ex.Message) => ex.Message,
        _ => "تعذر تحميل كشف النقط من الخادم.",
    };

    private sealed record LoadedOverview(string SchoolYear, string Section, int Semester, string? Subject);
}

/// <summary>One read-only assessment cell on the server grade-sheet overview.</summary>
public sealed class GradeSheetOverviewRow
{
    private GradeSheetOverviewRow(
        long studentId,
        string studentCode,
        string studentName,
        string subjectName,
        string assessmentKey,
        double? score,
        string scoreText,
        bool isAbsent,
        bool isJustifiedAbsence)
    {
        StudentId = studentId;
        StudentCode = studentCode;
        StudentName = studentName;
        SubjectName = subjectName;
        AssessmentKey = assessmentKey;
        Score = score;
        ScoreText = scoreText;
        IsAbsent = isAbsent;
        IsJustifiedAbsence = isJustifiedAbsence;
    }

    public long StudentId { get; }

    public string StudentCode { get; }

    public string StudentName { get; }

    public string SubjectName { get; }

    public string AssessmentKey { get; }

    public double? Score { get; }

    public string ScoreText { get; }

    public bool IsAbsent { get; }

    public bool IsJustifiedAbsence { get; }

    public static GradeSheetOverviewRow FromDto(GradeSheetRowDto row)
    {
        ArgumentNullException.ThrowIfNull(row);
        string assessment = string.IsNullOrWhiteSpace(row.AssessmentKey)
            ? GradeValues.AveragePlaceholder
            : row.AssessmentKey.Trim();
        return new GradeSheetOverviewRow(
            row.StudentId,
            row.StudentCode,
            row.StudentFullName,
            row.SubjectName,
            assessment,
            row.Score,
            FormatScore(row),
            row.IsAbsent,
            row.IsJustifiedAbsence);
    }

    private static string FormatScore(GradeSheetRowDto row)
    {
        if (row.IsJustifiedAbsence)
        {
            return "غياب مبرر";
        }

        if (row.IsAbsent)
        {
            return "غائب";
        }

        return row.Score is double score
            ? score.ToString("0.##", CultureInfo.InvariantCulture)
            : string.Empty;
    }
}
