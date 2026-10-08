// M6 teachers view model: list/add/edit/delete + affiliations + review queue.

using System.ComponentModel;
using System.Runtime.CompilerServices;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers;

public sealed class TeachersViewModel : INotifyPropertyChanged
{
    private readonly TeacherService _teachers;
    private readonly AffiliationService _affiliations;
    private bool _isBusy;
    private string? _statusMessage;
    private bool _showReviewQueueOnly;

    public TeachersViewModel(TeacherService teachers, AffiliationService affiliations)
    {
        _teachers = teachers;
        _affiliations = affiliations;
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
