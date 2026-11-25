// Teacher profile page view-model. It captures the teacher identity and data
// school year at open; directory selection/year changes never mutate it. The saved
// timetable and the confirmed assignments are compared explicitly, and document
// output stays blocked until the user settles a concrete difference.
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Teachers.Documents;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers;

public sealed partial class TeacherWorkspaceViewModel : PageViewModel
{
    private readonly TeacherProfileService _profiles;
    private readonly TeacherTeachingDataService _teaching;
    private readonly TeacherDetailViewModel? _detail;
    private readonly TeacherEditorViewModel? _editor;
    private readonly IMessageService? _messages;
    private readonly ISchoolIdentityStore? _identity;
    private readonly IDocumentOutputService? _documents;
    private readonly ITeacherDocumentPrintService? _printer;
    private readonly TimeProvider _clock;
    private TeacherTeachingData? _data;
    private TeacherProfileDetailsSnapshot? _profile;
    private int _teacherId;
    private string _schoolYear = string.Empty;
    private string _cycleCode = string.Empty;
    private string? _statusMessage;
    private bool _statusIsError;
    private string? _errorMessage;
    private bool _hasTeacher;
    private bool _isEditable;
    private bool _isEditorOpen;
    private bool _showSeal;
    private readonly IAsyncRelayCommand _reloadAfterEditorCommand;
    public TeacherWorkspaceViewModel(
        TeacherProfileService profiles,
        TeacherTeachingDataService teaching,
        TeacherDetailViewModel? detail,
        TeacherEditorViewModel? editor,
        ICommandErrorSink errors,
        IMessageService? messages = null,
        ISchoolIdentityStore? identity = null,
        IDocumentOutputService? documents = null,
        ITeacherDocumentPrintService? printer = null,
        TimeProvider? clock = null)
        : base(errors)
    {
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(teaching);
        _profiles = profiles;
        _teaching = teaching;
        _detail = detail;
        _editor = editor;
        _messages = messages;
        _identity = identity;
        _documents = documents;
        _printer = printer;
        _clock = clock ?? TimeProvider.System;
        Qualifications = [];
        ServiceHistory = [];
        WorkloadOptions = [.. TeacherWorkloadReference.Options.Select(h =>
            new TeacherWorkloadReferenceOption(h,
                h == TeacherWorkloadReference.PreparatoryWeeklyHours ? "الإعدادي — 24 ساعة" : "التأهيلي — 21 ساعة"))];        SaveProfileCommand = GuardedCommand(ct => SaveProfileAsync(ct), () => CanSaveProfile);
        ReloadCommand = GuardedCommand(ct => ReloadAsync(ct), () => TeacherId > 0 && !IsBusy);
        OpenEditorCommand = GuardedCommand(ct => OpenEditorAsync(ct), () => CanEditCore);
        CloseEditorCommand = GuardedSyncCommand(CloseEditor);
        AddQualificationCommand = GuardedSyncCommand(AddQualification);
        RemoveQualificationCommand = GuardedSyncCommand<TeacherQualificationRow>(RemoveQualification);
        AddServiceCommand = GuardedSyncCommand(AddService);
        RemoveServiceCommand = GuardedSyncCommand<TeacherPostingRow>(RemoveService);
        PreviewCardCommand = GuardedCommand(ct => PreviewCardAsync(ct), () => CanPreviewCard && !IsBusy);
        PrintCardCommand = GuardedCommand(ct => PrintCardAsync(ct), () => CanPrintCard && !IsBusy);
        PreviewPersonalFormCommand = GuardedCommand(
            ct => PreviewPersonalFormAsync(ct), () => CanPreviewPersonalForm && !IsBusy);
        PrintPersonalFormCommand = GuardedCommand(
            ct => PrintPersonalFormAsync(ct), () => CanPrintPersonalForm && !IsBusy);
        CloseCommand = GuardedSyncCommand(RequestReturnToList, () => !IsBusy);
        _reloadAfterEditorCommand = GuardedCommand(ct => ReloadAfterEditorAsync(ct), () => HasTeacher);
        if (_detail is not null)
        {
            _detail.Deleted += OnDetailDeleted;
            _detail.EditRequested += OnDetailEditRequested;
            _detail.PropertyChanged += OnDetailPropertyChanged;
        }
        if (_editor is not null)
        {
            _editor.Saved += OnEditorSaved;
        }
    }

