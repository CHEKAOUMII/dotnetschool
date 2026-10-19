// Slice 2 (staff detail/create/edit): teacher create/edit form view-model.
// Legacy contract (teachers-list.js): add/edit form with required name,
// optional subject/phone/email, hidden id, cancel restoring prior values.
// Validation errors surface inline per field and via IMessageService.

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.Application.Teachers;

namespace Pencil2.App.Teachers;

public sealed class TeacherSavedEventArgs(int? teacherId, bool isNew) : EventArgs
{
    public int? TeacherId { get; } = teacherId;
    public bool IsNew { get; } = isNew;
}

public sealed class TeacherEditorViewModel : INotifyPropertyChanged
{
    private readonly TeacherService _teachers;
    private readonly ITeacherRepository _repository;
    private readonly IMessageService? _messages;
    private int? _editingId;
    private string _snapshotName = string.Empty;
    private TeacherFormFields _snapshot = new(string.Empty, null, null, null, null, null);
    private bool _isBusy;
    private bool _isDirty;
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
        IMessageService? messages = null)
    {
        _teachers = teachers;
        _repository = repository;
        _messages = messages;
        SaveCommand = new RelayCommand(_ => _ = SaveAsync(), _ => !IsBusy);
        CancelCommand = new RelayCommand(_ => Cancel(), _ => !IsBusy && IsDirty);
        NewCommand = new RelayCommand(_ => BeginNew(SchoolYear), _ => !IsBusy);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after a successful save. TeacherId is null for creates
    /// (the service Add does not return the new id).</summary>
    public event EventHandler<TeacherSavedEventArgs>? Saved;

    public ICommand SaveCommand { get; }

    public ICommand CancelCommand { get; }

    public ICommand NewCommand { get; }

    public bool IsNew => _editingId is null;

    public string Title => IsNew ? "إضافة أستاذ" : $"تعديل: {_snapshotName}";

    public string SchoolYear
    {
        get => _schoolYear;
        set => SetTracked(ref _schoolYear, value ?? string.Empty);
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

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public bool IsDirty
    {
        get => _isDirty;
        private set => SetProperty(ref _isDirty, value);
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>Prepares a blank create form for the given school year.</summary>
    public void BeginNew(string schoolYear)
    {
        _editingId = null;
        _snapshotName = string.Empty;
        _snapshot = new TeacherFormFields(string.Empty, null, null, null, null, null);
        _schoolYear = schoolYear ?? string.Empty;
        _fullName = string.Empty;
        _ppr = _subject = _functionCode = _phone = _email = null;
        ClearErrors();
        StatusMessage = null;
        IsDirty = false;
        RaiseAll();
    }

    /// <summary>Loads an existing teacher into the edit form.</summary>
    public async Task<bool> BeginEditAsync(int teacherId, CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            var teacher = await Task.Run(() => _repository.Find(teacherId, ct), ct)
                .ConfigureAwait(false);
            if (teacher is null || teacher.DeletedAt is not null)
            {
                StatusMessage = "الأستاذ غير موجود";
                return false;
            }

            _editingId = teacher.Id;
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
            IsDirty = false;
            RaiseAll();
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Validates and saves (Add when new, Update otherwise).</summary>
    public async Task<bool> SaveAsync(CancellationToken ct = default)
    {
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

        IsBusy = true;
        try
        {
            bool isNew = IsNew;
            int? id = _editingId;
            var upsert = TeacherFormValidation.ToUpsert(fields, SchoolYear);
            var failure = await Task.Run(() => isNew
                ? _teachers.Add(upsert, ct)
                : _teachers.Update(id!.Value, upsert, ct), ct).ConfigureAwait(false);
            if (failure is not null)
            {
                StatusMessage = failure.Message;
                _messages?.Toast(failure.Message, MessageSeverity.Error);
                return false;
            }

            _snapshot = fields;
            _snapshotName = upsert.FullName;
            IsDirty = false;
            StatusMessage = "تم الحفظ";
            _messages?.Toast("تم الحفظ", MessageSeverity.Success);
            OnPropertyChanged(nameof(Title));
            Saved?.Invoke(this, new TeacherSavedEventArgs(id, isNew));
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Restores the last loaded/saved values (legacy cancel behavior).</summary>
    public void Cancel()
    {
        _fullName = _snapshot.FullName;
        _ppr = _snapshot.Ppr;
        _subject = _snapshot.Subject;
        _functionCode = _snapshot.FunctionCode;
        _phone = _snapshot.Phone;
        _email = _snapshot.Email;
        ClearErrors();
        StatusMessage = null;
        IsDirty = false;
        RaiseAll();
    }

    private TeacherFormFields CurrentFields() =>
        new(FullName, Ppr, Subject, FunctionCode, Phone, Email);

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
    }

    private void SetTracked<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name))
        {
            IsDirty = true;
        }
    }

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
