using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Grades.Documents;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.UI.Controls;

namespace Pencil2.App.Grades;

public sealed record PeriodicLookupOption(
    string Code,
    string LabelAr,
    string? LabelFr,
    string Value)
{
    public override string ToString() => LabelAr;
}

public sealed partial class PeriodicGradeSheetsViewModel : PageViewModel, IPageActivation, IDisposable
{
    public const string GeneralOptionValue = "__GENERAL__";
    private const string UnspecifiedLevel = "__UNSPECIFIED_LEVEL__";

    private static readonly StringComparer ArabicComparer =
        StringComparer.Create(CultureInfo.GetCultureInfo("ar-MA"), ignoreCase: true);

    private readonly PeriodicGradeSheetService _service;
    private readonly IDocumentOutputService? _documents;
    private readonly IPeriodicGradeSheetPrintService? _printer;
    private readonly IPeriodicGradeSheetExcelExporter? _excelExporter;
    private readonly ISchoolIdentityStore? _identityStore;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly ICycleProvider? _cycles;
    private readonly IUserPrompts? _prompts;
    private readonly IMessageService? _messages;
    private readonly TimeProvider _clock;
    private readonly Func<string, string?>? _pickExcelSavePath;

    private PeriodicGradeSheetOptions? _loadedOptions;
    private PeriodicGradeSheetDocumentData? _currentSheet;
    private readonly IAsyncRelayCommand _suggestExamCountCommand;
    private readonly IAsyncRelayCommand _reloadContextCommand;
    private CancellationTokenSource? _reloadCts;
    private int _reloadGeneration;
    private CancellationTokenSource? _suggestionCts;
    private int _suggestionGeneration;
    private bool _suppressSelectionSideEffects;
    private int _previewRevision;
    private bool _isEmptyClass;
    private bool _showSeal;
    private bool _includeIntegratedActivities;
    private bool _includeGuardianSignature;
    private string _schoolYear = string.Empty;
    private string _cycleCode = string.Empty;
    private string? _selectedLevelCode;
    private string? _selectedSectionCode;
    private string? _selectedSemester;
    private string _selectedSubjectCode = GeneralOptionValue;
    private string _selectedTeacherKey = GeneralOptionValue;
    private bool _subjectFromTimetable;
    private bool _teacherFromAssignment;
    private string _examCountText = string.Empty;
    private string? _examCountSuggestionText;
    private string? _assignmentWarningMessage;
    private string? _statusMessage;
    private InfoBarSeverity _statusSeverity = InfoBarSeverity.Info;
    private bool _disposed;

    public PeriodicGradeSheetsViewModel(
        PeriodicGradeSheetService service,
        ICommandErrorSink errors,
        IDocumentOutputService? documents = null,
        IPeriodicGradeSheetPrintService? printer = null,
        IPeriodicGradeSheetExcelExporter? excelExporter = null,
        ISchoolIdentityStore? identityStore = null,
        ISchoolYearProvider? schoolYears = null,
        ICycleProvider? cycles = null,
        IUserPrompts? prompts = null,
        IMessageService? messages = null,
        TimeProvider? clock = null,
        Func<string, string?>? pickExcelSavePath = null)
        : base(errors)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _documents = documents;
        _printer = printer;
        _excelExporter = excelExporter;
        _identityStore = identityStore;
        _schoolYears = schoolYears;
        _cycles = cycles;
        _prompts = prompts;
        _messages = messages;
        _clock = clock ?? TimeProvider.System;
        _pickExcelSavePath = pickExcelSavePath;

        SemesterOptions.Add(new PeriodicLookupOption("1", "الدورة الأولى", "Semestre 1", PeriodicGradeSheetConstants.Semester1));
        SemesterOptions.Add(new PeriodicLookupOption("2", "الدورة الثانية", "Semestre 2", PeriodicGradeSheetConstants.Semester2));

        ResetTeacherOptionsToGeneralOnly();
        ResetSubjectOptionsToGeneralOnly();

