// M6 staff view model: daily attendance, teacher absences, compensation,
// performance + M10 small domains (inspectors, events, tags, notifications).

using System.ComponentModel;
using System.Runtime.CompilerServices;
using Pencil2.App.Navigation;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Staff;

public sealed class StaffViewModel : INotifyPropertyChanged, IPageActivation
{
    private readonly StaffRecordsService _records;
    private readonly SmallDomainService _small;
    private readonly ISmallDomainRepository _smallRepo;
    private readonly IStaffRecordsRepository _attendance;
    private readonly ISchoolYearProvider? _schoolYears;
    private bool _isBusy;
    private string? _statusMessage;

    public StaffViewModel(StaffRecordsService records, SmallDomainService small,
        ISmallDomainRepository smallRepo, IStaffRecordsRepository attendance,
        ISchoolYearProvider? schoolYears = null)
    {
        _records = records;
        _small = small;
        _smallRepo = smallRepo;
        _attendance = attendance;
        _schoolYears = schoolYears;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string SchoolYear { get; set; } = string.Empty;
    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.Today);

    /// <summary>H2: the page was permanently empty; it now seeds the active year and loads attendance.</summary>
    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears is not null && string.IsNullOrWhiteSpace(SchoolYear))
        {
            string? year = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(year))
            {
                SchoolYear = year;
            }
        }

        if (string.IsNullOrWhiteSpace(SchoolYear))
        {
            StatusMessage = "السنة الدراسية غير محددة";
            return;
        }

        await RefreshAttendanceAsync(_attendance, ct).ConfigureAwait(true);
    }

    public List<StaffAttendanceDay> Attendance { get; private set; } = [];
    public List<Notification> Notifications { get; private set; } = [];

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

    public async Task RefreshAttendanceAsync(IStaffRecordsRepository repo, CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            var (year, date) = (SchoolYear, Date);
            var rows = await Task.Run(() => repo.ListAttendance(year, date, ct), ct).ConfigureAwait(false);
            Attendance = rows.ToList();
            OnPropertyChanged(nameof(Attendance));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Called from fire-and-forget commands; surface the failure on the page
            // instead of leaving an unobserved task (H2/H17).
            StatusMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> MarkAttendanceAsync(StaffAttendanceDay day, CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            string? error = await Task.Run(() => _records.UpsertAttendance(day, ct), ct).ConfigureAwait(false);
            StatusMessage = error ?? "تم تسجيل الحضور";
            return error is null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> AddAbsenceAsync(TeacherAbsence absence, CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            string? error = await Task.Run(() => _records.AddAbsence(absence, ct), ct).ConfigureAwait(false);
            StatusMessage = error ?? "تم تسجيل الغياب";
            return error is null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task<bool> AddCompensationAsync(CompensationEntry entry, CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            string? error = await Task.Run(() => _records.AddCompensation(entry, ct), ct).ConfigureAwait(false);
            StatusMessage = error ?? "تم تسجيل التعويض";
            return error is null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RefreshNotificationsAsync(bool unreadOnly, CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            var rows = await Task.Run(() => _smallRepo.ListNotifications(unreadOnly, ct), ct)
                .ConfigureAwait(false);
            Notifications = rows.ToList();
            OnPropertyChanged(nameof(Notifications));
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task NotifyAsync(string title, string? body, string? mention, int? actorUserId,
        CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            await Task.Run(() => _small.Notify(title, body, mention, actorUserId, ct), ct)
                .ConfigureAwait(false);
            StatusMessage = "تم إرسال الإشعار";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        OnPropertyChanged(name);
    }

    private void OnPropertyChanged(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
