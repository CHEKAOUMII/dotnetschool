// Slice 2 (staff detail/create/edit): teacher detail-drawer view-model.
// Legacy contract (teachers-list.js detail panel): identity + contact +
// professional sections, cycle affiliations (manual add / manual-only remove,
// ministry rows immutable), scope badges, review flag, delete with confirm.
// Extended administrative/personal columns (cadre, grade, CIN, ...) arrive with
// the Phase 1a Teacher extension; this VM binds the current entity shape.

using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers;

/// <summary>One affiliation row as shown in the detail drawer.</summary>
public sealed record TeacherAffiliationRow(
    string CycleCode,
    AffiliationSource Source,
    bool IsActive,
    string? Note,
    bool CanRemove)
{
    public string SourceLabel => Source switch
    {
        AffiliationSource.Ministry => "الوزارة",
        AffiliationSource.Manual => "يدوي",
        _ => Source.ToString(),
    };
}

/// <summary>One assignment row as shown in the detail drawer.</summary>
public sealed record TeacherAssignmentRow(
    AssignmentReviewRow Source,
    string Cycle,
    string LevelSection,
    string Subject,
    string SourceLabel,
    string ConfidenceLabel,
    bool IsReviewRequired,
    bool IsActive);

/// <summary>One label/value row of a drawer info section.</summary>
public sealed record TeacherInfoRow(string Label, string Value);

public sealed partial class TeacherDetailViewModel : PageViewModel
{
    private readonly TeacherService _teachers;
    private readonly ITeacherRepository _repository;
    private readonly IAffiliationRepository _affiliations;
    private readonly AffiliationService _affiliationService;
    private readonly IMessageService? _messages;
    private readonly IAsyncRelayCommand _deleteCommand;
    private readonly IAsyncRelayCommand _addAffiliationCommand;
    private readonly IAsyncRelayCommand<object?> _removeAffiliationCommand;
    private bool _isOpen;
    private bool _hasTeacher;
    private string? _statusMessage;
    private string _schoolYear = string.Empty;
    private int _teacherId;
    private string _fullName = string.Empty;
    private string? _ppr;
    private string? _subject;
    private string? _functionCode;
    private string? _phone;
    private string? _email;
    private string _scopeLabel = string.Empty;
    private bool _needsReview;
    private string _initials = string.Empty;
    private string _affiliationCycleCode = string.Empty;
    private string? _affiliationNote;
    private IReadOnlyList<TeacherInfoRow> _personalInfo = [];
    private IReadOnlyList<TeacherInfoRow> _professionalInfo = [];
    private IReadOnlyList<TeacherInfoRow> _administrativeInfo = [];
    private readonly AssignmentReviewService? _assignmentReview;
    private readonly IAsyncRelayCommand<TeacherAssignmentRow> _confirmAssignmentCommand;
    private readonly IAsyncRelayCommand<TeacherAssignmentRow> _rejectAssignmentCommand;
    private readonly IAsyncRelayCommand<TeacherAssignmentRow> _moveAssignmentCommand;
    private IReadOnlyList<TeacherAssignmentRow> _assignmentRows = [];
    private string _moveCycleCode = string.Empty;