    public event EventHandler? CloseRequested;    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _nationality;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _salaryScale;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _institutionAppointmentDate;

    public DateTime? InstitutionAppointmentDateSelectedDate
    {
        get => TeacherDateFormats.TryParsePickerDate(InstitutionAppointmentDate, out DateTime date) ? date : null;
        set
        {
            InstitutionAppointmentDate = value.HasValue
                ? TeacherDateFormats.FormatForStorage(value.Value)
                : null;
        }
    }

    partial void OnInstitutionAppointmentDateChanged(string? value) =>
        OnPropertyChanged(nameof(InstitutionAppointmentDateSelectedDate));

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _lastAcademicQualificationType;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _lastAcademicQualificationTitle;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _lastAcademicQualificationSpecialty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _lastAcademicQualificationInstitution;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _lastAcademicQualificationYear;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _lastProfessionalQualificationTitle;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _lastProfessionalQualificationSpecialty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _lastProfessionalQualificationInstitution;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _lastProfessionalQualificationYear;    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _inspectionScoreText;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _inspectionYear;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _administrativeScoreText;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _childrenCountText;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _spouseEmploymentOption = string.Empty;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _spousePpr;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _weeklySupportHoursText;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _weeklyActivityHoursText;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _supportNote;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _activityNote;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string? _notes;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private TeacherWorkloadReferenceOption? _selectedReferenceOption;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private TeacherCardScopeOption _selectedCardScopeOption =
        new(TeacherCardScope.Comprehensive, "جامعة — كل الأقسام المختارة");
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _cardIncludeContact = true;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _cardIncludeQualifications = true;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _cardIncludeFamily = true;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _cardIncludeService = true;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private bool _cardIncludeTeaching = true;
    public TeacherDetailViewModel? Detail => _detail;
    public TeacherEditorViewModel? Editor => _editor;
    public ObservableCollection<TeacherQualificationRow> Qualifications { get; }
    public ObservableCollection<TeacherPostingRow> ServiceHistory { get; }
    public IReadOnlyList<TeacherWorkloadReferenceOption> WorkloadOptions { get; }
    public IReadOnlyList<TeacherCardScopeOption> CardScopeOptions { get; } =
        [new(TeacherCardScope.Concise, "مختصرة — الهوية والوضعية والاتصال"),
         new(TeacherCardScope.Comprehensive, "جامعة — مع الأقسام الاختيارية")];

