// M6 teachers view model: list/add/edit/delete + affiliations + review queue.
// Commands mirror the teachers-list.js actions (scoped list, add/update with
// validation, delete with confirm, cycle-affiliation add/remove, review filter).

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Pencil2.App.Services;
using Pencil2.App.Shell;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers;

public sealed class TeachersViewModel : INotifyPropertyChanged
{
    private readonly TeacherService _teachers;
    private readonly AffiliationService _affiliations;
    private readonly IMessageService? _messages;
    private bool _isBusy;
    private string? _statusMessage;
    private bool _showReviewQueueOnly;
    private TeacherListItem? _selectedTeacher;
    private string _affiliationCycleCode = string.Empty;
    private string? _affiliationNote;

    public TeachersViewModel(TeacherService teachers, AffiliationService affiliations, IMessageService? messages = null)
    {
        _teachers = teachers;
        _affiliations = affiliations;
        _messages = messages;
        RefreshCommand = new RelayCommand(_ => _ = RefreshAsync(), _ => !IsBusy);
        DeleteSelectedCommand = new RelayCommand(_ => _ = DeleteSelectedAsync(), _ => !IsBusy && SelectedTeacher is not null);
        AddAffiliationCommand = new RelayCommand(_ => _ = AddSelectedAffiliationAsync(), _ => !IsBusy && SelectedTeacher is not null && !string.IsNullOrWhiteSpace(AffiliationCycleCode));
        RemoveAffiliationCommand = new RelayCommand(_ => _ = RemoveSelectedAffiliationAsync(), _ => !IsBusy && SelectedTeacher is not null && !string.IsNullOrWhiteSpace(AffiliationCycleCode));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string SchoolYear { get; set; } = string.Empty;

    public List<TeacherListItem> Items { get; private set; } = [];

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

    public bool ShowReviewQueueOnly
    {
        get => _showReviewQueueOnly;
        set
        {
            if (SetProperty(ref _showReviewQueueOnly, value))
            {
                _ = RefreshAsync();
            }
        }
    }

    public TeacherListItem? SelectedTeacher
    {
        get => _selectedTeacher;
        set => SetProperty(ref _selectedTeacher, value);
    }

    public string AffiliationCycleCode
    {
        get => _affiliationCycleCode;
        set => SetProperty(ref _affiliationCycleCode, value);
    }

    public string? AffiliationNote
    {
        get => _affiliationNote;
        set => SetProperty(ref _affiliationNote, value);
    }

    public ICommand RefreshCommand { get; }

    public ICommand DeleteSelectedCommand { get; }

    public ICommand AddAffiliationCommand { get; }

    public ICommand RemoveAffiliationCommand { get; }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        StatusMessage = null;
        try
        {
            string year = SchoolYear;
            bool reviewOnly = _showReviewQueueOnly;
            var items = await Task.Run(() => reviewOnly
                ? _teachers.ReviewQueue(year, ct)
                : _teachers.List(year, ct), ct).ConfigureAwait(false);
            Items = items.ToList();
            OnPropertyChanged(nameof(Items));
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> AddAsync(TeacherUpsert upsert, CancellationToken ct = default) =>
        await MutateAsync(token => _teachers.Add(upsert with { SchoolYear = SchoolYear }, token), ct)
            .ConfigureAwait(false);

    public async Task<bool> UpdateAsync(int id, TeacherUpsert upsert, CancellationToken ct = default) =>
        await MutateAsync(token => _teachers.Update(id, upsert with { SchoolYear = SchoolYear }, token), ct)
            .ConfigureAwait(false);

    public async Task<bool> DeleteAsync(int id, CancellationToken ct = default) =>
        await MutateAsync(token => _teachers.Delete(id, token), ct).ConfigureAwait(false);

    /// <summary>
    /// Deletes the grid selection after a danger Confirm (Electron shows a
    /// confirm before delete). Without a message service the confirm is skipped.
    /// </summary>
    public async Task<bool> DeleteSelectedAsync(CancellationToken ct = default)
    {
        if (SelectedTeacher is null)
        {
            return false;
        }

        if (_messages is not null)
        {
            ConfirmResult answer = await _messages.ConfirmAsync(new ConfirmRequest(
                "حذف الأستاذ",
                $"هل تريد حذف «{SelectedTeacher.FullName}»؟",
                ConfirmType.Danger), ct).ConfigureAwait(false);
            if (!answer.Confirmed)
            {
                return false;
            }
        }

        return await DeleteAsync(SelectedTeacher.Id, ct).ConfigureAwait(false);
    }

    public async Task<bool> AddSelectedAffiliationAsync(CancellationToken ct = default)
    {
        if (SelectedTeacher is null)
        {
            return false;
        }

        return await AddAffiliationAsync(SelectedTeacher.Id, AffiliationCycleCode.Trim(), AffiliationNote, ct)
            .ConfigureAwait(false);
    }

    public async Task<bool> RemoveSelectedAffiliationAsync(CancellationToken ct = default)
    {
        if (SelectedTeacher is null)
        {
            return false;
        }

        return await RemoveAffiliationAsync(SelectedTeacher.Id, AffiliationCycleCode.Trim(), ct)
            .ConfigureAwait(false);
    }

    public async Task<bool> AddAffiliationAsync(int teacherId, string cycleCode, string? note,
        CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            string year = SchoolYear;
            var failure = await Task.Run(
                () => _affiliations.AddManual(teacherId, year, cycleCode, note, ct), ct).ConfigureAwait(false);
            StatusMessage = failure?.Message ?? "تمت إضافة الانتماء";
            return failure is null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> RemoveAffiliationAsync(int teacherId, string cycleCode,
        CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            string year = SchoolYear;
            var failure = await Task.Run(
                () => _affiliations.RemoveManual(teacherId, year, cycleCode, ct), ct).ConfigureAwait(false);
            StatusMessage = failure?.Message ?? "تم حذف الانتماء";
            return failure is null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<bool> MutateAsync(Func<CancellationToken, TeacherFailure?> action,
        CancellationToken ct)
    {
        IsBusy = true;
        try
        {
            var failure = await Task.Run(() => action(ct), ct).ConfigureAwait(false);
            StatusMessage = failure?.Message ?? "تم الحفظ";
            if (failure is null)
            {
                await RefreshAsync(ct).ConfigureAwait(false);
            }

            return failure is null;
        }
        finally
        {
            IsBusy = false;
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