    public TeacherDetailViewModel(
        TeacherService teachers,
        ITeacherRepository repository,
        IAffiliationRepository affiliations,
        AffiliationService affiliationService,
        ICommandErrorSink errors,
        IMessageService? messages = null,
        AssignmentReviewService? assignmentReview = null,
        IActorProvider? actorProvider = null,
        ISchoolYearProvider? schoolYears = null,
        CorrectionExecution? corrections = null,
        TimeProvider? timeProvider = null)
        : base(errors)
    {
        _teachers = teachers;
        _repository = repository;
        _affiliations = affiliations;
        _affiliationService = affiliationService;
        _messages = messages;
        _assignmentReview = assignmentReview;
        InitializeCorrection(actorProvider, schoolYears, corrections, timeProvider);
        CloseCommand = GuardedSyncCommand(Close);
        EditCommand = GuardedSyncCommand(RequestEdit, () => !IsBusy && CanMutateTeacher);
        _deleteCommand = GuardedCommand(ct => DeleteTeacherAsync(ct), () => !IsBusy && CanMutateTeacher);
        DeleteCommand = _deleteCommand;
        _addAffiliationCommand = GuardedCommand(
            ct => AddAffiliationAsync(ct),
            () => !IsBusy && CanMutateTeacher && !string.IsNullOrWhiteSpace(AffiliationCycleCode));
        AddAffiliationCommand = _addAffiliationCommand;
        _removeAffiliationCommand = GuardedCommand<object?>(
            (parameter, ct) => RemoveAffiliationAsync(parameter as string ?? string.Empty, ct),
            parameter => !IsBusy && CanMutateTeacher && !string.IsNullOrWhiteSpace(parameter as string));
        RemoveAffiliationCommand = _removeAffiliationCommand;
        _confirmAssignmentCommand = GuardedCommand<TeacherAssignmentRow>(
            (row, ct) => ReviewAssignmentAsync(row, "confirmed", ct),
            row => CanReviewAssignments && row is not null);
        ConfirmAssignmentCommand = _confirmAssignmentCommand;
        _rejectAssignmentCommand = GuardedCommand<TeacherAssignmentRow>(
            (row, ct) => ReviewAssignmentAsync(row, "rejected", ct),
            row => CanReviewAssignments && row is not null);
        RejectAssignmentCommand = _rejectAssignmentCommand;
        _moveAssignmentCommand = GuardedCommand<TeacherAssignmentRow>(
            (row, ct) => ReviewAssignmentAsync(row, "confirmed", ct, MoveCycleCode),
            row => CanReviewAssignments && row is not null && !string.IsNullOrWhiteSpace(MoveCycleCode));
        MoveAssignmentCommand = _moveAssignmentCommand;
    }

    /// <summary>Raised after a successful delete so the host list can refresh.</summary>
    public event EventHandler<int>? Deleted;

    /// <summary>Raised when the user asks to edit; the host opens the editor.</summary>
    public event EventHandler<int>? EditRequested;

    public ICommand CloseCommand { get; }
    public IRelayCommand EditCommand { get; }

    public ICommand DeleteCommand { get; }

    public ICommand AddAffiliationCommand { get; }

    public ICommand RemoveAffiliationCommand { get; }

    public ICommand ConfirmAssignmentCommand { get; }

    public ICommand RejectAssignmentCommand { get; }

    public ICommand MoveAssignmentCommand { get; }

    /// <summary>Managers can see/act on review_required assignments.</summary>
    public bool CanReviewAssignments => !_isArchived && _assignmentReview?.CanReview == true;

    private bool _isArchived;
    private bool CanMutateTeacher => HasTeacher && !_isArchived;

    public IReadOnlyList<TeacherAssignmentRow> AssignmentRows
    {
        get => _assignmentRows;
        private set => SetProperty(ref _assignmentRows, value);
    }

