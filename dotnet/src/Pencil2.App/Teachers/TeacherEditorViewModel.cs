// Slice 2 (staff detail/create/edit): teacher create/edit form view-model.
// Legacy contract (teachers-list.js): add/edit form with required name,
// optional subject/phone/email, hidden id, cancel restoring prior values.
// Validation errors surface inline per field and via IMessageService.

using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers;

public sealed record TeacherFunctionOption(string? Code, string? Title, string DisplayLabel);

public sealed class TeacherSavedEventArgs(int? teacherId, bool isNew) : EventArgs
{
    public int? TeacherId { get; } = teacherId;
    public bool IsNew { get; } = isNew;
}

public sealed class TeacherEditorViewModel : PageViewModel
{
    private readonly TeacherService _teachers;
    private readonly IMessageService? _messages;

    internal bool IsRemote => _teachers.IsRemote;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly IActorProvider? _actors;
    private readonly ICorrectionSessionEvents? _correctionSessionEvents;
    private readonly TimeProvider _clock;
    private readonly CorrectionExecution? _corrections;
    private readonly RosterArchiveService? _archive;
    private readonly ILocalizer _localizer;
    private long? _archiveMatchId;
    private readonly IAsyncRelayCommand _saveCommand;
    private readonly IAsyncRelayCommand _closeCommand;
    private readonly IAsyncRelayCommand _reloadCommand;
    private readonly IRelayCommand _beginCorrectionCommand;
    private readonly IAsyncRelayCommand _correctCommand;
    private int? _editingId;
    private DateTime? _loadedUpdatedAt;
    private string _loadedSchoolYear = string.Empty;
    private bool _isCorrectionMode;
    private bool _statusIsError;
    private string? _conflictMessage;
    private string _snapshotName = string.Empty;
    private TeacherFormFields _snapshot = new(string.Empty, null, null, null, null, null);
    private string? _statusMessage;
    private string _schoolYear = string.Empty;
    private string _fullName = string.Empty;
    private string? _ppr;
    private string? _subject;
    private string? _functionCode;
    private string? _phone;
    private string? _email;
    private string? _fullNameError;
    private string? _pprError;
    private string? _emailError;
    private string? _phoneError;
    private IReadOnlyList<string> _subjectOptions = [];
    private IReadOnlyList<TeacherFunctionOption> _functionOptions = [];