    public bool HasTeacher { get => _hasTeacher; private set => SetProperty(ref _hasTeacher, value); }
    public bool IsEditable { get => _isEditable; private set => SetProperty(ref _isEditable, value); }
    public int TeacherId { get => _teacherId; private set => SetProperty(ref _teacherId, value); }
    public string SchoolYear { get => _schoolYear; private set => SetProperty(ref _schoolYear, value); }
    public string CycleCode { get => _cycleCode; private set => SetProperty(ref _cycleCode, value); }
    public string FullName => _data?.Teacher.FullName ?? string.Empty;
    public string? Ppr => _data?.Teacher.Ppr;
    public string ScopeLabel
    {
        get
        {
            Teacher? teacher = _data?.Teacher;
            if (teacher is null)
            {
                return "—";
            }
            MinistryFunctionClassification scope = MinistryFunctionClassifier.Classify(teacher.FunctionCode);
            bool institutionWide = string.Equals(teacher.ScopeType, "institution_wide", StringComparison.Ordinal)
                || scope.ScopeType == TeacherScopeType.InstitutionWide;
            return institutionWide ? "مشترك على مستوى المؤسسة" : "مكلّف";
        }
    }
    public string Initials => BuildInitials(FullName);
    public bool ShowReadOnlyNotice => HasTeacher && !IsEditable;
    public bool IsEditorOpen
    {
        get => _isEditorOpen;
        set
        {
            if (SetProperty(ref _isEditorOpen, value) && !value)
            {
                _editor?.Cancel();
                OnPropertyChanged(nameof(CanEditCore));
            }
        }
    }
    public bool CanEditCore => HasTeacher && _editor is not null && !IsBusy;
    public bool CanSaveProfile => HasTeacher && IsEditable && !IsBusy;
    public string? StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatus));
            }
        }
    }
    public bool StatusIsError { get => _statusIsError; private set => SetProperty(ref _statusIsError, value); }
    public bool HasStatus => !string.IsNullOrWhiteSpace(StatusMessage);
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
    public IReadOnlyList<TeacherInfoRow> PersonalInfo { get; private set; } = [];
    public IReadOnlyList<TeacherInfoRow> ProfessionalInfo { get; private set; } = [];
    public IReadOnlyList<TeacherInfoRow> AdministrativeInfo { get; private set; } = [];
    public IReadOnlyList<TeacherSectionRow> SectionRows { get; private set; } = [];
    public IReadOnlyList<TeacherTimetableDayRow> TimetableRows { get; private set; } = [];
    public IReadOnlyList<TeacherStructureRow> StructureRows { get; private set; } = [];
    public string? WarningMessage => JoinNonEmpty(_data?.Warning, AssignmentProblemMessage);
    public bool HasWarning => !string.IsNullOrWhiteSpace(WarningMessage);
    public bool HasLessons => _data?.HasLessons == true;
    public string? TimetableProblemMessage => _data is null ? "لم تُحمّل بيانات التدريس بعد."
        : !_data.HasTimetable ? "لا يوجد جدول حصص محفوظ لهذه السنة والسلك. افتح استعمال الزمن واحفظ توزيع الحصص قبل إصدار الورقة الشخصية."
        : !_data.HasLessons ? "يوجد جدول محفوظ لكن لم تُطابق أي حصة لهوية هذا الأستاذ. راجع ربط الهوية أو مطابقة الاسم؛ لا يتم التخمين."
        : null;
    public bool CanPreviewCard => HasTeacher && _documents is not null;
    public bool CanPrintCard => HasTeacher && _printer is not null;
    public string? AssignmentProblemMessage => TeacherAssignmentConsistency.Problem(
        _detail?.AssignmentRows ?? [],
        _data?.TimetableSections ?? [],
        CycleCode);
    public bool HasAssignmentProblem => !string.IsNullOrWhiteSpace(AssignmentProblemMessage);
    public bool CanPreviewPersonalForm =>
        HasTeacher && HasLessons && !HasAssignmentProblem && _documents is not null;
    public bool CanPrintPersonalForm =>
        HasTeacher && HasLessons && !HasAssignmentProblem && _printer is not null;
    public string ReferenceHoursText => _data?.Workload.ReferenceHours is { } r ? $"{r} ساعة" : "غير محدد";
    public string TeachingHoursText => $"{_data?.Workload.TeachingHours ?? 0} ساعة";
    public string SupportHoursText => _data?.Workload.SupportHours is { } s ? $"{s:0.##} ساعة" : "غير مسجل";
    public string ActivityHoursText => _data?.Workload.ActivityHours is { } a ? $"{a:0.##} ساعة" : "غير مسجل";
    public string TotalHoursText => $"{_data?.Workload.PlannedTotal ?? 0:0.##} ساعة";
    public string RemainingHoursText => _data?.Workload.Remaining is { } rem ? $"{rem:0.##} ساعة" : "غير محدد";
    public string ExcessHoursText => _data?.Workload.Excess is { } ex ? $"{ex:0.##} ساعة" : "غير محدد";
    public bool HasExcess => _data?.Workload.Excess is > 0;
    public string ManualCompletenessText => _data?.Workload.HasUnrecordedManual == true ? "غير مكتمل" : "مكتمل";
    public bool ShowSeal
    {
        get => _showSeal;
        set => SetProperty(ref _showSeal, value);
    }
    public IAsyncRelayCommand SaveProfileCommand { get; }
    public IAsyncRelayCommand ReloadCommand { get; }
    public IAsyncRelayCommand OpenEditorCommand { get; }
    public IRelayCommand CloseEditorCommand { get; }
    public IRelayCommand AddQualificationCommand { get; }
    public IRelayCommand RemoveQualificationCommand { get; }
    public IRelayCommand AddServiceCommand { get; }
    public IRelayCommand RemoveServiceCommand { get; }
    public IAsyncRelayCommand PreviewCardCommand { get; }
    public IAsyncRelayCommand PrintCardCommand { get; }
    public IAsyncRelayCommand PreviewPersonalFormCommand { get; }
    public IAsyncRelayCommand PrintPersonalFormCommand { get; }
    public IRelayCommand CloseCommand { get; }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null or nameof(IsBusy) or nameof(HasTeacher)
            or nameof(IsEditable) or nameof(HasLessons))
        {
            NotifyOutputState();
        }
    }

    private void NotifyOutputState()
    {
        CloseCommand.NotifyCanExecuteChanged();
        SaveProfileCommand.NotifyCanExecuteChanged();
        ReloadCommand.NotifyCanExecuteChanged();
        OpenEditorCommand.NotifyCanExecuteChanged();
        PreviewCardCommand.NotifyCanExecuteChanged();
        PrintCardCommand.NotifyCanExecuteChanged();
        PreviewPersonalFormCommand.NotifyCanExecuteChanged();
        PrintPersonalFormCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanSaveProfile));
        OnPropertyChanged(nameof(CanEditCore));
        OnPropertyChanged(nameof(CanPreviewCard));
        OnPropertyChanged(nameof(CanPrintCard));
        OnPropertyChanged(nameof(CanPreviewPersonalForm));
        OnPropertyChanged(nameof(CanPrintPersonalForm));
        OnPropertyChanged(nameof(AssignmentProblemMessage));
        OnPropertyChanged(nameof(HasAssignmentProblem));
        OnPropertyChanged(nameof(WarningMessage));
        OnPropertyChanged(nameof(HasWarning));
    }
    public async Task<bool> LoadAsync(
        int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        StatusMessage = null;
        StatusIsError = false;
        ErrorMessage = null;
        HasTeacher = false;
        IsEditable = false;
        _data = null;
        _profile = null;
        _savedProfileForm = null;
        TeacherId = teacherId;
        SchoolYear = schoolYear.Trim();
        CycleCode = cycleCode.Trim();
        NotifyLoadedState();
        TeacherTeachingLoadResult result;
        try
        {
            result = await _teaching
                .LoadAsync(teacherId, schoolYear, cycleCode, ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            HasTeacher = false;
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return false;
            }

            ErrorMessage = error.Message;
            return false;
        }
        if (result.Data is null)
        {
            HasTeacher = false;
            ErrorMessage = result.Error ?? "تعذر تحميل بيانات الأستاذ.";
            return false;
        }
        _data = result.Data;
        _profile = result.Data.Profile;
        TeacherId = teacherId;
        SchoolYear = result.Data.Teacher.SchoolYear;
        CycleCode = cycleCode.Trim();
        IsEditable = _profiles.IsWritable(SchoolYear);
        PopulateProfileFields(_profile);
        BuildDisplayRows();
        BuildTeachingRows();
        if (_detail is not null)
        {
            await _detail.LoadAsync(teacherId, ct).ConfigureAwait(true);
        }
        HasTeacher = true;
        MarkClean();
        NotifyLoadedState();
        return true;
    }

    private void OnDetailPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TeacherDetailViewModel.AssignmentRows))
        {
            NotifyOutputState();
        }
    }

    private static string? JoinNonEmpty(params string?[] messages)
    {
        string[] present = messages
            .Where(message => !string.IsNullOrWhiteSpace(message))
            .Select(message => message!)
            .ToArray();
        return present.Length == 0 ? null : string.Join(" ", present);
    }

    private async Task ReloadAsync(CancellationToken ct)
    {
        if (TeacherId <= 0 || !EnsureProfileSaved())
        {
            return;
        }
        if (await LoadAsync(TeacherId, SchoolYear, CycleCode, ct).ConfigureAwait(true))
        {
            StatusMessage = "تم تحديث بيانات الأستاذ.";
            StatusIsError = false;
        }
    }
    private void PopulateProfileFields(TeacherProfileDetailsSnapshot? snapshot)
    {
        TeacherProfileDetailsData d = snapshot?.Data ?? new();
        Nationality = d.Nationality;
        SalaryScale = d.SalaryScale;
        InstitutionAppointmentDate = d.InstitutionAppointmentDate;
        LastAcademicQualificationType = d.LastAcademicQualificationType;
        LastAcademicQualificationTitle = d.LastAcademicQualificationTitle;
        LastAcademicQualificationSpecialty = d.LastAcademicQualificationSpecialty;
        LastAcademicQualificationInstitution = d.LastAcademicQualificationInstitution;
        LastAcademicQualificationYear = d.LastAcademicQualificationYear;
        LastProfessionalQualificationTitle = d.LastProfessionalQualificationTitle;
        LastProfessionalQualificationSpecialty = d.LastProfessionalQualificationSpecialty;
        LastProfessionalQualificationInstitution = d.LastProfessionalQualificationInstitution;
        LastProfessionalQualificationYear = d.LastProfessionalQualificationYear;
        InspectionScoreText = Format(d.InspectionScore);
        InspectionYear = d.InspectionYear;
        AdministrativeScoreText = Format(d.AdministrativeScore);
        ChildrenCountText = d.ChildrenCount?.ToString(CultureInfo.InvariantCulture);
        SpouseEmploymentOption = d.SpouseWorksInMinistry switch { true => "yes", false => "no", _ => string.Empty };
        SpousePpr = d.SpousePpr;
        WeeklySupportHoursText = Format(d.WeeklySupportHours);
        WeeklyActivityHoursText = Format(d.WeeklyActivityHours);
        SupportNote = d.SupportNote;
        ActivityNote = d.ActivityNote;
        Notes = d.Notes;
        int? reference = d.ReferenceWeeklyHours ?? TeacherWorkloadReference.ForCycle(CycleCode);
        SelectedReferenceOption = WorkloadOptions.FirstOrDefault(o => o.Hours == reference);
        Qualifications.Clear();
        foreach (TeacherQualificationEntry q in snapshot?.Qualifications ?? [])
        {
            Qualifications.Add(new TeacherQualificationRow(q.Kind, q.Title, q.Specialty, q.AwardingInstitution, q.Year));
        }
        ServiceHistory.Clear();
        foreach (TeacherServiceEntry s in snapshot?.ServiceHistory ?? [])
        {
            ServiceHistory.Add(new TeacherPostingRow(s.Task, s.Institution, s.Locality, s.Directorate, s.FromDate, s.ToDate));
        }
        _savedProfileForm = CaptureProfileForm();
    }
    private void BuildDisplayRows()
    {
        if (_data is null)
        {
            return;
        }
        Teacher t = _data.Teacher;
        TeacherProfileDetailsData d = _data.Profile?.Data ?? new();
        PersonalInfo =
        [
            new("الجنس", GenderLabel(t.Gender)),
            new("تاريخ الازدياد", Text(t.BirthDate)),
            new("مكان الازدياد", Text(t.BirthPlace)),
            new("الجنسية", Text(d.Nationality)),
            new("رقم البطاقة الوطنية", Text(t.Cin)),
            new("الاسم بالفرنسية", Text(t.FullNameFr)),
            new("الوضعية العائلية", Text(t.MaritalStatus)),
            new("عدد الأطفال", Text(d.ChildrenCount)),
            new("العنوان", Text(t.Address)),
            new("الهاتف", Text(t.Phone)),
            new("البريد الإلكتروني", Text(t.Email)),
        ];
        ProfessionalInfo =
        [
            new("الإطار", Text(t.Cadre)),
            new("الدرجة", Text(t.Grade)),
            new("السلم", Text(d.SalaryScale)),
            new("الرتبة", Text(t.Echelon)),
            new("المهمة", Text(t.FunctionTitle)),
            new("رمز المهمة", Text(t.FunctionCode)),
            new("التخصص", Text(t.SpecialtySubject)),
            new("المادة", Text(t.Subject)),
            new("تاريخ التوظيف", Text(t.HireDate)),
            new("تاريخ التعيين بالمؤسسة", Text(d.InstitutionAppointmentDate)),
        ];
        AdministrativeInfo =
        [
            new("الوضعية", Text(t.Statut)),
            new("المنصب", Text(t.Position)),
            new("المصدر", TeacherListPredicates.SourceLabel(t.Source)),
            new("فائض", t.IsSurplus ? "نعم" : "لا"),
            new("مكلّف", t.IsAssigned ? "نعم" : "لا"),
            new("النطاق", ScopeLabel),
            new("نقطة التفتيش", Text(d.InspectionScore)),
            new("سنة نقطة التفتيش", Text(d.InspectionYear)),
            new("النقطة الإدارية", Text(d.AdministrativeScore)),
        ];
        OnPropertyChanged(nameof(PersonalInfo));
        OnPropertyChanged(nameof(ProfessionalInfo));
        OnPropertyChanged(nameof(AdministrativeInfo));
    }
    private void BuildTeachingRows()
    {
        if (_data is null)
        {
            return;
        }
        StructureRows = _data.Structure.Select(row => new TeacherStructureRow(
            TeacherDocumentLabels.Cycle(row.CycleCode), row.LevelLabel,
            row.SectionCount.ToString(CultureInfo.InvariantCulture), row.Sections)).ToList();
        TimetableRows = BuildTimetableRows(_data.Lessons);
        ApplyTimetableSections();
        OnPropertyChanged(nameof(StructureRows));
        OnPropertyChanged(nameof(TimetableRows));
        OnPropertyChanged(nameof(HasLessons));
        OnPropertyChanged(nameof(WarningMessage));
        OnPropertyChanged(nameof(TimetableProblemMessage));
    }

    private void ApplyTimetableSections()
    {
        SectionRows = _data is null
            ? []
            : _data.TimetableSections.Select(row => new TeacherSectionRow(
                row.LevelLabel ?? "—", row.Section, row.Subject,
                row.WeeklyHours is { } hours ? $"{hours:0.##}" : "غير مسجل",
                row.PupilCount is { } pupils ? pupils.ToString(CultureInfo.InvariantCulture) : "—")).ToList();
        OnPropertyChanged(nameof(SectionRows));
    }

    private void NotifyLoadedState()
    {
        OnPropertyChanged(nameof(FullName));
        OnPropertyChanged(nameof(Ppr));
        OnPropertyChanged(nameof(Initials));
        OnPropertyChanged(nameof(ScopeLabel));
        OnPropertyChanged(nameof(SchoolYear));
        OnPropertyChanged(nameof(CycleCode));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(ShowReadOnlyNotice));
        OnPropertyChanged(nameof(ReferenceHoursText));
        OnPropertyChanged(nameof(TeachingHoursText));
        OnPropertyChanged(nameof(SupportHoursText));
        OnPropertyChanged(nameof(ActivityHoursText));
        OnPropertyChanged(nameof(TotalHoursText));
        OnPropertyChanged(nameof(RemainingHoursText));
        OnPropertyChanged(nameof(ExcessHoursText));
        OnPropertyChanged(nameof(HasExcess));
        OnPropertyChanged(nameof(ManualCompletenessText));
        OnPropertyChanged(nameof(HasWarning));
        NotifyOutputState();
    }
}