    /// <summary>Target cycle for the «move to cycle» action.</summary>
    public string MoveCycleCode
    {
        get => _moveCycleCode;
        set
        {
            if (SetProperty(ref _moveCycleCode, value ?? string.Empty))
            {
                _moveAssignmentCommand.NotifyCanExecuteChanged();
            }
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null or nameof(IsBusy) or nameof(HasTeacher) or nameof(AffiliationCycleCode)
            or nameof(CanReviewAssignments) or nameof(MoveCycleCode))
        {
            EditCommand.NotifyCanExecuteChanged();
            _deleteCommand.NotifyCanExecuteChanged();
            _addAffiliationCommand.NotifyCanExecuteChanged();
            _removeAffiliationCommand.NotifyCanExecuteChanged();
            _confirmAssignmentCommand.NotifyCanExecuteChanged();
            _rejectAssignmentCommand.NotifyCanExecuteChanged();
            _moveAssignmentCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsOpen
    {
        get => _isOpen;
        // Public: the DetailDrawer binds IsOpen TwoWay by default and writes false back
        // when the user closes it (scrim, Esc, close button). A private setter crashes
        // the binding at runtime.
        set => SetProperty(ref _isOpen, value);
    }

    public bool HasTeacher
    {
        get => _hasTeacher;
        private set => SetProperty(ref _hasTeacher, value);
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string SchoolYear
    {
        get => _schoolYear;
        private set => SetProperty(ref _schoolYear, value);
    }

    public int TeacherId
    {
        get => _teacherId;
        private set => SetProperty(ref _teacherId, value);
    }

    public string FullName
    {
        get => _fullName;
        private set => SetProperty(ref _fullName, value);
    }

    public string? Ppr
    {
        get => _ppr;
        private set => SetProperty(ref _ppr, value);
    }

    public string? Subject
    {
        get => _subject;
        private set => SetProperty(ref _subject, value);
    }

    public string? FunctionCode
    {
        get => _functionCode;
        private set => SetProperty(ref _functionCode, value);
    }

    public string? Phone
    {
        get => _phone;
        private set => SetProperty(ref _phone, value);
    }

    public string? Email
    {
        get => _email;
        private set => SetProperty(ref _email, value);
    }

    /// <summary>Arabic scope badge: مكلّف (teaching) or مشترك على مستوى المؤسسة.</summary>
    public string ScopeLabel
    {
        get => _scopeLabel;
        private set => SetProperty(ref _scopeLabel, value);
    }

    public bool NeedsReview
    {
        get => _needsReview;
        private set => SetProperty(ref _needsReview, value);
    }

    public string Initials
    {
        get => _initials;
        private set => SetProperty(ref _initials, value);
    }

    public List<TeacherAffiliationRow> AffiliationRows { get; private set; } = [];

    /// <summary>Administrative / professional / personal drawer sections (legacy detail panel).</summary>
    public IReadOnlyList<TeacherInfoRow> PersonalInfo
    {
        get => _personalInfo;
        private set => SetProperty(ref _personalInfo, value);
    }

    public IReadOnlyList<TeacherInfoRow> ProfessionalInfo
    {
        get => _professionalInfo;
        private set => SetProperty(ref _professionalInfo, value);
    }

    public IReadOnlyList<TeacherInfoRow> AdministrativeInfo
    {
        get => _administrativeInfo;
        private set => SetProperty(ref _administrativeInfo, value);
    }

    public string AffiliationCycleCode
    {
        get => _affiliationCycleCode;
        set => SetProperty(ref _affiliationCycleCode, value ?? string.Empty);
    }

    public string? AffiliationNote
    {
        get => _affiliationNote;
        set => SetProperty(ref _affiliationNote, value);
    }

    /// <summary>Loads the teacher + affiliations and opens the drawer.</summary>
    public async Task<bool> LoadAsync(int teacherId, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        StatusMessage = null;
        var teacher = await Task.Run(() => _repository.Find(teacherId, ct), ct)
            .ConfigureAwait(true);
        if (teacher is null || teacher.DeletedAt is not null)
        {
            HasTeacher = false;
            IsOpen = false;
            RaiseCorrectionState();
            StatusMessage = "الأستاذ غير موجود";
            return false;
        }

        var rows = await _affiliations.ListForTeacherAsync(teacher.Id, teacher.SchoolYear, ct)
            .ConfigureAwait(true);

        var scope = MinistryFunctionClassifier.Classify(teacher.FunctionCode);
        TeacherId = teacher.Id;
        _isArchived = teacher.IsArchived;
        OnPropertyChanged(nameof(CanReviewAssignments));
        SchoolYear = teacher.SchoolYear;
        FullName = teacher.FullName;
        Ppr = teacher.Ppr;
        Subject = teacher.Subject;
        FunctionCode = teacher.FunctionCode;
        Phone = teacher.Phone;
        Email = teacher.Email;
        PersonalInfo =
        [
            new("الجنس", Text(teacher.Gender)),
            new("تاريخ الازدياد", Text(teacher.BirthDate)),
            new("مكان الازدياد", Text(teacher.BirthPlace)),
            new("رقم البطاقة الوطنية", Text(teacher.Cin)),
            new("الوضعية العائلية", Text(teacher.MaritalStatus)),
            new("العنوان", Text(teacher.Address)),
            new("تاريخ التوظيف", Text(teacher.HireDate)),
        ];
        ProfessionalInfo =
        [
            new("الاسم بالفرنسية", Text(teacher.FullNameFr)),
            new("الإطار", Text(teacher.Cadre)),
            new("الدرجة", Text(teacher.Grade)),
            new("الرتبة", teacher.Echelon is { } echelon
                ? echelon.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : "—"),
            new("المهمة", Text(teacher.FunctionTitle)),
            new("التخصص", Text(teacher.SpecialtySubject)),
        ];
        AdministrativeInfo =
        [
            new("المصدر", TeacherSourceLabel(teacher.Source)),
            new("فائض", teacher.IsSurplus ? "نعم" : "لا"),
            new("مكلّف", teacher.IsAssigned ? "نعم" : "لا"),
            new("الوضعية", Text(teacher.Statut)),
            new("المنصب", Text(teacher.Position)),
            new("نشط", teacher.Active ? "نعم" : "لا"),
        ];
        ScopeLabel = scope.ScopeType == TeacherScopeType.TeachingAssignment
            ? "مكلّف"
            : "مشترك على مستوى المؤسسة";
        NeedsReview = scope.NeedsReview;
        Initials = BuildInitials(teacher.FullName);
        AffiliationRows = rows
            .OrderBy(a => a.CycleCode, StringComparer.Ordinal)
            .Select(a => new TeacherAffiliationRow(
                a.CycleCode, a.Source, a.IsActive, a.Note,
                a.Source == AffiliationSource.Manual))
            .ToList();
        OnPropertyChanged(nameof(AffiliationRows));
        await LoadAssignmentRowsAsync(teacher.Id, teacher.SchoolYear, ct).ConfigureAwait(true);
        HasTeacher = true;
        IsOpen = true;
        RaiseCorrectionState();
        return true;
    }

    private async Task LoadAssignmentRowsAsync(int teacherId, string schoolYear, CancellationToken ct)
    {
        if (_assignmentReview is null)
        {
            AssignmentRows = [];
            OnPropertyChanged(nameof(AssignmentRows));
            return;
        }

        IReadOnlyList<AssignmentReviewRow> rows =
            await _assignmentReview.GetForTeacherAsync(teacherId, schoolYear, ct).ConfigureAwait(true);
        AssignmentRows = rows
            .Select(row => new TeacherAssignmentRow(
                row,
                row.Assignment.CycleCode,
                $"{row.Assignment.LevelCode} {row.Assignment.Section}".Trim() is { Length: > 0 } levelSection
                    ? levelSection
                    : "—",
                !string.IsNullOrWhiteSpace(row.Assignment.SubjectLabel)
                    ? row.Assignment.SubjectLabel!
                    : !string.IsNullOrWhiteSpace(row.Assignment.SubjectCode)
                        ? row.Assignment.SubjectCode!
                        : "—",
                AssignmentSourceLabel(row.Assignment.Source),
                ConfidenceLabel(row.Assignment.Confidence),
                string.Equals(
                    row.Assignment.Confidence, AssignmentConfidence.ReviewRequired, StringComparison.Ordinal),
                row.Assignment.IsActive))
            .ToList();
        OnPropertyChanged(nameof(AssignmentRows));
        if (MoveCycleCode.Length == 0 && AssignmentRows.Count > 0)
        {
            MoveCycleCode = AssignmentRows[0].Cycle;
        }
    }

    private async Task ReviewAssignmentAsync(
        TeacherAssignmentRow? row, string confidence, CancellationToken ct, string? targetCycle = null)
    {
        if (_assignmentReview is null || row is null || _isArchived)
        {
            return;
        }

        using IDisposable busy = BeginBusy();
        AssignmentReviewResult result = await _assignmentReview.ReviewAsync(
            new AssignmentDecisionRequest(row.Source.Assignment.Id, confidence, targetCycle), ct)
            .ConfigureAwait(true);
        if (result.Error is not null)
        {
            StatusMessage = result.Error;
            _messages?.Toast(result.Error, MessageSeverity.Error);
            return;
        }

        StatusMessage = "تم تحديث التعيين";
        _messages?.Toast("تم تحديث التعيين", MessageSeverity.Success);
        await LoadAssignmentRowsAsync(TeacherId, SchoolYear, ct).ConfigureAwait(true);
    }

    private static string AssignmentSourceLabel(string? source) => source switch
    {
        "agent_xml" => "الوزارة",
        "grades_import" => "النقط",
        "fet" => "FET",
        "manual" => "يدوي",
        _ => string.IsNullOrWhiteSpace(source) ? "—" : source,
    };

    private static string ConfidenceLabel(string? confidence) => confidence switch
    {
        AssignmentConfidence.Confirmed => "مؤكد",
        AssignmentConfidence.ReviewRequired => "يحتاج مراجعة",
        AssignmentConfidence.Rejected => "مرفوض",
        _ => confidence ?? "—",
    };

    public void Close() => IsOpen = false;

    private static string Text(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();

    private static string TeacherSourceLabel(string? source) => source switch
    {
        "agent_xml" => "الوزارة",
        "fet" => "FET",
        "manual" => "يدوي",
        _ => Text(source),
    };

    public void RequestEdit()
    {
        if (CanMutateTeacher)
        {
            EditRequested?.Invoke(this, TeacherId);
        }
    }

    /// <summary>Deletes the loaded teacher after a danger confirm.</summary>
    public async Task<bool> DeleteTeacherAsync(CancellationToken ct = default)
    {
        if (!CanMutateTeacher)
        {
            return false;
        }

        if (_messages is not null &&
            !await TeacherStaffDialogs.ConfirmDeleteTeacherAsync(_messages, FullName, ct)
                .ConfigureAwait(true))
        {
            return false;
        }

        using IDisposable busy = BeginBusy();
        int id = TeacherId;
        var failure = await _teachers.DeleteAsync(id, ct).ConfigureAwait(true);
        if (failure is not null)
        {
            StatusMessage = failure.Message;
            _messages?.Toast(failure.Message, MessageSeverity.Error);
            return false;
        }

        HasTeacher = false;
        IsOpen = false;
        StatusMessage = "تم حذف الأستاذ";
        _messages?.Toast("تم حذف الأستاذ", MessageSeverity.Success);
        Deleted?.Invoke(this, id);
        return true;
    }

    /// <summary>Adds a manual affiliation for the loaded teacher.</summary>
    public async Task<bool> AddAffiliationAsync(CancellationToken ct = default)
    {
        if (!CanMutateTeacher || string.IsNullOrWhiteSpace(AffiliationCycleCode))
        {
            return false;
        }

        using IDisposable busy = BeginBusy();
        var (id, year, cycle, note) = (TeacherId, SchoolYear, AffiliationCycleCode.Trim(), AffiliationNote);
        var failure = await _affiliationService.AddManualAsync(id, year, cycle, note, ct)
            .ConfigureAwait(true);
        StatusMessage = failure?.Message ?? "تمت إضافة الانتماء";
        if (failure is null)
        {
            AffiliationCycleCode = string.Empty;
            AffiliationNote = null;
            await RefreshAffiliationsAsync(ct).ConfigureAwait(true);
        }
        else
        {
            _messages?.Toast(failure.Message, MessageSeverity.Error);
        }

        return failure is null;
    }

    /// <summary>
    /// Removes a manual affiliation after a warning confirm. Ministry rows are
    /// refused locally (the service refuses them too) with an explanatory notice.
    /// </summary>
    public async Task<bool> RemoveAffiliationAsync(string cycleCode, CancellationToken ct = default)
    {
        if (!CanMutateTeacher || string.IsNullOrWhiteSpace(cycleCode))
        {
            return false;
        }

        string cycle = cycleCode.Trim();
        var row = AffiliationRows.FirstOrDefault(a => a.CycleCode == cycle);
        if (row is not null && !row.CanRemove)
        {
            var notice = TeacherStaffDialogs.MinistryAffiliationNotice();
            StatusMessage = notice.Message;
            _messages?.Toast(notice.Message, MessageSeverity.Warning);
            return false;
        }

        if (_messages is not null &&
            !await TeacherStaffDialogs.ConfirmRemoveAffiliationAsync(
                _messages, FullName, cycle, ct).ConfigureAwait(true))
        {
            return false;
        }

        using IDisposable busy = BeginBusy();
        var (id, year) = (TeacherId, SchoolYear);
        var failure = await _affiliationService.RemoveManualAsync(id, year, cycle, ct)
            .ConfigureAwait(true);
        StatusMessage = failure?.Message ?? "تم حذف الانتماء";
        if (failure is null)
        {
            await RefreshAffiliationsAsync(ct).ConfigureAwait(true);
        }
        else
        {
            _messages?.Toast(failure.Message, MessageSeverity.Error);
        }

        return failure is null;
    }

    private async Task RefreshAffiliationsAsync(CancellationToken ct)
    {
        var (id, year) = (TeacherId, SchoolYear);
        var rows = await _affiliations.ListForTeacherAsync(id, year, ct)
            .ConfigureAwait(true);
        AffiliationRows = rows
            .OrderBy(a => a.CycleCode, StringComparer.Ordinal)
            .Select(a => new TeacherAffiliationRow(
                a.CycleCode, a.Source, a.IsActive, a.Note,
                a.Source == AffiliationSource.Manual))
            .ToList();
        OnPropertyChanged(nameof(AffiliationRows));
    }

    public override void Dispose()
    {
        DisposeCorrection();
        base.Dispose();
    }

    private static string BuildInitials(string fullName)
    {
        string[] parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return "؟";
        }

        string first = parts[0];
        string last = parts.Length > 1 ? parts[^1] : string.Empty;
        return string.Concat(
            first.Length > 0 ? first[..1] : string.Empty,
            last.Length > 0 ? last[..1] : string.Empty);
    }

    partial void InitializeCorrection(
        IActorProvider? actorProvider,
        ISchoolYearProvider? schoolYears,
        CorrectionExecution? corrections,
        TimeProvider? timeProvider);
}
