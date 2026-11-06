// Slice 2 (staff detail/create/edit): teacher create/edit form view-model.
// Legacy contract (teachers-list.js): add/edit form with required name,
// optional subject/phone/email, hidden id, cancel restoring prior values.
// Validation errors surface inline per field and via IMessageService.

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;

namespace Pencil2.App.Teachers;

public sealed class TeacherSavedEventArgs(int? teacherId, bool isNew) : EventArgs
{
    public int? TeacherId { get; } = teacherId;
    public bool IsNew { get; } = isNew;
}

public sealed class TeacherEditorViewModel : PageViewModel
{
    private readonly TeacherService _teachers;
    private readonly ITeacherRepository _repository;
    private readonly IMessageService? _messages;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly IActorProvider? _actors;
    private readonly TimeProvider _clock;
    private readonly CorrectionExecution? _corrections;
    private readonly IAsyncRelayCommand _saveCommand;
    private readonly IRelayCommand _cancelCommand;
    private readonly IRelayCommand _newCommand;
    private readonly IAsyncRelayCommand _reloadCommand;
    private readonly IRelayCommand _beginCorrectionCommand;
    private readonly IAsyncRelayCommand _correctCommand;
    private int? _editingId;
    private DateTime? _loadedUpdatedAt;
    private string _loadedSchoolYear = string.Empty;
    private bool _isCorrectionMode;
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

    public TeacherEditorViewModel(
        TeacherService teachers,
        ITeacherRepository repository,
        ICommandErrorSink errors,
        IMessageService? messages = null,
        ISchoolYearProvider? schoolYears = null,
        IActorProvider? actors = null,
        TimeProvider? clock = null,
        CorrectionExecution? corrections = null)
        : base(errors)
    {
        _teachers = teachers;
        _repository = repository;
        _messages = messages;
        _schoolYears = schoolYears;
        _actors = actors;
        _clock = clock ?? TimeProvider.System;
        _corrections = corrections;
        _saveCommand = GuardedCommand(ct => SaveAsync(ct), () => !IsBusy && IsCurrentYear);
        SaveCommand = _saveCommand;
        _cancelCommand = GuardedSyncCommand(Cancel, () => !IsBusy && (IsDirty || IsCorrectionMode));
        CancelCommand = _cancelCommand;
        _newCommand = GuardedSyncCommand(() => BeginNew(SchoolYear), () => !IsBusy && IsCurrentYear);
        NewCommand = _newCommand;
        _reloadCommand = GuardedCommand(ct => _editingId.HasValue ? BeginEditAsync(_editingId.Value, ct) : Task.CompletedTask, () => !IsBusy && _editingId.HasValue);
        ReloadCommand = _reloadCommand;
        _beginCorrectionCommand = GuardedSyncCommand(BeginCorrection, () => !IsBusy && CanCorrect && !IsCorrectionMode);
        BeginCorrectionCommand = _beginCorrectionCommand;
        _correctCommand = GuardedCommand(ct => CorrectAsync(ct), () => !IsBusy && CanCorrect && IsCorrectionMode);
        CorrectCommand = _correctCommand;
    }

    /// <summary>Raised after a successful save. TeacherId is null for creates
    /// (the service Add does not return the new id).</summary>
    public event EventHandler<TeacherSavedEventArgs>? Saved;

    public ICommand SaveCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand NewCommand { get; }

    public ICommand ReloadCommand { get; }
    public ICommand BeginCorrectionCommand { get; }
    public ICommand CorrectCommand { get; }

    public bool IsCorrectionMode => _isCorrectionMode;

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

