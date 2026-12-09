// M1 Students — register/edit viewmodel (students-register page).
// Edit exists wherever Add exists (per-module DoD); dirty tracking drives the
// navigation guard; every async result ends in a toast.

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;

namespace Pencil2.App.Students;

/// <summary>Value/label pair for fixed-vocabulary editor dropdowns.</summary>
public sealed record FormChoice(string Value, string Label);

public sealed class StudentEditorViewModel : PageViewModel, IPageActivation
{
    private readonly StudentQueryService _queries;
    private readonly StudentCommandService _commands;
    private readonly IUserPrompts _prompts;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly IActorProvider? _actors;
    private readonly IMessageService? _messages;
    private readonly TimeProvider _clock;
    private readonly CorrectionExecution? _corrections;
    private readonly IPilotStudentManagementGateway? _pilotGateway;
    private long? _editingId;
    private DateTime? _loadedUpdatedAt;
    private string? _conflictMessage;
    private readonly ILocalizer _localizer;
    private StudentArchiveReviewRequest? _archiveReview;

    public StudentEditorViewModel(
        StudentQueryService queries, StudentCommandService commands, IUserPrompts prompts,
        ICommandErrorSink errors, ISchoolYearProvider? schoolYears = null,
        IActorProvider? actors = null, IMessageService? messages = null, TimeProvider? clock = null,
        CorrectionExecution? corrections = null, INavigationService? navigation = null, ILocalizer? localizer = null,
        IPilotStudentManagementGateway? pilotGateway = null)
        : base(errors)
    {
        _queries = queries;
        _commands = commands;
        _prompts = prompts;
        _schoolYears = schoolYears;
        _actors = actors;
        _messages = messages;
        _clock = clock ?? TimeProvider.System;
        _corrections = corrections;
        _pilotGateway = pilotGateway;
        _localizer = localizer ?? new ResxLocalizer();
        ReviewArchiveIdentityCommand = GuardedCommand(async ct =>
        {
            if (_archiveReview is { } review && navigation is not null)
            {
                await navigation.NavigateAsync("students-list", review, ct);
            }
        }, () => _archiveReview is not null && navigation is not null);
        SaveCommand = GuardedCommand(ct => SaveAsync(ct));
        CorrectCommand = GuardedCommand(ct => CorrectAsync(ct));
        NewCommand = GuardedCommand(async ct =>
        {
            string year = _schoolYears != null ? (await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? SchoolYear) : SchoolYear;
            BeginNew(year);
        });
        ReloadCommand = GuardedCommand(ct => _editingId.HasValue ? BeginEditAsync(_editingId.Value, ct) : Task.CompletedTask, () => !IsBusy && _editingId.HasValue);
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (IsNew && string.IsNullOrWhiteSpace(SchoolYear) && _schoolYears != null)
        {
            string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(year))
            {
                BeginNew(year);
            }
        }
    }

    public ICommand SaveCommand { get; }
    public ICommand CorrectCommand { get; }
    public ICommand NewCommand { get; }
    public ICommand ReloadCommand { get; }
    public IAsyncRelayCommand ReviewArchiveIdentityCommand { get; }
    public string ReviewArchiveIdentityLabel => _localizer.GetString("RosterArchive_ReviewIdentity");
    public bool HasArchiveIdentityConflict => _archiveReview is not null;

    public string? ConflictMessage
    {
        get => _conflictMessage;
        private set
        {
            if (SetProperty(ref _conflictMessage, value))
            {
                if (value is null)
                {
                    SetArchiveReview(null);
                }
                OnPropertyChanged(nameof(HasConflict));
            }
        }
    }

    public bool HasConflict => !string.IsNullOrEmpty(_conflictMessage);

    public bool IsNew => _editingId is null;

    public bool CanCorrect
    {
        get
        {
            if (_editingId is null || _actors is null || _messages is null || _schoolYears is null || _corrections is null)
            {
                return false;
            }

            try
            {
                return CorrectionEligibility.CanCorrectHistoricalYear(
                    _actors.Current,
                    AcademicWriteIntent.ForYear(Capability.StudentsWrite, SchoolYear),
                    _clock);
            }
            catch (Exception ex) when (ex is AuthorizationException or ArgumentException)
            {
                return false;
            }
        }
    }

    /// <summary>Gender dropdown: blank + M/F (labels via the gender.js port).</summary>
    public IReadOnlyList<FormChoice> GenderChoices { get; } =
    [
        new(string.Empty, "—"),
        new("M", "ذكر"),
        new("F", "أنثى"),
    ];

    /// <summary>Status dropdown labels verbatim from students-status.html.</summary>
    public IReadOnlyList<FormChoice> StatusChoices { get; } =
    [
        new(string.Empty, "—"),
        new(StudentStatusCodes.Active, "نشط (عودة للدراسة)"),
        new(StudentStatusCodes.Dropout, "منقطع عن الدراسة"),
        new(StudentStatusCodes.Expelled, "مفصول"),
        new(StudentStatusCodes.NotEnrolled, "غير ملتحق"),
        new(StudentStatusCodes.TransferredIn, "وافد"),
    ];

    private string _title = "تسجيل تلميذ";
    public string Title { get => _title; private set => SetProperty(ref _title, value); }

    private string? _validationError;
    public string? ValidationError
    {
        get => _validationError;
        private set => SetProperty(ref _validationError, value);
    }

    private string _schoolYear = string.Empty;
    public string SchoolYear { get => _schoolYear; set => SetTracked(ref _schoolYear, value); }

    private string _code = string.Empty;
    public string Code { get => _code; set => SetTracked(ref _code, value); }

    private string _fullName = string.Empty;
    public string FullName { get => _fullName; set => SetTracked(ref _fullName, value); }

    private string? _familyName;
    public string? FamilyName { get => _familyName; set => SetTracked(ref _familyName, value); }

    private string? _birthDate;
    public string? BirthDate { get => _birthDate; set => SetTracked(ref _birthDate, value); }

    private string? _birthPlace;
    public string? BirthPlace { get => _birthPlace; set => SetTracked(ref _birthPlace, value); }

    private string? _gender;
    public string? Gender { get => _gender; set => SetTracked(ref _gender, value); }

    private string? _section;
    public string? Section { get => _section; set => SetTracked(ref _section, value); }

    private string? _level;
    public string? Level { get => _level; set => SetTracked(ref _level, value); }

    private string? _schoolName;
    public string? SchoolName { get => _schoolName; set => SetTracked(ref _schoolName, value); }

    private string? _status;
    public string? Status { get => _status; set => SetTracked(ref _status, value); }

    private string? _registrationType;
    public string? RegistrationType { get => _registrationType; set => SetTracked(ref _registrationType, value); }

    private void SetTracked<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name))
        {
            MarkDirty();
        }
    }

    /// <summary>
    /// Client-side validation mirroring the Application contracts (required
    /// code/full_name/school_year, year + birth-date shapes, known gender and
    /// status codes). The Application layer re-validates; this only surfaces
    /// errors inline before the round trip.
    /// </summary>
    public bool Validate()
    {
        string? error = null;
        try
        {
            var fields = new Dictionary<string, object?>
            {
                ["code"] = Code, ["full_name"] = FullName, ["school_year"] = SchoolYear,
            };
            StudentValidation.RequireFields(fields, "code", "full_name", "school_year");
            StudentValidation.RequireSchoolYear(SchoolYear);
            StudentValidation.OptionalDate("birth_date", BirthDate);
            if (Gender is { Length: > 0 } gender && StudentGender.Label(gender) == "-")
            {
                throw new StudentValidationException("الجنس يجب أن يكون ذكراً أو أنثى");
            }

            if (Status is { Length: > 0 } status && !StudentStatusCodes.IsValid(status))
            {
                throw new StudentValidationException("وضعية التلميذ غير صالحة");
            }
        }
        catch (StudentValidationException sve)
        {
            error = sve.Message;
        }

        ValidationError = error;
        return error is null;
    }

    public void BeginNew(string schoolYear)
    {
        _editingId = null;
        OnPropertyChanged(nameof(CanCorrect));
        _loadedUpdatedAt = null;
        ConflictMessage = null;
        SchoolYear = schoolYear;
        Code = FullName = string.Empty;
        FamilyName = BirthDate = BirthPlace = Gender = Section = Level = SchoolName = Status = RegistrationType = null;
        Title = "تسجيل تلميذ";
        ValidationError = null;
        MarkClean();
    }

    public async Task BeginEditAsync(long id, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            StudentDto? student;
            if (_pilotGateway is not null)
            {
                Pencil2.Contracts.StudentRegisterDetailResponse detail = await _pilotGateway
                    .GetRegisterDetailAsync(SchoolYear, studentId: id, code: null, ct)
                    .ConfigureAwait(true);
                student = detail.Found ? detail.Student : null;
            }
            else
            {
                var rows = await _queries.ListCodeIndexAsync(SchoolYear, ct);
                var entry = rows.FirstOrDefault(r => r.Id == id);
                if (entry is null)
                {
                    _prompts.Toast("التلميذ غير موجود", isError: true);
                    return;
                }

                student = await _queries.GetByCodeAsync(entry.Code, SchoolYear, ct);
            }

            if (student is null)
            {
                _prompts.Toast("التلميذ غير موجود", isError: true);
                return;
            }

            _editingId = id;
            _loadedUpdatedAt = student.UpdatedAt;
            ConflictMessage = null;
            Code = student.Code;
            FullName = student.FullName;
            FamilyName = student.FamilyName;
            BirthDate = student.BirthDate;
            BirthPlace = student.BirthPlace;
            Gender = NormalizeGenderCode(student.Gender);
            Section = student.Section;
            Level = student.Level;
            SchoolName = student.SchoolName;
            Status = student.Status;
            RegistrationType = student.RegistrationType;
            SchoolYear = student.SchoolYear;
            OnPropertyChanged(nameof(CanCorrect));
            Title = "تعديل تلميذ";
            ValidationError = null;
            MarkClean();
        }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        if (!Validate())
        {
            _prompts.Toast(ValidationError ?? "تعذر الحفظ", isError: true);
            return;
        }

        using IDisposable busy = BeginBusy();
        SetArchiveReview(null);
        try
        {
            if (_editingId is null)
            {
                await _commands.CreateAsync(new CreateStudentRequest(
                    Code.Trim(), FullName.Trim(), BlankToNull(FamilyName), BirthDate,
                    BlankToNull(BirthPlace), BlankToNull(Gender), BlankToNull(Section),
                    BlankToNull(Level), BlankToNull(SchoolName), SchoolYear.Trim(),
                    BlankToNull(Status), BlankToNull(RegistrationType)),
                    ct);
                _prompts.Toast("تم تسجيل التلميذ");
            }
            else
            {
                var fields = EditFields();
                var (success, error, _) = await _commands.UpdateAsync(_editingId.Value, fields, _loadedUpdatedAt, ct);
                if (!success) { _prompts.Toast(error ?? "تعذر الحفظ", isError: true); return; }
                _prompts.Toast("تم حفظ التعديلات");
            }

            ConflictMessage = null;
            MarkClean();
        }
        catch (BusinessRuleException bre) when (string.Equals(bre.Code, "CONCURRENT_CHANGE", StringComparison.Ordinal))
        {
            ConflictMessage = "تم تعديل بيانات التلميذ في جلسة أخرى؛ يرجى إعادة التحميل.";
            _prompts.Toast("تعذر الحفظ لوجود تعارض في البيانات", isError: true);
        }
        catch (RosterArchiveException conflict)
        {
            SetArchiveReview(new StudentArchiveReviewRequest(conflict.MatchId, SchoolYear.Trim()));
            ConflictMessage = conflict.Message;
            _prompts.Toast(conflict.Message, isError: true);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private void SetArchiveReview(StudentArchiveReviewRequest? review)
    {
        _archiveReview = review;
        OnPropertyChanged(nameof(HasArchiveIdentityConflict));
        ReviewArchiveIdentityCommand.NotifyCanExecuteChanged();
    }

    private async Task CorrectAsync(CancellationToken ct)
    {
        if (!CanCorrect || !Validate() || _editingId is not long id
            || _actors is null || _messages is null || _schoolYears is null)
        {
            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        void Invalidate(string _) => cancellation.Cancel();
        _schoolYears.ActiveYearChanged += Invalidate;
        try
        {
            await ConfirmAndCorrectAsync(id, cancellation.Token);
        }
        finally
        {
            _schoolYears.ActiveYearChanged -= Invalidate;
        }
    }

    private async Task ConfirmAndCorrectAsync(long id, CancellationToken ct)
    {
        IActorProvider actors = _actors!;
        ISchoolYearProvider schoolYears = _schoolYears!;
        ActorContext actor = actors.Current;
        string year = SchoolYear.Trim();
        if (await schoolYears.GetActiveAsync(ct) != year)
        {
            _prompts.Toast("تغيرت وجهة العمل؛ أعد تأكيد التصحيح.", isError: true);
            return;
        }

        var fields = EditFields();
        DateTime? expectedUpdatedAt = _loadedUpdatedAt;
        var request = new StudentCorrectionRequest(id, year, fields, expectedUpdatedAt, string.Empty);
        using PendingCorrection pending = _corrections!.Prepare(StudentCommandService.CorrectionFor(request, actor.CycleCode));
        ConfirmResult confirmation = await _messages!.ConfirmAsync(new ConfirmRequest(
            "تصحيح بيانات تاريخية",
            $"تصحيح سجل التلميذ «{Code}» للسنة {year}، السلك {actor.CycleCode}، القسم {Section}.",
            ConfirmType.Warning,
            Detail: "قد يؤثر التصحيح في النتائج والوثائق. سيعدل هذا السجل السنوي فقط، ولن يغير سجلات السنوات الأخرى.",
            ConfirmText: "تأكيد التصحيح",
            RequireInput: true,
            InputPlaceholder: "سبب التصحيح مطلوب"), ct);
        if (!confirmation.Confirmed || ct.IsCancellationRequested)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(confirmation.Input))
        {
            _prompts.Toast("سبب التصحيح مطلوب", isError: true);
            return;
        }

        ActorContext current = actors.Current;
        if (current.UserId != actor.UserId || current.CycleCode != actor.CycleCode
            || _editingId != id || SchoolYear.Trim() != year
            || await schoolYears.GetActiveAsync(ct) != year)
        {
            _prompts.Toast("تغيرت وجهة العمل؛ أعد تأكيد التصحيح.", isError: true);
            return;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            using ConfirmedCorrection confirmed = pending.Confirm(confirmation.Input);
            request = request with { Reason = confirmation.Input.Trim() };
            var (success, error, updated) = await confirmed.ExecuteAsync(
                token => _commands.CorrectHistoricalStudentAsync(request, token), ct);
            if (!success || updated != 1)
            {
                _prompts.Toast(error ?? "تعذر التصحيح", isError: true);
                return;
            }

            ConflictMessage = null;
            var currentRequest = request with { Fields = EditFields(), ExpectedUpdatedAt = _loadedUpdatedAt };
            if (_editingId == id && StudentCommandService.CorrectionFor(currentRequest, actor.CycleCode) == confirmed.Operation)
            {
                MarkClean();
            }
            _prompts.Toast("تم تصحيح سجل التلميذ");
        }
        catch (BusinessRuleException ex) when (ex.Code == "CONCURRENT_CHANGE")
        {
            ConflictMessage = "تم تعديل بيانات التلميذ في جلسة أخرى؛ يرجى إعادة التحميل.";
            _prompts.Toast("تعذر الحفظ لوجود تعارض في البيانات", isError: true);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private Dictionary<string, object?> EditFields() => new()
    {
        ["code"] = Code.Trim(), ["full_name"] = FullName.Trim(),
        ["family_name"] = BlankToNull(FamilyName), ["birth_date"] = BirthDate,
        ["birth_place"] = BlankToNull(BirthPlace), ["gender"] = BlankToNull(Gender),
        ["section"] = BlankToNull(Section), ["level"] = BlankToNull(Level),
        ["school_name"] = BlankToNull(SchoolName), ["school_year"] = SchoolYear.Trim(),
        ["status"] = BlankToNull(Status), ["registration_type"] = BlankToNull(RegistrationType),
    };

    private static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Normalizes any known gender spelling to the M/F editor codes
    /// (unknown/blank → empty string).
    /// </summary>
    private static string NormalizeGenderCode(string? gender) =>
        StudentGender.Label(gender) switch
        {
            "ذكر" => "M",
            "أنثى" => "F",
            _ => string.Empty,
        };
}