    public TeacherEditorViewModel(
        TeacherService teachers,
        ICommandErrorSink errors,
        IMessageService? messages = null,
        ISchoolYearProvider? schoolYears = null,
        IActorProvider? actors = null,
        TimeProvider? clock = null,
        CorrectionExecution? corrections = null,
        RosterArchiveService? archive = null,
        ILocalizer? localizer = null)
        : base(errors)
    {
        _teachers = teachers;
        _messages = messages;
        _schoolYears = schoolYears;
        _actors = actors;
        _correctionSessionEvents = actors as ICorrectionSessionEvents;
        _clock = clock ?? TimeProvider.System;
        _corrections = corrections;
        _archive = archive;
        _localizer = localizer ?? new ResxLocalizer();
        ReviewArchiveIdentityCommand = GuardedCommand(ReviewArchiveIdentityAsync, () => !IsBusy && HasArchiveIdentityConflict);
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged += OnSessionContextChanged;
        }
        _saveCommand = GuardedCommand(ct => SaveAsync(ct), () => !IsBusy && IsCurrentYear);
        SaveCommand = _saveCommand;
        _closeCommand = GuardedCommand(RequestCloseAsync, () => !IsBusy);
        CloseCommand = _closeCommand;
        _reloadCommand = GuardedCommand(async ct =>
        {
            if (_editingId is int id && await CanDiscardAsync(ct) && _editingId == id)
            {
                await BeginEditAsync(id, ct);
            }
        }, () => !IsBusy && _editingId.HasValue);
        ReloadCommand = _reloadCommand;
        _beginCorrectionCommand = GuardedSyncCommand(BeginCorrection, () => !IsBusy && CanCorrect && !IsCorrectionMode);
        BeginCorrectionCommand = _beginCorrectionCommand;
        _correctCommand = GuardedCommand(ct => CorrectAsync(ct), () => !IsBusy && CanCorrect && IsCorrectionMode);
        CorrectCommand = _correctCommand;
        SetDropdownOptions([]);
    }

    /// <summary>Raised after a successful save.</summary>
    public event EventHandler<TeacherSavedEventArgs>? Saved;

    /// <summary>Raised when the user explicitly closes or cancels out of the modal editor.</summary>
    public event EventHandler? CloseRequested;

    public ICommand SaveCommand { get; }

    public ICommand CloseCommand { get; }

    public ICommand ReloadCommand { get; }
    public IAsyncRelayCommand ReviewArchiveIdentityCommand { get; }
    public string ReviewArchiveIdentityLabel => _localizer.GetString("RosterArchive_ReviewIdentity");
    public bool HasArchiveIdentityConflict => _archiveMatchId is not null && _archive is not null && _actors is not null;
    public ICommand BeginCorrectionCommand { get; }
    public ICommand CorrectCommand { get; }

    public bool IsCorrectionMode => _isCorrectionMode;
    public bool CanStartCorrection => CanCorrect && !IsCorrectionMode;
    public bool ShowSaveAction => !IsCorrectionMode;

    public bool IsCurrentYear
    {
        get
        {
            try
            {
                return SchoolYearCalendar.ValidateSchoolYear(SchoolYear) == SchoolYearCalendar.FromTimeProvider(_clock);
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }

    public bool CanEditFields => !IsBusy && (IsCurrentYear || (IsCorrectionMode && CanCorrect));
    public bool IsReadOnlyYear => !IsCurrentYear;

    public bool CanCorrect
    {
        get
        {
            if (_editingId is null || _actors is null || _messages is null || _schoolYears is null
                || _corrections is null || !_teachers.SupportsHistoricalCorrection || SchoolYear != _loadedSchoolYear)
            {
                return false;
            }

            try
            {
                ActorContext actor = _actors.Current;
                string year = SchoolYearCalendar.ValidateSchoolYear(SchoolYear);
                return string.CompareOrdinal(year, SchoolYearCalendar.FromTimeProvider(_clock)) < 0
                    && AccessPolicy.IsAllowed(actor, Capability.YearReopen)
                    && AccessPolicy.IsAllowed(actor, Capability.TeachersWrite);
            }
            catch (Exception ex) when (ex is AuthorizationException or ArgumentException)
            {
                return false;
            }
        }
    }

    public string? ConflictMessage
    {
        get => _conflictMessage;
        private set
        {
            if (SetProperty(ref _conflictMessage, value))
            {
                OnPropertyChanged(nameof(HasConflict));
                _reloadCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasConflict => !string.IsNullOrEmpty(_conflictMessage);

    public bool IsNew => _editingId is null;

    public string Title => IsNew ? "إضافة أستاذ" : $"تعديل: {_snapshotName}";

    public string Subtitle => IsNew
        ? "أدخل بيانات الأستاذ الأساسية لإضافته إلى قائمة السنة الدراسية."
        : "حدّث بيانات الأستاذ الأساسية ثم احفظ التغييرات.";

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy))
        {
            OnPropertyChanged(nameof(CanEditFields));
        }
        if (e.PropertyName is null or nameof(IsBusy) or nameof(IsDirty) or nameof(HasConflict)
            or nameof(IsCorrectionMode) or nameof(SchoolYear))
        {
            _saveCommand.NotifyCanExecuteChanged();
            _closeCommand.NotifyCanExecuteChanged();
            _reloadCommand.NotifyCanExecuteChanged();
            _beginCorrectionCommand.NotifyCanExecuteChanged();
            _correctCommand.NotifyCanExecuteChanged();
            ReviewArchiveIdentityCommand.NotifyCanExecuteChanged();
        }
    }

    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            SetTracked(ref _schoolYear, value ?? string.Empty);
            RaiseCorrectionState();
        }
    }

    public string FullName
    {
        get => _fullName;
        set => SetTracked(ref _fullName, value ?? string.Empty);
    }

    public string? Ppr
    {
        get => _ppr;
        set => SetTracked(ref _ppr, value);
    }

    public IReadOnlyList<string> SubjectOptions
    {
        get => _subjectOptions;
        private set => SetProperty(ref _subjectOptions, value);
    }

    public IReadOnlyList<TeacherFunctionOption> FunctionOptions
    {
        get => _functionOptions;
        private set => SetProperty(ref _functionOptions, value);
    }

    public string? Subject
    {
        get => _subject;
        set => SetTracked(ref _subject, string.IsNullOrEmpty(value) ? null : value);
    }

    public string? FunctionCode
    {
        get => _functionCode;
        set
        {
            string? normalized = NormalizeFunctionSelection(value);
            if (SetProperty(ref _functionCode, normalized))
            {
                MarkDirty();
                OnPropertyChanged(nameof(SelectedFunction));
            }
        }
    }

    public TeacherFunctionOption? SelectedFunction
    {
        get => FunctionOptions.FirstOrDefault(option => option.Code == FunctionCode);
        set
        {
            // Replacing the options briefly clears the WPF selection. The blank option is the explicit clear action.
            if (value is not null)
            {
                FunctionCode = value.Code;
            }
        }
    }

    public string? Phone
    {
        get => _phone;
        set => SetTracked(ref _phone, value);
    }

    public string? Email
    {
        get => _email;
        set => SetTracked(ref _email, value);
    }

    public string? FullNameError
    {
        get => _fullNameError;
        private set => SetProperty(ref _fullNameError, value);
    }

    public string? PprError
    {
        get => _pprError;
        private set => SetProperty(ref _pprError, value);
    }

    public string? EmailError
    {
        get => _emailError;
        private set => SetProperty(ref _emailError, value);
    }

    public string? PhoneError
    {
        get => _phoneError;
        private set => SetProperty(ref _phoneError, value);
    }

    public bool HasErrors =>
        FullNameError is not null || PprError is not null ||
        EmailError is not null || PhoneError is not null;

    public string? StatusMessage
    {
        get => _statusMessage;
        private set
        {
            if (SetProperty(ref _statusMessage, value))
            {
                OnPropertyChanged(nameof(HasStatusMessage));
            }
        }
    }

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    public bool StatusIsError
    {
        get => _statusIsError;
        private set => SetProperty(ref _statusIsError, value);
    }

    /// <summary>Prepares a blank create form for the given school year.</summary>
    public async Task BeginNewAsync(string schoolYear, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        string year = schoolYear.Trim();
        TeacherEditorContext context = await _teachers.LoadEditorContextAsync(year, cancellation.Token).ConfigureAwait(true);
        cancellation.Token.ThrowIfCancellationRequested();

        _editingId = null;
        _loadedUpdatedAt = null;
        _loadedSchoolYear = year;
        _isCorrectionMode = false;
        ConflictMessage = null;
        _snapshotName = string.Empty;
        _snapshot = new TeacherFormFields(string.Empty, null, null, null, null, null);
        _schoolYear = year;
        _fullName = string.Empty;
        _ppr = _subject = _phone = _email = null;
        SetDropdownOptions(context.YearRoster);
        ClearErrors();
        StatusIsError = false;
        StatusMessage = null;
        MarkClean();
        RaiseAll();
    }

    /// <summary>Loads an existing teacher into the edit form.</summary>
    public async Task<bool> BeginEditAsync(int teacherId, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        TeacherEditorContext context = await _teachers.LoadEditorContextAsync(teacherId, cancellation.Token).ConfigureAwait(true);
        cancellation.Token.ThrowIfCancellationRequested();
        Teacher? teacher = context.Teacher;
        if (teacher is null || teacher.DeletedAt is not null)
        {
            StatusIsError = true;
            StatusMessage = "الأستاذ غير موجود";
            return false;
        }

        _editingId = teacher.Id;
        _loadedUpdatedAt = teacher.UpdatedAt;
        _loadedSchoolYear = teacher.SchoolYear;
        _isCorrectionMode = false;
        ConflictMessage = null;
        _snapshotName = teacher.FullName;
        _schoolYear = teacher.SchoolYear;
        _fullName = teacher.FullName;
        _ppr = teacher.Ppr;
        _subject = teacher.Subject;
        _phone = teacher.Phone;
        _email = teacher.Email;
        SetDropdownOptions(context.YearRoster, teacher);
        _snapshot = CurrentFields();
        ClearErrors();
        StatusIsError = false;
        StatusMessage = null;
        MarkClean();
        RaiseAll();
        return true;
    }

    /// <summary>Validates and saves (Add when new, Update otherwise).</summary>
    public async Task<bool> SaveAsync(CancellationToken ct = default)
    {
        if (!IsCurrentYear || (!IsNew && SchoolYear != _loadedSchoolYear))
        {
            StatusIsError = true;
            StatusMessage = "السنة التاريخية للقراءة فقط؛ استخدم التصحيح المصرح به.";
            _messages?.Toast(StatusMessage, MessageSeverity.Error);
            return false;
        }

        var fields = CurrentFields();
        var issues = TeacherFormValidation.Validate(fields);
        ApplyErrors(issues);
        if (issues.Count > 0)
        {
            StatusIsError = true;
            StatusMessage = "المرجو تصحيح الحقول المحددة";
            _messages?.ReportValidation(issues.Select(i =>
                new FieldValidation(i.Field, i.Message, MessageSeverity.Error)));
            _messages?.Toast("تعذر الحفظ: تحقق من الحقول", MessageSeverity.Error);
            return false;
        }

        using IDisposable busy = BeginBusy();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        bool isNew = IsNew;
        SetArchiveMatch(null);
        int? id = _editingId;
        var upsert = TeacherFormValidation.ToUpsert(fields, SchoolYear);
        try
        {
            TeacherSaveResult saveResult = isNew
                ? await _teachers.AddWithResultAsync(upsert, cancellation.Token).ConfigureAwait(true)
                : await _teachers.UpdateWithResultAsync(id!.Value, upsert, _loadedUpdatedAt, cancellation.Token).ConfigureAwait(true);
            if (saveResult.Failure is { } failure)
            {
                if (failure.Code == RosterArchiveCodes.IdentityConflict)
                {
                    SetArchiveMatch(failure.MatchId);
                    ConflictMessage = failure.Message;
                }
                ReportSaveFailure(failure.Code, failure.Message);
                return false;
            }

            TeacherUpsert savedFields = saveResult.NormalizedFields;
            _editingId = saveResult.TeacherId;
            _loadedUpdatedAt = saveResult.UpdatedAt;
            _loadedSchoolYear = savedFields.SchoolYear;
            if (fields != CurrentFields())
            {
                _snapshot = new TeacherFormFields(savedFields.FullName, savedFields.Ppr, savedFields.Subject,
                    NormalizeFunctionSelection(savedFields.FunctionCode), savedFields.Phone, savedFields.Email);
                _snapshotName = savedFields.FullName;
                MarkDirty();
                StatusMessage = _localizer.CurrentCulture.TwoLetterISOLanguageName == "fr"
                    ? "Enregistrement précédent confirmé. Modifications récentes en attente."
                    : "تم حفظ البيانات السابقة. بقيت تعديلات أحدث.";
                RaiseAll();
                return false;
            }
            _schoolYear = savedFields.SchoolYear;
            _fullName = savedFields.FullName;
            _ppr = savedFields.Ppr;
            _subject = savedFields.Subject;
            _functionCode = NormalizeFunctionSelection(savedFields.FunctionCode);
            _phone = savedFields.Phone;
            _email = savedFields.Email;
            _snapshot = CurrentFields();
            _snapshotName = savedFields.FullName;
            ConflictMessage = null;
            MarkClean();
            StatusIsError = false;
            StatusMessage = "تم الحفظ";
            _messages?.Toast("تم الحفظ", MessageSeverity.Success);
            RaiseAll();
            Saved?.Invoke(this, new TeacherSavedEventArgs(saveResult.TeacherId, isNew));
            return true;
        }
        catch (BusinessRuleException bre) when (string.Equals(bre.Code, "CONCURRENT_CHANGE", StringComparison.Ordinal))
        {
            ConflictMessage = "تم تعديل بيانات الأستاذ في جلسة أخرى؛ يرجى إعادة التحميل.";
            StatusIsError = true;
            StatusMessage = "تعذر الحفظ لوجود تعارض في البيانات";
            _messages?.Toast("تعذر الحفظ لوجود تعارض في البيانات", MessageSeverity.Error);
            return false;
        }
    }

    private void SetArchiveMatch(long? id)
    {
        _archiveMatchId = id;
        OnPropertyChanged(nameof(HasArchiveIdentityConflict));
        ReviewArchiveIdentityCommand.NotifyCanExecuteChanged();
    }

    private async Task ReviewArchiveIdentityAsync(CancellationToken ct)
    {
        if (_archiveMatchId is not long id || _archive is null || _actors is null)
        {
            return;
        }

        string cycle = AccessPolicy.RequireCycle(_actors.Current);
        RosterArchivePage page = await _archive.ListTeachersAsync(SchoolYear, cycle, RosterListScope.Archived, ct);
        RosterArchiveCandidate? match = page.Rows.FirstOrDefault(row => row.Id == id);
        StatusIsError = match is null;
        StatusMessage = match is null ? _localizer.GetString("RosterArchive_ReviewUnavailable")
            : _localizer.GetString("RosterArchive_IdentityDetails", match.DisplayName, match.Identifier, match.SchoolYear);
    }

    /// <summary>Restores the last loaded/saved values (legacy cancel behavior).</summary>
    public void Cancel()
    {
        SetArchiveMatch(null);
        _isCorrectionMode = false;
        _schoolYear = _loadedSchoolYear;
        _fullName = _snapshot.FullName;
        _ppr = _snapshot.Ppr;
        _subject = _snapshot.Subject;
        _functionCode = _snapshot.FunctionCode;
        _phone = _snapshot.Phone;
        _email = _snapshot.Email;
        ClearErrors();
        StatusIsError = false;
        StatusMessage = null;
        MarkClean();
        RaiseAll();
    }

    private async Task<bool> CanDiscardAsync(CancellationToken ct)
    {
        if (!IsDirty || _messages is null) { return true; }
        var fields = CurrentFields();
        bool french = _localizer.CurrentCulture.TwoLetterISOLanguageName == "fr";
        var answer = await _messages.ConfirmAsync(new(
            french ? "Modifications non enregistrées" : "تعديلات غير محفوظة",
            french ? "Abandonner les modifications de cette fiche ?" : "هل تريد تجاهل تعديلات بيانات الأستاذ؟",
            ConfirmType.Warning, ConfirmText: french ? "Abandonner" : "تجاهل", CancelText: french ? "Rester" : "بقاء"), ct);
        return answer.Confirmed && !ct.IsCancellationRequested && fields == CurrentFields();
    }

    private async Task RequestCloseAsync(CancellationToken ct)
    {
        if (!await CanDiscardAsync(ct))
        {
            return;
        }

        Cancel();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private TeacherFormFields CurrentFields() =>
        new(FullName, Ppr, Subject, FunctionCode, Phone, Email);

    private void BeginCorrection()
    {
        if (!CanCorrect)
        {
            throw new InvalidOperationException("Teacher correction is not available for this destination.");
        }

        _isCorrectionMode = true;
        RaiseCorrectionState();
    }

    public async Task CorrectAsync(CancellationToken ct = default)
    {
        if (!CanCorrect || !IsCorrectionMode || _editingId is not int id || _loadedUpdatedAt is not DateTime updatedAt)
        {
            throw new InvalidOperationException("Teacher correction is not available for this destination.");
        }

        TeacherFormFields fields = CurrentFields();
        IReadOnlyList<TeacherFieldIssue> issues = TeacherFormValidation.Validate(fields);
        ApplyErrors(issues);
        if (issues.Count > 0)
        {
            StatusIsError = true;
            StatusMessage = "المرجو تصحيح الحقول المحددة";
            _messages!.ReportValidation(issues.Select(issue =>
                new FieldValidation(issue.Field, issue.Message, MessageSeverity.Error)));
            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        bool retryCorrection = false;
        void Invalidate(string _) => cancellation.Cancel();
        _schoolYears!.ActiveYearChanged += Invalidate;
        try
        {
            await ConfirmCorrectionAsync(id, updatedAt, fields, cancellation.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusIsError = true;
            StatusMessage = "ألغي التصحيح بسبب تغير وجهة العمل أو إلغاء العملية.";
        }
        catch (BusinessRuleException ex) when (ex.Code == "CONCURRENT_CHANGE")
        {
            ConflictMessage = "تم تعديل بيانات الأستاذ أو نطاقه في جلسة أخرى؛ يرجى إعادة التحميل.";
            StatusIsError = true;
            StatusMessage = "تعذر التصحيح لوجود تعارض في البيانات";
            _messages!.Toast(StatusMessage, MessageSeverity.Error);
        }
        catch (BusinessRuleException bre) when (bre.Code == TeacherFailure.DuplicatePpr.Code)
        {
            ReportSaveFailure(TeacherFailure.DuplicatePpr.Code, TeacherFailure.DuplicatePpr.Message);
            retryCorrection = true;
        }
        finally
        {
            _schoolYears.ActiveYearChanged -= Invalidate;
            _isCorrectionMode = retryCorrection && _isCorrectionMode;
            RaiseCorrectionState();
        }
    }

    private async Task ConfirmCorrectionAsync(int id, DateTime updatedAt, TeacherFormFields fields, CancellationToken ct)
    {
        string year = _loadedSchoolYear;
        ActorContext actor = _actors!.Current;
        if (await _schoolYears!.GetActiveAsync(ct).ConfigureAwait(true) != year)
        {
            throw new InvalidOperationException("The selected school year changed before confirmation.");
        }

        TeacherCorrectionRequest request = await _teachers.CaptureCorrectionAsync(
            id, TeacherFormValidation.ToUpsert(fields, year), updatedAt, ct).ConfigureAwait(true);
        using PendingCorrection pending = _corrections!.Prepare(TeacherCorrection.For(request, actor.CycleCode));
        ConfirmResult answer = await _messages!.ConfirmAsync(
            BuildCorrectionConfirmation(id, year, actor, request), ct).ConfigureAwait(true);
        if (!answer.Confirmed || ct.IsCancellationRequested)
        {
            Cancel();
            return;
        }

        if (string.IsNullOrWhiteSpace(answer.Input))
        {
            StatusIsError = true;
            StatusMessage = "سبب التصحيح مطلوب";
            _messages.Toast(StatusMessage, MessageSeverity.Error);
            return;
        }

        await ApplyConfirmedCorrectionAsync(id, year, pending, request, answer.Input, ct).ConfigureAwait(true);
    }

    private static ConfirmRequest BuildCorrectionConfirmation(
        int id, string year, ActorContext actor, TeacherCorrectionRequest request)
    {
        string cycles = string.Join("، ", System.Text.Json.JsonSerializer.Deserialize<string[]>(request.CycleScope)!);
        TeacherUpsert values = request.Fields;
        string functionEffects = DescribeFunctionEffects(request.FunctionMetadata);
        return new ConfirmRequest(
            "تصحيح بيانات أستاذ تاريخية",
            $"تصحيح الأستاذ رقم {id} للسنة {year}، السلك المحدد {actor.CycleCode}، الأسلاك المرتبطة: {cycles}.",
            ConfirmType.Warning,
            Detail: "البيانات سنوية؛ يؤثر التعديل في هذا السجل ووثائقه عبر أسلاكه، لا في سجلات السنوات الأخرى. "
                + $"القيم المطلوبة: الاسم {values.FullName}، رقم التأجير {values.Ppr}، المادة {values.Subject}، "
                + $"رمز المهمة {values.FunctionCode}، الهاتف {values.Phone}، البريد {values.Email}."
                + functionEffects,
            ConfirmText: "تأكيد التصحيح",
            RequireInput: true,
            InputPlaceholder: "سبب التصحيح مطلوب");
    }

    private async Task ApplyConfirmedCorrectionAsync(
        int id,
        string year,
        PendingCorrection pending,
        TeacherCorrectionRequest request,
        string reason,
        CancellationToken ct)
    {
        if (_editingId != id || SchoolYear != year || await _schoolYears!.GetActiveAsync(ct).ConfigureAwait(true) != year)
        {
            throw new InvalidOperationException("The teacher correction destination changed.");
        }

        using IDisposable busy = BeginBusy();
        using ConfirmedCorrection confirmed = pending.Confirm(reason);
        await confirmed.ExecuteAsync(
            token => _teachers.CorrectHistoricalTeacherAsync(request with { Reason = reason.Trim() }, token), ct)
            .ConfigureAwait(true);

        await BeginEditAsync(id, ct).ConfigureAwait(true);
        StatusIsError = false;
        StatusMessage = "تم تصحيح سجل الأستاذ";
        _messages!.Toast(StatusMessage, MessageSeverity.Success);
        Saved?.Invoke(this, new TeacherSavedEventArgs(id, false));
    }

    private static string DescribeFunctionEffects(TeacherFunctionMetadata? metadata)
    {
        if (metadata is null)
        {
            return string.Empty;
        }

        string scope = metadata.ScopeType == MinistryFunctionClassifier.ScopeTypes.InstitutionWide
            ? "مشترك على مستوى المؤسسة"
            : "مكلّف";
        return $" عنوان المهمة: {metadata.FunctionTitle ?? "—"}، النطاق: {scope}.";
    }

    private void ReportSaveFailure(string code, string message)
    {
        if (code is "DUPLICATE_PPR" or RosterArchiveCodes.IdentityConflict)
        {
            PprError = message;
            OnPropertyChanged(nameof(HasErrors));
        }

        StatusIsError = true;
        StatusMessage = message;
        _messages?.Toast(message, MessageSeverity.Error);
    }

    private void RaiseCorrectionState()
    {
        OnPropertyChanged(nameof(IsCorrectionMode));
        OnPropertyChanged(nameof(CanStartCorrection));
        OnPropertyChanged(nameof(ShowSaveAction));
        OnPropertyChanged(nameof(IsCurrentYear));
        OnPropertyChanged(nameof(IsReadOnlyYear));
        OnPropertyChanged(nameof(CanCorrect));
        OnPropertyChanged(nameof(CanEditFields));
    }

    private void ApplyErrors(IReadOnlyList<TeacherFieldIssue> issues)
    {
        ClearErrors();
        foreach (var issue in issues)
        {
            if (issue.Field == TeacherFormValidation.FullNameField)
            {
                FullNameError = issue.Message;
            }
            else if (issue.Field == TeacherFormValidation.PprField)
            {
                PprError = issue.Message;
            }
            else if (issue.Field == TeacherFormValidation.EmailField)
            {
                EmailError = issue.Message;
            }
            else if (issue.Field == TeacherFormValidation.PhoneField)
            {
                PhoneError = issue.Message;
            }
        }

        OnPropertyChanged(nameof(HasErrors));
    }

    private void ClearErrors()
    {
        FullNameError = PprError = EmailError = PhoneError = null;
        OnPropertyChanged(nameof(HasErrors));
    }

    private void RaiseAll()
    {
        OnPropertyChanged(nameof(IsNew));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(SchoolYear));
        OnPropertyChanged(nameof(FullName));
        OnPropertyChanged(nameof(Ppr));
        OnPropertyChanged(nameof(Subject));
        OnPropertyChanged(nameof(FunctionCode));
        OnPropertyChanged(nameof(SelectedFunction));
        OnPropertyChanged(nameof(Phone));
        OnPropertyChanged(nameof(Email));
        RaiseCorrectionState();
    }

    private void SetTracked<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name))
        {
            MarkDirty();
        }
    }

    private static readonly StringComparer ArabicComparer = StringComparer.Create(CultureInfo.GetCultureInfo("ar"), ignoreCase: false);

    private void SetDropdownOptions(IReadOnlyList<Teacher> teachers, Teacher? current = null)
    {
        IEnumerable<Teacher> liveTeachers = teachers.Where(teacher => teacher.DeletedAt is null);
        if (current is not null)
        {
            liveTeachers = liveTeachers.Append(current);
        }

        SubjectOptions = BuildSubjectOptions(liveTeachers);
        FunctionOptions = BuildFunctionOptions(liveTeachers);
        _functionCode = NormalizeFunctionSelection(current?.FunctionCode);
    }

    private string? NormalizeFunctionSelection(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        string trimmed = code.Trim();
        return FunctionOptions.FirstOrDefault(option => string.Equals(option.Code, trimmed, StringComparison.OrdinalIgnoreCase))?.Code
            ?? trimmed;
    }

    private static List<string> BuildSubjectOptions(IEnumerable<Teacher> teachers) =>
        SubjectCatalog.CodeToLabel
            .Where(pair => !SubjectCatalog.IsNonExamSubject(pair.Key))
            .Select(pair => pair.Value)
            .Concat(teachers.SelectMany(teacher => new[] { teacher.SpecialtySubject, teacher.Subject }))
            .Where(subject => !string.IsNullOrWhiteSpace(subject))
            .Select(subject => subject!.Trim())
            .Distinct(StringComparer.Ordinal)
            .Order(ArabicComparer)
            .ToList();

    private static IReadOnlyList<TeacherFunctionOption> BuildFunctionOptions(IEnumerable<Teacher> teachers)
    {
        IEnumerable<TeacherFunctionOption> customOptions = teachers
            .Where(teacher => !string.IsNullOrWhiteSpace(teacher.FunctionCode))
            .GroupBy(teacher => teacher.FunctionCode!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => TeacherFunctionCatalog.GetDefaultTitle(group.Key) is null)
            .Select(group => FunctionOption(group.Key, TeacherFunctionCatalog.ResolveTitle(group.Key, group)))
            .OrderBy(option => option.DisplayLabel, ArabicComparer);

        return [
            new(null, null, "— بدون تحديد —"),
            .. TeacherFunctionCatalog.Defaults.Select(entry => FunctionOption(entry.Code, entry.Title)),
            .. customOptions,
        ];
    }

    private void OnSessionContextChanged()
    {
        if (_isCorrectionMode)
        {
            _isCorrectionMode = false;
        }

        RaiseCorrectionState();
    }

    public override void Dispose()
    {
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged -= OnSessionContextChanged;
        }

        base.Dispose();
    }

    private static TeacherFunctionOption FunctionOption(string code, string? title) =>
        new(code, title, title is null ? code : $"{title} ({code})");
}