        GeneratePreviewCommand = GuardedCommand(ct => GeneratePreviewAsync(ct), () => CanGenerate);
        PreviewPdfCommand = GuardedCommand(ct => PreviewPdfAsync(ct), () => CanOutput);
        PrintCommand = GuardedCommand(ct => PrintAsync(ct), () => CanOutput);
        ExportExcelCommand = GuardedCommand(ct => ExportExcelAsync(ct), () => CanExportExcel);
        UseAssignmentCommand = GuardedSyncCommand<PeriodicTeachingAssignmentOption>(ApplyAssignment);
        ResetToGeneralSheetCommand = GuardedSyncCommand(ResetToGeneralSheet, () => !IsBusy && !IsGeneralSheetMode);
        _suggestExamCountCommand = GuardedCommand(
            ct => RefreshExamCountSuggestionAsync(ct),
            options: AsyncRelayCommandOptions.AllowConcurrentExecutions);
        _reloadContextCommand = GuardedCommand(
            ct => ReloadContextAsync(ct),
            options: AsyncRelayCommandOptions.AllowConcurrentExecutions);

        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(IsBusy))
            {
                RaiseCommandStates();
            }
        };

        if (_schoolYears is not null)
        {
            _schoolYears.ActiveYearChanged += OnActiveYearChanged;
        }

        if (_cycles is AppSession appSession)
        {
            appSession.ContextChanged += OnSessionContextChanged;
        }
    }

    public IReadOnlyList<PeriodicLookupOption> LevelOptions { get; private set; } = [];
    public IReadOnlyList<PeriodicLookupOption> SectionOptions { get; private set; } = [];
    public ObservableCollection<PeriodicLookupOption> SemesterOptions { get; } = [];
    public ObservableCollection<PeriodicLookupOption> SubjectOptions { get; } = [];
    public ObservableCollection<PeriodicLookupOption> TeacherOptions { get; } = [];
    public ObservableCollection<PeriodicTeachingAssignmentOption> ClassAssignments { get; } = [];
    public ObservableCollection<PeriodicGradeSheetStudentRow> PreviewStudents { get; } = [];

    public IAsyncRelayCommand GeneratePreviewCommand { get; }
    public IAsyncRelayCommand PreviewPdfCommand { get; }
    public IAsyncRelayCommand PrintCommand { get; }
    public IAsyncRelayCommand ExportExcelCommand { get; }
    public IRelayCommand<PeriodicTeachingAssignmentOption> UseAssignmentCommand { get; }
    public IRelayCommand ResetToGeneralSheetCommand { get; }

    public string SchoolYear
    {
        get => _schoolYear;
        private set
        {
            if (SetProperty(ref _schoolYear, value))
            {
                OnPropertyChanged(nameof(SchoolYearLabel));
                InvalidatePreview();
                RaiseCommandStates();
            }
        }
    }

    public string SchoolYearLabel => string.IsNullOrWhiteSpace(SchoolYear)
        ? string.Empty
        : $"سنة البيانات: {SchoolYear}";

    public string CycleCode
    {
        get => _cycleCode;
        private set
        {
            if (SetProperty(ref _cycleCode, value))
            {
                OnPropertyChanged(nameof(CycleLabel));
                InvalidatePreview();
                RaiseCommandStates();
            }
        }
    }

    public string CycleLabel => AppSession.GetCycleLabel(CycleCode) ?? "غير محدد";

    public string? SelectedLevelCode
    {
        get => _selectedLevelCode;
        set
        {
            if (!_suppressSelectionSideEffects && SetProperty(ref _selectedLevelCode, value))
            {
                UpdateSelectionFromTimetable(selectUniqueSection: true);
            }
        }
    }

    public string? SelectedSectionCode
    {
        get => _selectedSectionCode;
        set
        {
            if (!_suppressSelectionSideEffects && SetProperty(ref _selectedSectionCode, value))
            {
                UpdateSelectionFromTimetable(selectUniqueSection: false);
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
                InvalidatePreview();
                OnPropertyChanged(nameof(CanEnterExamCount));
                RaiseCommandStates();
            }
        }
    }

    public string SelectedSubjectCode
    {
        get => _selectedSubjectCode;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? GeneralOptionValue : value.Trim();
            if (!_suppressSelectionSideEffects && SetProperty(ref _selectedSubjectCode, normalized))
            {
                _subjectFromTimetable = false;
                _suppressSelectionSideEffects = true;
                try
                {
                    RefreshTeacherOptionsForCurrentSelection();
                    AutoSelectMatchingTeacherIfUnique();
                }
                finally
                {
                    _suppressSelectionSideEffects = false;
                }
                OnWorksheetSelectionChanged();
            }
        }
    }

    public string SelectedTeacherKey
    {
        get => _selectedTeacherKey;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? GeneralOptionValue : value.Trim();
            if (!_suppressSelectionSideEffects && SetProperty(ref _selectedTeacherKey, normalized))
            {
                _teacherFromAssignment = false;
                UpdateSelectionFromTimetable(selectUniqueSection: true);
            }
        }
    }

    public string ExamCountText
    {
        get => _examCountText;
        set
        {
            if (SetProperty(ref _examCountText, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(ParsedExamCount));
                OnPropertyChanged(nameof(HasValidExamCount));
                OnPropertyChanged(nameof(ExamCountError));
                InvalidatePreview();
                RaiseCommandStates();
            }
        }
    }

    public int? ParsedExamCount =>
        int.TryParse(ImportNormalizer.ToLatinDigits(ExamCountText), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count)
        && count >= PeriodicGradeSheetConstants.MinExamCount
        && count <= PeriodicGradeSheetConstants.MaxExamCount
            ? count
            : null;

    public bool HasValidExamCount => ParsedExamCount.HasValue;

    public string? ExamCountError => !string.IsNullOrWhiteSpace(ExamCountText) && !HasValidExamCount
        ? "أدخل عددًا صحيحًا من 1 إلى 12."
        : null;

    public bool IncludeIntegratedActivities
    {
        get => _includeIntegratedActivities;
        set
        {
            if (SetProperty(ref _includeIntegratedActivities, value))
            {
                InvalidatePreview();
            }
        }
    }

    public bool IncludeGuardianSignature
    {
        get => _includeGuardianSignature;
        set
        {
            if (SetProperty(ref _includeGuardianSignature, value))
            {
                InvalidatePreview();
            }
        }
    }

    public bool ShowSeal
    {
        get => _showSeal;
        set => SetProperty(ref _showSeal, value);
    }

    public bool IsGeneralSheetMode =>
        IsGeneralValue(SelectedSubjectCode) && IsGeneralValue(SelectedTeacherKey);

    public string? ExamCountSuggestionText
    {
        get => _examCountSuggestionText;
        private set => SetProperty(ref _examCountSuggestionText, value);
    }

    public string? AssignmentWarningMessage
    {
        get => _assignmentWarningMessage;
        private set => SetProperty(ref _assignmentWarningMessage, value);
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public InfoBarSeverity StatusSeverity
    {
        get => _statusSeverity;
        private set => SetProperty(ref _statusSeverity, value);
    }

    public PeriodicGradeSheetDocumentData? CurrentSheet
    {
        get => _currentSheet;
        private set
        {
            if (SetProperty(ref _currentSheet, value))
            {
                OnPropertyChanged(nameof(SheetSummaryText));
                RaiseCommandStates();
            }
        }
    }

    public bool IsEmptyClass
    {
        get => _isEmptyClass;
        private set
        {
            if (SetProperty(ref _isEmptyClass, value))
            {
                OnPropertyChanged(nameof(EmptyTitleText));
                OnPropertyChanged(nameof(EmptyDescriptionText));
            }
        }
    }

    public bool IsPreviewEmpty => PreviewStudents.Count == 0;

    public bool HasClassAssignments => ClassAssignments.Count > 0;

    public bool HasSelectedLevel => !string.IsNullOrWhiteSpace(SelectedLevelCode);

    public bool CanEnterExamCount => HasSelectedLevel
        && !string.IsNullOrWhiteSpace(SelectedSectionCode)
        && SelectedSemester is PeriodicGradeSheetConstants.Semester1 or PeriodicGradeSheetConstants.Semester2;

    public string EmptyTitleText => IsEmptyClass
        ? "القسم المحدد لا يضم أي تلميذ مسجّل"
        : "معاينة ورقة التنقيط";

    public string EmptyDescriptionText => IsEmptyClass
        ? "اختر قسمًا آخر أو راجع لائحة التلاميذ لسنة البيانات المحددة."
        : "اختر المستوى والقسم والدورة، وحدد عدد الفروض، ثم اضغط على «معاينة الورقة».";

    public string SheetSummaryText => CurrentSheet is null
        ? string.Empty
        : string.Join(" | ", new[]
        {
            CurrentSheet.Section,
            CurrentSheet.SemesterLabel,
            CurrentSheet.SubjectLabel,
            CurrentSheet.TeacherName,
            CurrentSheet.IsGeneralSheet ? "ورقة عامة" : null,
            $"{CurrentSheet.Students.Count} تلميذ(ة)",
        }.Where(label => !string.IsNullOrWhiteSpace(label)));

    public bool CanGenerate =>
        !IsBusy
        && !string.IsNullOrWhiteSpace(SchoolYear)
        && !string.IsNullOrWhiteSpace(CycleCode)
        && CanEnterExamCount
        && HasValidExamCount;

    public bool CanOutput =>
        CanGenerate
        && !IsEmptyClass;

    public bool CanExportExcel =>
        CanOutput
        && _excelExporter is not null;

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        await ReloadContextAsync(ct).ConfigureAwait(true);
    }

    public async Task ReloadContextAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        int generation = ++_reloadGeneration;
        _reloadCts?.Cancel();
        _reloadCts?.Dispose();
        _reloadCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken reloadToken = _reloadCts.Token;

        string year = _schoolYears is not null
            ? (await _schoolYears.GetActiveAsync(reloadToken).ConfigureAwait(true) ?? string.Empty)
            : SchoolYear;
        if (IsStaleReload(generation, reloadToken))
        {
            return;
        }

        string cycle = _cycles is not null
            ? (await _cycles.GetActiveAsync(reloadToken).ConfigureAwait(true) ?? string.Empty)
            : CycleCode;
        if (IsStaleReload(generation, reloadToken))
        {
            return;
        }

        SchoolYear = year.Trim();
        CycleCode = cycle.Trim();
        await LoadOptionsCoreAsync(generation, reloadToken).ConfigureAwait(true);
    }

    public Task LoadOptionsAsync(CancellationToken ct = default)
    {
        int generation = ++_reloadGeneration;
        _reloadCts?.Cancel();
        _reloadCts?.Dispose();
        _reloadCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        return LoadOptionsCoreAsync(generation, _reloadCts.Token);
    }

    private async Task LoadOptionsCoreAsync(int generation, CancellationToken ct)
    {
        if (IsStaleReload(generation, ct))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(SchoolYear) || string.IsNullOrWhiteSpace(CycleCode))
        {
            ApplyLoadedOptions(null);
            await RefreshExamCountSuggestionAsync(ct).ConfigureAwait(true);
            SetStatus("يرجى تحديد السنة الدراسية والسلك أولاً.", InfoBarSeverity.Warning);
            RaiseCommandStates();
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            if (_loadedOptions is not null && (!SameCode(_loadedOptions.SchoolYear, SchoolYear)
                || !SameCode(_loadedOptions.CycleCode, CycleCode)))
            {
                ApplyLoadedOptions(null);
                await RefreshExamCountSuggestionAsync(ct).ConfigureAwait(true);
            }

            PeriodicGradeSheetOptions options = await _service.LoadOptionsAsync(SchoolYear, ct).ConfigureAwait(true);
            if (IsStaleReload(generation, ct))
            {
                return;
            }

            ApplyLoadedOptions(options);
            await RefreshExamCountSuggestionAsync(ct).ConfigureAwait(true);
            if (IsStaleReload(generation, ct))
            {
                return;
            }

            if (options.Sections.Count == 0)
            {
                SetStatus("لا توجد أقسام نشطة في سنة البيانات والسلك المحددين.", InfoBarSeverity.Warning);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            RaiseCommandStates();
        }
    }

    private bool IsStaleReload(int generation, CancellationToken ct) =>
        _disposed || generation != _reloadGeneration || ct.IsCancellationRequested;

    private void ApplyLoadedOptions(PeriodicGradeSheetOptions? options)
    {
        bool sameContext = options is not null && _loadedOptions is not null
            && SameCode(options.SchoolYear, _loadedOptions.SchoolYear)
            && SameCode(options.CycleCode, _loadedOptions.CycleCode);
        _loadedOptions = options;
        _suppressSelectionSideEffects = true;
        try
        {
            if (!sameContext)
            {
                _selectedLevelCode = null;
                _selectedSectionCode = null;
                _selectedSemester = null;
                _selectedTeacherKey = GeneralOptionValue;
                _selectedSubjectCode = GeneralOptionValue;
                _subjectFromTimetable = false;
                _teacherFromAssignment = false;
                OnPropertyChanged(nameof(SelectedSemester));
            }

            RefreshLevelAndSubjectOptions(options);
            RefreshSectionOptions(selectUniqueSection: false);
            RefreshTimetableSubject();
            RefreshClassAssignments();
            RefreshTeacherOptionsForCurrentSelection();
        }
        finally
        {
            _suppressSelectionSideEffects = false;
        }

        NotifyWorksheetSelectionChanged();
    }

    private void RefreshLevelAndSubjectOptions(PeriodicGradeSheetOptions? options)
    {
        LevelOptions = (options?.Sections ?? [])
            .GroupBy(LevelKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => new PeriodicLookupOption(string.Empty,
                group.Select(s => s.LevelLabel).FirstOrDefault(label => label is not null)
                ?? (group.Key == UnspecifiedLevel ? "مستوى غير محدد" : group.Key), null, group.Key))
            .OrderBy(level => level.Value, StringComparer.Ordinal)
            .ToArray();
        _selectedLevelCode = LevelOptions.FirstOrDefault(level => SameCode(level.Value, SelectedLevelCode))?.Value;
        OnPropertyChanged(nameof(LevelOptions));
        OnPropertyChanged(nameof(SelectedLevelCode));

        ResetSubjectOptionsToGeneralOnly();
        foreach (PeriodicSubjectOption subject in options?.Subjects ?? [])
        {
            SubjectOptions.Add(new PeriodicLookupOption(string.Empty, subject.Label, subject.SubjectCode, subject.SubjectCode));
        }
        _selectedSubjectCode = SubjectOptions.FirstOrDefault(subject => SameCode(subject.Value, SelectedSubjectCode))?.Value
            ?? GeneralOptionValue;
        OnPropertyChanged(nameof(SelectedSubjectCode));
    }

    public async Task GeneratePreviewAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            PeriodicGradeSheetDocumentData? sheet = await BuildFreshSheetAsync(ct).ConfigureAwait(true);
            if (sheet is null)
            {
                return;
            }

            ApplySheetPreview(sheet);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task PreviewPdfAsync(CancellationToken ct = default)
    {
        if (_documents is null)
        {
            SetStatus("خدمة معاينة PDF غير متاحة.", InfoBarSeverity.Warning);
            return;
        }

        using CancellationTokenSource admission = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        using IDisposable busy = BeginBusy();
        try
        {
            int revision = _previewRevision;
            PeriodicGradeSheetDocumentData? sheet = await EnsureFreshSheetForOutputAsync(admission.Token).ConfigureAwait(true);
            if (sheet is null)
            {
                return;
            }

            DocumentBrandingSnapshot? branding = await CaptureBrandingAsync(sheet.SchoolYear, admission.Token).ConfigureAwait(true);
            if (revision != _previewRevision)
            {
                return;
            }

            PdfDocumentMetadata metadata = PeriodicGradeSheetPdfDocument.CreateMetadata(sheet, branding, ShowSeal);
            var document = new PeriodicGradeSheetPdfDocument(metadata, sheet);

            PreviewAdmission result = await _documents.TryOpenPreviewAsync(
                new PdfPreviewRequest(metadata, document, document.InputSize),
                admission.Token).ConfigureAwait(true);

            DocumentPreviewFeedback.NotifyIfClosing(result, _messages, prompts: _prompts);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task PrintAsync(CancellationToken ct = default)
    {
        if (_printer is null)
        {
            SetStatus("خدمة الطباعة غير متاحة.", InfoBarSeverity.Warning);
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            PeriodicGradeSheetDocumentData? sheet = await EnsureFreshSheetForOutputAsync(ct).ConfigureAwait(true);
            if (sheet is null)
            {
                return;
            }

            await _printer.PrintAsync(sheet, ShowSeal, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task ExportExcelAsync(CancellationToken ct = default)
    {
        if (_excelExporter is null)
        {
            SetStatus("خدمة تصدير Excel غير متاحة.", InfoBarSeverity.Warning);
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            int revision = _previewRevision;
            PeriodicGradeSheetDocumentData? sheet = await EnsureFreshSheetForOutputAsync(ct).ConfigureAwait(true);
            if (sheet is null)
            {
                return;
            }

            string suggestedName = BuildSuggestedExcelFileName(sheet);
            string? path = _pickExcelSavePath is not null
                ? _pickExcelSavePath(suggestedName)
                : PickExcelPathWithDialog(suggestedName);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            string? schoolName = null;
            if (_identityStore is not null)
            {
                SchoolIdentity identity = await _identityStore.GetAsync(ct).ConfigureAwait(true);
                schoolName = identity.SchoolName;
            }

            if (revision != _previewRevision)
            {
                return;
            }

            await _excelExporter.ExportAsync(sheet, path, schoolName, ct).ConfigureAwait(true);
            SetStatus($"تم تصدير قالب Excel بنجاح: {Path.GetFileName(path)}", InfoBarSeverity.Success);
            NotifyToast("تم تصدير ورقة العمل Excel بنجاح.", MessageSeverity.Success);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task<PeriodicGradeSheetDocumentData?> EnsureFreshSheetForOutputAsync(CancellationToken ct)
    {
        PeriodicGradeSheetDocumentData? sheet = CurrentSheet;
        if (sheet is null)
        {
            sheet = await BuildFreshSheetAsync(ct).ConfigureAwait(true);
            if (sheet is null)
            {
                return null;
            }

            ApplySheetPreview(sheet);
        }

        if (sheet.IsEmptyClass)
        {
            const string emptyMsg = "القسم المحدد لا يحتوي على تلاميذ؛ لا يمكن إخراج ورقة فارغة.";
            SetStatus(emptyMsg, InfoBarSeverity.Warning);
            NotifyToast(emptyMsg, MessageSeverity.Warning);
            return null;
        }

        return sheet;
    }

    private async Task<PeriodicGradeSheetDocumentData?> BuildFreshSheetAsync(CancellationToken ct)
    {
        if (!HasSelectedLevel)
        {
            SetStatus("يرجى اختيار المستوى أولاً.", InfoBarSeverity.Warning);
            return null;
        }

        if (string.IsNullOrWhiteSpace(SelectedSectionCode))
        {
            SetStatus("يرجى اختيار القسم أولاً.", InfoBarSeverity.Warning);
            return null;
        }

        if (SelectedSemester is not (PeriodicGradeSheetConstants.Semester1 or PeriodicGradeSheetConstants.Semester2))
        {
            SetStatus("يرجى اختيار الدورة.", InfoBarSeverity.Warning);
            return null;
        }

        if (ParsedExamCount is not int examCount)
        {
            SetStatus($"يرجى إدخال عدد فروض صالح بين {PeriodicGradeSheetConstants.MinExamCount} و{PeriodicGradeSheetConstants.MaxExamCount}.", InfoBarSeverity.Warning);
            return null;
        }

        string? subjectCode = IsGeneralValue(SelectedSubjectCode) ? null : SelectedSubjectCode;
        string? subjectLabel = subjectCode is null
            ? null
            : SubjectOptions.FirstOrDefault(s => string.Equals(s.Value, subjectCode, StringComparison.OrdinalIgnoreCase))?.LabelAr ?? subjectCode;

        int? teacherId = ParseTeacherId(SelectedTeacherKey);
        string? teacherName = teacherId is null
            ? null
            : TeacherOptions.FirstOrDefault(t => string.Equals(t.Value, SelectedTeacherKey, StringComparison.OrdinalIgnoreCase))?.LabelAr;

        var request = new PeriodicGradeSheetRequest
        {
            SchoolYear = SchoolYear,
            CycleCode = CycleCode,
            Section = SelectedSectionCode,
            Semester = SelectedSemester,
            SubjectCode = subjectCode,
            SubjectLabel = subjectLabel,
            TeacherId = teacherId,
            TeacherName = teacherName,
            ExamCount = examCount,
            IncludeIntegratedActivities = IncludeIntegratedActivities,
            IncludeGuardianSignature = IncludeGuardianSignature,
        };

        int revision = _previewRevision;
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        PeriodicGradeSheetDocumentData sheet = await _service.BuildSheetAsync(request, linked.Token).ConfigureAwait(true);
        return revision == _previewRevision && !linked.IsCancellationRequested ? sheet : null;
    }

    private void ApplySheetPreview(PeriodicGradeSheetDocumentData sheet)
    {
        CurrentSheet = sheet;
        IsEmptyClass = sheet.IsEmptyClass;
        AssignmentWarningMessage = sheet.AssignmentWarning;

        PreviewStudents.Clear();
        foreach (PeriodicGradeSheetStudentRow row in sheet.Students)
        {
            PreviewStudents.Add(row);
        }

        OnPropertyChanged(nameof(IsPreviewEmpty));

        SetStatus(null, InfoBarSeverity.Info);
    }

    private void InvalidatePreview()
    {
        _previewRevision++;
        CurrentSheet = null;
        IsEmptyClass = false;
        AssignmentWarningMessage = null;
        PreviewStudents.Clear();
        SetStatus(null, InfoBarSeverity.Info);
        OnPropertyChanged(nameof(IsPreviewEmpty));
    }

    private void ApplyAssignment(PeriodicTeachingAssignmentOption? assignment)
    {
        if (assignment is null)
        {
            return;
        }

        _suppressSelectionSideEffects = true;
        try
        {
            string? subjectKey = SubjectOptions.FirstOrDefault(s =>
                (!string.IsNullOrWhiteSpace(assignment.SubjectCode)
                    && string.Equals(s.Value, assignment.SubjectCode, StringComparison.OrdinalIgnoreCase))
                || string.Equals(s.LabelAr, assignment.SubjectLabel, StringComparison.OrdinalIgnoreCase))?.Value;

            if (subjectKey is null && !string.IsNullOrWhiteSpace(assignment.SubjectLabel))
            {
                string code = assignment.SubjectCode ?? assignment.SubjectLabel;
                SubjectOptions.Add(new PeriodicLookupOption(string.Empty, assignment.SubjectLabel, code, code));
                subjectKey = code;
            }

            _subjectFromTimetable = false;
            SetProperty(ref _selectedSubjectCode, subjectKey ?? GeneralOptionValue, nameof(SelectedSubjectCode));
            _teacherFromAssignment = true;
            RefreshTeacherOptionsForCurrentSelection();
            SetProperty(ref _selectedTeacherKey, assignment.TeacherId.ToString(CultureInfo.InvariantCulture), nameof(SelectedTeacherKey));
            RefreshSectionOptions(selectUniqueSection: false);
        }
        finally
        {
            _suppressSelectionSideEffects = false;
        }

        OnWorksheetSelectionChanged();
    }

    private void ResetToGeneralSheet()
    {
        _suppressSelectionSideEffects = true;
        try
        {
            _subjectFromTimetable = false;
            _teacherFromAssignment = false;
            SetProperty(ref _selectedSubjectCode, GeneralOptionValue, nameof(SelectedSubjectCode));
            SetProperty(ref _selectedTeacherKey, GeneralOptionValue, nameof(SelectedTeacherKey));
            RefreshSectionOptions(selectUniqueSection: false);
            RefreshTeacherOptionsForCurrentSelection();
        }
        finally
        {
            _suppressSelectionSideEffects = false;
        }

        OnWorksheetSelectionChanged();
    }

    private void UpdateSelectionFromTimetable(bool selectUniqueSection)
    {
        _suppressSelectionSideEffects = true;
        try
        {
            RefreshSectionOptions(selectUniqueSection);
            RefreshTimetableSubject();
            RefreshClassAssignments();
            RefreshTeacherOptionsForCurrentSelection();
            if (!selectUniqueSection || _teacherFromAssignment)
            {
                AutoSelectMatchingTeacherIfUnique();
            }
        }
        finally
        {
            _suppressSelectionSideEffects = false;
        }
        OnWorksheetSelectionChanged();
    }

    private void RefreshSectionOptions(bool selectUniqueSection)
    {
        var sections = (_loadedOptions?.Sections ?? []).Where(section => SameCode(LevelKey(section), SelectedLevelCode));
        var taughtSections = GetSelectedTeacherLessons().Select(lesson => lesson.SectionCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matchingSections = sections.Where(section => taughtSections.Contains(section.SectionCode)).ToArray();
        if (matchingSections.Length > 0)
        {
            sections = matchingSections;
        }

        var sectionOptions = sections.Select(section => new PeriodicLookupOption(
            string.Empty, section.SectionCode, section.Label == section.SectionCode ? null : section.Label, section.SectionCode)).ToArray();
        string? selected = selectUniqueSection && matchingSections.Length == 1
            ? matchingSections[0].SectionCode
            : sectionOptions.FirstOrDefault(section => SameCode(section.Value, SelectedSectionCode))?.Value;

        if (!SectionOptions.SequenceEqual(sectionOptions))
        {
            SectionOptions = sectionOptions;
            OnPropertyChanged(nameof(SectionOptions));
        }
        _selectedSectionCode = selected;
        OnPropertyChanged(nameof(SelectedSectionCode));
    }

    private IEnumerable<PeriodicTimetableOption> GetSelectedTeacherLessons()
    {
        return !_teacherFromAssignment && ParseTeacherId(SelectedTeacherKey) is int teacherId
            ? (_loadedOptions?.TimetableOptions ?? []).Where(lesson => lesson.TeacherId == teacherId)
            : [];
    }

    private void RefreshTimetableSubject()
    {
        string[] subjects = GetSelectedTeacherLessons()
            .Where(lesson => SameCode(lesson.SectionCode, SelectedSectionCode))
            .Select(lesson => lesson.SubjectCode)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (subjects.Length == 1 && !SameCode(subjects[0], SelectedSubjectCode))
        {
            _subjectFromTimetable = true;
            SetProperty(ref _selectedSubjectCode, subjects[0], nameof(SelectedSubjectCode));
        }
        else if (subjects.Length != 1 && _subjectFromTimetable)
        {
            _subjectFromTimetable = false;
            SetProperty(ref _selectedSubjectCode, GeneralOptionValue, nameof(SelectedSubjectCode));
        }
    }

    private void OnWorksheetSelectionChanged()
    {
        NotifyWorksheetSelectionChanged();
        TriggerExamCountSuggestion();
        RaiseCommandStates();
    }

    private void NotifyWorksheetSelectionChanged()
    {
        OnPropertyChanged(nameof(HasSelectedLevel));
        OnPropertyChanged(nameof(CanEnterExamCount));
        OnPropertyChanged(nameof(IsGeneralSheetMode));
        InvalidatePreview();
    }

    private static string LevelKey(PeriodicSectionOption section) => section.LevelCode ?? UnspecifiedLevel;

    private static bool SameCode(string? first, string? second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private void RefreshClassAssignments()
    {
        ClassAssignments.Clear();
        PeriodicSectionOption? section = _loadedOptions?.Sections.FirstOrDefault(s => SameCode(s.SectionCode, SelectedSectionCode));
        if (_loadedOptions is not null && section is not null)
        {
            foreach (PeriodicTeachingAssignmentOption assignment in _loadedOptions.Assignments
                .Where(a => SameCode(a.Section.Trim(), section.SectionCode) || SameCode(a.Section.Trim(), section.Label)))
            {
                ClassAssignments.Add(assignment);
            }
        }

        OnPropertyChanged(nameof(HasClassAssignments));
    }

    private void RefreshTeacherOptionsForCurrentSelection()
    {
        string previousKey = SelectedTeacherKey;
        ResetTeacherOptionsToGeneralOnly();

        if (_loadedOptions is null)
        {
            return;
        }

        HashSet<int> matchingTeacherIds = new();
        string? subjectCode = IsGeneralValue(SelectedSubjectCode) ? null : SelectedSubjectCode;
        foreach (PeriodicTeachingAssignmentOption assignment in ClassAssignments)
        {
            bool subjectMatches = subjectCode is null
                || string.Equals(assignment.SubjectCode, subjectCode, StringComparison.OrdinalIgnoreCase)
                || string.Equals(assignment.SubjectLabel, subjectCode, StringComparison.OrdinalIgnoreCase);
            if (subjectMatches)
            {
                matchingTeacherIds.Add(assignment.TeacherId);
            }
        }

        List<PeriodicTeacherOption> orderedTeachers = _loadedOptions.Teachers
            .OrderByDescending(t => matchingTeacherIds.Contains(t.TeacherId))
            .ThenBy(t => t.FullName, ArabicComparer)
            .ToList();

        foreach (PeriodicTeacherOption teacher in orderedTeachers)
        {
            string key = teacher.TeacherId.ToString(CultureInfo.InvariantCulture);
            string? detail = teacher.Ppr ?? teacher.Subject;
            if (matchingTeacherIds.Contains(teacher.TeacherId))
            {
                detail = detail is null ? "مكلّف بالقسم" : $"مكلّف بالقسم | {detail}";
            }

            TeacherOptions.Add(new PeriodicLookupOption(
                string.Empty,
                teacher.FullName,
                detail,
                key));
        }

        if (TeacherOptions.Any(t => string.Equals(t.Value, previousKey, StringComparison.OrdinalIgnoreCase)))
        {
            _selectedTeacherKey = previousKey;
            OnPropertyChanged(nameof(SelectedTeacherKey));
        }
        else
        {
            _selectedTeacherKey = GeneralOptionValue;
            OnPropertyChanged(nameof(SelectedTeacherKey));
        }
    }

    private void AutoSelectMatchingTeacherIfUnique()
    {
        if (!_teacherFromAssignment && !IsGeneralValue(SelectedTeacherKey))
        {
            return;
        }

        int[] teacherIds = ClassAssignments
            .Where(a => SameCode(a.SubjectCode, SelectedSubjectCode) || SameCode(a.SubjectLabel, SelectedSubjectCode))
            .Select(a => a.TeacherId)
            .Distinct()
            .ToArray();
        string? key = teacherIds.Length == 1 ? teacherIds[0].ToString(CultureInfo.InvariantCulture) : null;
        _teacherFromAssignment = key is not null && TeacherOptions.Any(option => SameCode(option.Value, key));
        SetProperty(ref _selectedTeacherKey, _teacherFromAssignment ? key! : GeneralOptionValue, nameof(SelectedTeacherKey));
    }

    private void TriggerExamCountSuggestion()
    {
        if (_disposed)
        {
            return;
        }

        _suggestExamCountCommand.Execute(null);
    }

    public async Task RefreshExamCountSuggestionAsync(CancellationToken ct = default)
    {
        int generation = ++_suggestionGeneration;
        _suggestionCts?.Cancel();
        _suggestionCts?.Dispose();
        _suggestionCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken suggestionToken = _suggestionCts.Token;

        if (string.IsNullOrWhiteSpace(SchoolYear) || string.IsNullOrWhiteSpace(SelectedSectionCode))
        {
            ExamCountText = string.Empty;
            ExamCountSuggestionText = null;
            return;
        }

        if (IsGeneralValue(SelectedSubjectCode))
        {
            ExamCountText = string.Empty;
            ExamCountSuggestionText = "أدخل عدد الفروض من 1 إلى 12.";
            return;
        }

        string? subjectLabel = SubjectOptions
            .FirstOrDefault(s => string.Equals(s.Value, SelectedSubjectCode, StringComparison.OrdinalIgnoreCase))
            ?.LabelAr ?? SelectedSubjectCode;

        ExamCountText = string.Empty;
        ExamCountSuggestionText = "جارٍ البحث عن عدد الفروض المقترح…";

        PeriodicExamCountSuggestion suggestion = await _service.SuggestExamCountAsync(
            SchoolYear,
            SelectedSectionCode,
            subjectLabel,
            suggestionToken).ConfigureAwait(true);

        if (_disposed || generation != _suggestionGeneration || suggestionToken.IsCancellationRequested)
        {
            return;
        }

        if (suggestion.HasRule && suggestion.SuggestedExamCount is int count)
        {
            if (ExamCountText.Length == 0)
            {
                ExamCountText = count.ToString(CultureInfo.InvariantCulture);
            }

            ExamCountSuggestionText = $"حسب قواعد السلك: {count} فروض.";
        }
        else
        {
            ExamCountSuggestionText = "لا يوجد عدد مقترح. أدخل العدد من 1 إلى 12.";
        }
    }

    private async Task<DocumentBrandingSnapshot?> CaptureBrandingAsync(string documentSchoolYear, CancellationToken ct)
    {
        if (_identityStore is null)
        {
            return null;
        }

        SchoolIdentity identity = await _identityStore.GetAsync(ct).ConfigureAwait(true);
        return DocumentBrandingSnapshot.FromIdentity(
            identity,
            documentSchoolYear: documentSchoolYear,
            showSeal: ShowSeal);
    }

    private void ResetSubjectOptionsToGeneralOnly()
    {
        SubjectOptions.Clear();
        SubjectOptions.Add(new PeriodicLookupOption(
            string.Empty,
            "بدون مادة",
            "Général / Sans matière",
            GeneralOptionValue));
    }

    private void ResetTeacherOptionsToGeneralOnly()
    {
        TeacherOptions.Clear();
        TeacherOptions.Add(new PeriodicLookupOption(
            string.Empty,
            "بدون أستاذ",
            "Sans enseignant",
            GeneralOptionValue));
    }

    private static bool IsGeneralValue(string? value) =>
        string.IsNullOrWhiteSpace(value)
        || string.Equals(value.Trim(), GeneralOptionValue, StringComparison.OrdinalIgnoreCase);

    private static int? ParseTeacherId(string? key) =>
        !IsGeneralValue(key) && int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && id > 0
            ? id
            : null;

    private static string BuildSuggestedExcelFileName(PeriodicGradeSheetDocumentData sheet)
    {
        string raw = $"ورقة_التنقيط_{sheet.Section}_د{sheet.SemesterCode}_{sheet.SchoolYear}.xlsx";
        char[] invalid = Path.GetInvalidFileNameChars();
        return new string(raw.Select(ch => invalid.Contains(ch) || ch == '/' || ch == '\\' ? '_' : ch).ToArray());
    }

    private static string? PickExcelPathWithDialog(string suggestedFileName)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "Excel Workbook (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx",
            AddExtension = true,
            FileName = suggestedFileName,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private void SetStatus(string? message, InfoBarSeverity severity)
    {
        StatusSeverity = severity;
        StatusMessage = message;
    }

    private void NotifyToast(string message, MessageSeverity severity)
    {
        if (_messages is not null)
        {
            _messages.Toast(message, severity);
        }
        else if (_prompts is not null)
        {
            _prompts.Toast(message, severity == MessageSeverity.Error);
        }
    }

    private void RaiseCommandStates()
    {
        OnPropertyChanged(nameof(CanGenerate));
        OnPropertyChanged(nameof(CanOutput));
        OnPropertyChanged(nameof(CanExportExcel));
        GeneratePreviewCommand.NotifyCanExecuteChanged();
        PreviewPdfCommand.NotifyCanExecuteChanged();
        PrintCommand.NotifyCanExecuteChanged();
        ExportExcelCommand.NotifyCanExecuteChanged();
        ResetToGeneralSheetCommand.NotifyCanExecuteChanged();
    }

    private void OnActiveYearChanged(string _) => TriggerContextReload();

    private void OnSessionContextChanged() => TriggerContextReload();

    private void TriggerContextReload()
    {
        if (_disposed)
        {
            return;
        }

        _reloadContextCommand.Execute(null);
    }

    public override void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_schoolYears is not null)
        {
            _schoolYears.ActiveYearChanged -= OnActiveYearChanged;
        }

        if (_cycles is AppSession appSession)
        {
            appSession.ContextChanged -= OnSessionContextChanged;
        }

        _reloadCts?.Cancel();
        _reloadCts?.Dispose();
        _suggestionCts?.Cancel();
        _suggestionCts?.Dispose();
        base.Dispose();
    }
}
