// Slice 2 (staff detail/create/edit): teacher detail-drawer view-model.
// Legacy contract (teachers-list.js detail panel): identity + contact +
// professional sections, cycle affiliations (manual add / manual-only remove,
// ministry rows immutable), scope badges, review flag, delete with confirm.
// Extended administrative/personal columns (cadre, grade, CIN, ...) arrive with
// the Phase 1a Teacher extension; this VM binds the current entity shape.

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers;

/// <summary>One affiliation row as shown in the detail drawer.</summary>
public sealed record TeacherAffiliationRow(
    string CycleCode,
    AffiliationSource Source,
    bool IsActive,
    string? Note,
    bool CanRemove);

public sealed class TeacherDetailViewModel : INotifyPropertyChanged
{
    private readonly TeacherService _teachers;
    private readonly ITeacherRepository _repository;
    private readonly IAffiliationRepository _affiliations;
    private readonly AffiliationService _affiliationService;
    private readonly IMessageService? _messages;
    private bool _isBusy;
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

    public TeacherDetailViewModel(
        TeacherService teachers,
        ITeacherRepository repository,
        IAffiliationRepository affiliations,
        AffiliationService affiliationService,
        IMessageService? messages = null)
    {
        _teachers = teachers;
        _repository = repository;
        _affiliations = affiliations;
        _affiliationService = affiliationService;
        _messages = messages;
        CloseCommand = new RelayCommand(_ => Close());
        DeleteCommand = new RelayCommand(_ => _ = DeleteTeacherAsync(), _ => !IsBusy && HasTeacher);
        AddAffiliationCommand = new RelayCommand(
            _ => _ = AddAffiliationAsync(),
            _ => !IsBusy && HasTeacher && !string.IsNullOrWhiteSpace(AffiliationCycleCode));
        RemoveAffiliationCommand = new RelayCommand(
            parameter => _ = RemoveAffiliationAsync(parameter as string ?? string.Empty),
            parameter => !IsBusy && HasTeacher && !string.IsNullOrWhiteSpace(parameter as string));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after a successful delete so the host list can refresh.</summary>
    public event EventHandler<int>? Deleted;

    /// <summary>Raised when the user asks to edit; the host opens the editor.</summary>
    public event EventHandler<int>? EditRequested;

    public ICommand CloseCommand { get; }

    public ICommand DeleteCommand { get; }

    public ICommand AddAffiliationCommand { get; }

    public ICommand RemoveAffiliationCommand { get; }

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public bool HasTeacher
    {
        get => _hasTeacher;
        private set => SetProperty(ref _hasTeacher, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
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
        IsBusy = true;
        StatusMessage = null;
        try
        {
            var teacher = await Task.Run(() => _repository.Find(teacherId, ct), ct)
                .ConfigureAwait(false);
            if (teacher is null || teacher.DeletedAt is not null)
            {
                HasTeacher = false;
                IsOpen = false;
                StatusMessage = "الأستاذ غير موجود";
                return false;
            }

            var rows = await Task.Run(
                () => _affiliations.ListForTeacher(teacher.Id, teacher.SchoolYear, ct), ct)
                .ConfigureAwait(false);

            var scope = MinistryFunctionClassifier.Classify(teacher.FunctionCode);
            TeacherId = teacher.Id;
            SchoolYear = teacher.SchoolYear;
            FullName = teacher.FullName;
            Ppr = teacher.Ppr;
            Subject = teacher.Subject;
            FunctionCode = teacher.FunctionCode;
            Phone = teacher.Phone;
            Email = teacher.Email;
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
            HasTeacher = true;
            IsOpen = true;
            return true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Close() => IsOpen = false;

    public void RequestEdit()
    {
        if (HasTeacher)
        {
            EditRequested?.Invoke(this, TeacherId);
        }
    }

    /// <summary>Deletes the loaded teacher after a danger confirm.</summary>
    public async Task<bool> DeleteTeacherAsync(CancellationToken ct = default)
    {
        if (!HasTeacher)
        {
            return false;
        }

        if (_messages is not null &&
            !await TeacherStaffDialogs.ConfirmDeleteTeacherAsync(_messages, FullName, ct)
                .ConfigureAwait(false))
        {
            return false;
        }

        IsBusy = true;
        try
        {
            int id = TeacherId;
            var failure = await Task.Run(() => _teachers.Delete(id, ct), ct)
                .ConfigureAwait(false);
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
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Adds a manual affiliation for the loaded teacher.</summary>
    public async Task<bool> AddAffiliationAsync(CancellationToken ct = default)
    {
        if (!HasTeacher || string.IsNullOrWhiteSpace(AffiliationCycleCode))
        {
            return false;
        }

        IsBusy = true;
        try
        {
            var (id, year, cycle, note) = (TeacherId, SchoolYear, AffiliationCycleCode.Trim(), AffiliationNote);
            var failure = await Task.Run(
                () => _affiliationService.AddManual(id, year, cycle, note, ct), ct)
                .ConfigureAwait(false);
            StatusMessage = failure?.Message ?? "تمت إضافة الانتماء";
            if (failure is null)
            {
                AffiliationCycleCode = string.Empty;
                AffiliationNote = null;
                await RefreshAffiliationsAsync(ct).ConfigureAwait(false);
            }
            else
            {
                _messages?.Toast(failure.Message, MessageSeverity.Error);
            }

            return failure is null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Removes a manual affiliation after a warning confirm. Ministry rows are
    /// refused locally (the service refuses them too) with an explanatory notice.
    /// </summary>
    public async Task<bool> RemoveAffiliationAsync(string cycleCode, CancellationToken ct = default)
    {
        if (!HasTeacher || string.IsNullOrWhiteSpace(cycleCode))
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
                _messages, FullName, cycle, ct).ConfigureAwait(false))
        {
            return false;
        }

        IsBusy = true;
        try
        {
            var (id, year) = (TeacherId, SchoolYear);
            var failure = await Task.Run(
                () => _affiliationService.RemoveManual(id, year, cycle, ct), ct)
                .ConfigureAwait(false);
            StatusMessage = failure?.Message ?? "تم حذف الانتماء";
            if (failure is null)
            {
                await RefreshAffiliationsAsync(ct).ConfigureAwait(false);
            }
            else
            {
                _messages?.Toast(failure.Message, MessageSeverity.Error);
            }

            return failure is null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RefreshAffiliationsAsync(CancellationToken ct)
    {
        var (id, year) = (TeacherId, SchoolYear);
        var rows = await Task.Run(() => _affiliations.ListForTeacher(id, year, ct), ct)
            .ConfigureAwait(false);
        AffiliationRows = rows
            .OrderBy(a => a.CycleCode, StringComparer.Ordinal)
            .Select(a => new TeacherAffiliationRow(
                a.CycleCode, a.Source, a.IsActive, a.Note,
                a.Source == AffiliationSource.Manual))
            .ToList();
        OnPropertyChanged(nameof(AffiliationRows));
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