    public bool CanEditFields => IsCurrentYear || (IsCorrectionMode && CanCorrect);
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

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is null or nameof(IsBusy) or nameof(IsDirty) or nameof(HasConflict)
            or nameof(IsCorrectionMode) or nameof(SchoolYear))
        {
            _saveCommand.NotifyCanExecuteChanged();
            _cancelCommand.NotifyCanExecuteChanged();
            _newCommand.NotifyCanExecuteChanged();
            _reloadCommand.NotifyCanExecuteChanged();
            _beginCorrectionCommand.NotifyCanExecuteChanged();
            _correctCommand.NotifyCanExecuteChanged();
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

    public string? Subject
    {
        get => _subject;
        set => SetTracked(ref _subject, value);
    }

    public string? FunctionCode
    {
        get => _functionCode;
        set => SetTracked(ref _functionCode, value);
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
        private set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>Prepares a blank create form for the given school year.</summary>
    public void BeginNew(string schoolYear)
    {
        _editingId = null;
        _loadedUpdatedAt = null;
        _loadedSchoolYear = schoolYear ?? string.Empty;
        _isCorrectionMode = false;
        ConflictMessage = null;
        _snapshotName = string.Empty;
        _snapshot = new TeacherFormFields(string.Empty, null, null, null, null, null);
        _schoolYear = schoolYear ?? string.Empty;
        _fullName = string.Empty;
        _ppr = _subject = _functionCode = _phone = _email = null;
        ClearErrors();
        StatusMessage = null;
        MarkClean();
        RaiseAll();
    }

    /// <summary>Loads an existing teacher into the edit form.</summary>
    public async Task<bool> BeginEditAsync(int teacherId, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        var teacher = await Task.Run(() => _repository.Find(teacherId, ct), ct)
            .ConfigureAwait(true);
        if (teacher is null || teacher.DeletedAt is not null)
        {
            StatusMessage = "الأستاذ غير موجود";
            return false;
        }

        _editingId = teacher.Id;
        _loadedUpdatedAt = teacher.UpdatedAt;
        _loadedSchoolYear = teacher.SchoolYear;
        _isCorrectionMode = false;
        ConflictMessage = null;
        _snapshotName = teacher.FullName;
        _snapshot = new TeacherFormFields(
            teacher.FullName, teacher.Ppr, teacher.Subject,
            teacher.FunctionCode, teacher.Phone, teacher.Email);
        _schoolYear = teacher.SchoolYear;
        _fullName = teacher.FullName;
        _ppr = teacher.Ppr;
        _subject = teacher.Subject;
        _functionCode = teacher.FunctionCode;
        _phone = teacher.Phone;
        _email = teacher.Email;
        ClearErrors();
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
            StatusMessage = "السنة التاريخية للقراءة فقط؛ استخدم التصحيح المصرح به.";
            _messages?.Toast(StatusMessage, MessageSeverity.Error);
            return false;
        }

        var fields = CurrentFields();
        var issues = TeacherFormValidation.Validate(fields);
        ApplyErrors(issues);
        if (issues.Count > 0)
        {
            StatusMessage = "المرجو تصحيح الحقول المحددة";
            _messages?.ReportValidation(issues.Select(i =>
                new FieldValidation(i.Field, i.Message, MessageSeverity.Error)));
            _messages?.Toast("تعذر الحفظ: تحقق من الحقول", MessageSeverity.Error);
            return false;
        }

        using IDisposable busy = BeginBusy();
        bool isNew = IsNew;
        int? id = _editingId;
        var upsert = TeacherFormValidation.ToUpsert(fields, SchoolYear);
        try
        {
            var failure = isNew
                ? await _teachers.AddAsync(upsert, ct).ConfigureAwait(true)
                : await _teachers.UpdateAsync(id!.Value, upsert, _loadedUpdatedAt, ct).ConfigureAwait(true);
            if (failure is not null)
            {
                StatusMessage = failure.Message;
                _messages?.Toast(failure.Message, MessageSeverity.Error);
                return false;
            }

            _snapshot = fields;
            _snapshotName = upsert.FullName;
            ConflictMessage = null;
            MarkClean();
            StatusMessage = "تم الحفظ";
            _messages?.Toast("تم الحفظ", MessageSeverity.Success);
            OnPropertyChanged(nameof(Title));
            Saved?.Invoke(this, new TeacherSavedEventArgs(id, isNew));
            return true;
        }
        catch (BusinessRuleException bre) when (string.Equals(bre.Code, "CONCURRENT_CHANGE", StringComparison.Ordinal))
        {
            ConflictMessage = "تم تعديل بيانات الأستاذ في جلسة أخرى؛ يرجى إعادة التحميل.";
            StatusMessage = "تعذر الحفظ لوجود تعارض في البيانات";
            _messages?.Toast("تعذر الحفظ لوجود تعارض في البيانات", MessageSeverity.Error);
            return false;
        }
    }

    /// <summary>Restores the last loaded/saved values (legacy cancel behavior).</summary>
    public void Cancel()
    {
        _isCorrectionMode = false;
        _schoolYear = _loadedSchoolYear;
        _fullName = _snapshot.FullName;
        _ppr = _snapshot.Ppr;
        _subject = _snapshot.Subject;
        _functionCode = _snapshot.FunctionCode;
        _phone = _snapshot.Phone;
        _email = _snapshot.Email;
        ClearErrors();
        StatusMessage = null;
        MarkClean();
        RaiseAll();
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
            StatusMessage = "المرجو تصحيح الحقول المحددة";
            _messages!.ReportValidation(issues.Select(issue =>
                new FieldValidation(issue.Field, issue.Message, MessageSeverity.Error)));
            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        void Invalidate(string _) => cancellation.Cancel();
        _schoolYears!.ActiveYearChanged += Invalidate;
        try
        {
            await ConfirmCorrectionAsync(id, updatedAt, fields, cancellation.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StatusMessage = "ألغي التصحيح بسبب تغير وجهة العمل أو إلغاء العملية.";
        }
        catch (BusinessRuleException ex) when (ex.Code == "CONCURRENT_CHANGE")
        {
            ConflictMessage = "تم تعديل بيانات الأستاذ أو نطاقه في جلسة أخرى؛ يرجى إعادة التحميل.";
            StatusMessage = "تعذر التصحيح لوجود تعارض في البيانات";
            _messages!.Toast(StatusMessage, MessageSeverity.Error);
        }
        finally
        {
            _schoolYears.ActiveYearChanged -= Invalidate;
            _isCorrectionMode = false;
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
        string cycles = string.Join("، ", System.Text.Json.JsonSerializer.Deserialize<string[]>(request.CycleScope)!);
        TeacherUpsert values = request.Fields;
        ConfirmResult answer = await _messages!.ConfirmAsync(new ConfirmRequest(
            "تصحيح بيانات أستاذ تاريخية",
            $"تصحيح الأستاذ رقم {id} للسنة {year}، السلك المحدد {actor.CycleCode}، الأسلاك المرتبطة: {cycles}.",
            ConfirmType.Warning,
            Detail: $"البيانات سنوية؛ يؤثر التعديل في هذا السجل ووثائقه عبر أسلاكه، لا في سجلات السنوات الأخرى. "
                + $"القيم المطلوبة: الاسم {values.FullName}، رقم التأجير {values.Ppr}، المادة {values.Subject}، "
                + $"رمز المهمة {values.FunctionCode}، الهاتف {values.Phone}، البريد {values.Email}.",
            ConfirmText: "تأكيد التصحيح", RequireInput: true, InputPlaceholder: "سبب التصحيح مطلوب"), ct).ConfigureAwait(true);
        if (!answer.Confirmed || ct.IsCancellationRequested)
        {
            Cancel();
            return;
        }

        if (string.IsNullOrWhiteSpace(answer.Input))
        {
            StatusMessage = "سبب التصحيح مطلوب";
            _messages.Toast(StatusMessage, MessageSeverity.Error);
            return;
        }

        if (_editingId != id || SchoolYear != year || await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true) != year)
        {
            throw new InvalidOperationException("The teacher correction destination changed.");
        }

        using IDisposable busy = BeginBusy();
        using ConfirmedCorrection confirmed = pending.Confirm(answer.Input);
        TeacherFailure? failure = await confirmed.ExecuteAsync(
            token => _teachers.CorrectHistoricalTeacherAsync(request with { Reason = answer.Input.Trim() }, token), ct)
            .ConfigureAwait(true);
        if (failure is not null)
        {
            StatusMessage = failure.Message;
            _messages.Toast(failure.Message, MessageSeverity.Error);
            return;
        }

        await BeginEditAsync(id, ct).ConfigureAwait(true);
        StatusMessage = "تم تصحيح سجل الأستاذ";
        _messages.Toast(StatusMessage, MessageSeverity.Success);
        Saved?.Invoke(this, new TeacherSavedEventArgs(id, false));
    }

    private void RaiseCorrectionState()
    {
        OnPropertyChanged(nameof(IsCorrectionMode));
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
        OnPropertyChanged(nameof(SchoolYear));
        OnPropertyChanged(nameof(FullName));
        OnPropertyChanged(nameof(Ppr));
        OnPropertyChanged(nameof(Subject));
        OnPropertyChanged(nameof(FunctionCode));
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
}
