// M6 staff view model: daily attendance, teacher absences, compensation,
// performance + M10 small domains (inspectors, events, tags, notifications).

using System.Windows.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Staff;

public sealed class StaffViewModel : PageViewModel, IPageActivation
{
    private readonly StaffRecordsService _records;
    private readonly SmallDomainService _small;
    private readonly ISmallDomainRepository _smallRepo;
    private readonly IStaffRecordsRepository _attendance;
    private readonly ISchoolYearProvider? _schoolYears;
    private string? _statusMessage;

    public StaffViewModel(
        StaffRecordsService records, SmallDomainService small,
        ISmallDomainRepository smallRepo, IStaffRecordsRepository attendance,
        ICommandErrorSink errors, ISchoolYearProvider? schoolYears = null)
        : base(errors)
    {
        _records = records;
        _small = small;
        _smallRepo = smallRepo;
        _attendance = attendance;
        _schoolYears = schoolYears;
        RefreshAttendanceCommand = GuardedCommand(ct => RefreshAttendanceAsync(_attendance, ct));
        RefreshNotificationsCommand =
            GuardedCommand<bool>((unreadOnly, ct) => RefreshNotificationsAsync(unreadOnly, ct));
    }

    public ICommand RefreshAttendanceCommand { get; }

    public ICommand RefreshNotificationsCommand { get; }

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

    public bool IsEmptyAttendance => Attendance.Count == 0;

    public bool IsEmptyNotifications => Notifications.Count == 0;

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public async Task RefreshAttendanceAsync(IStaffRecordsRepository repo, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            var (year, date) = (SchoolYear, Date);
            var rows = await Task.Run(() => repo.ListAttendance(year, date, ct), ct).ConfigureAwait(true);
            Attendance = rows.ToList();
            OnPropertyChanged(nameof(Attendance));
            OnPropertyChanged(nameof(IsEmptyAttendance));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // A failed refresh surfaces on the page instead of leaving it empty (H2/H17).
            UserError error = DescribeError(ex);
            if (error.Kind != ErrorKind.Cancelled)
            {
                StatusMessage = error.Message;
            }
        }
    }

    public async Task<bool> MarkAttendanceAsync(StaffAttendanceDay day, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        string? error = await Task.Run(() => _records.UpsertAttendance(day, ct), ct).ConfigureAwait(true);
        StatusMessage = error ?? "تم تسجيل الحضور";
        return error is null;
    }

    public async Task<bool> AddAbsenceAsync(TeacherAbsence absence, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        string? error = await Task.Run(() => _records.AddAbsence(absence, ct), ct).ConfigureAwait(true);
        StatusMessage = error ?? "تم تسجيل الغياب";
        return error is null;
    }

    public async Task<bool> AddCompensationAsync(CompensationEntry entry, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        string? error = await Task.Run(() => _records.AddCompensation(entry, ct), ct).ConfigureAwait(true);
        StatusMessage = error ?? "تم تسجيل التعويض";
        return error is null;
    }

    public async Task RefreshNotificationsAsync(bool unreadOnly, CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        var rows = await Task.Run(() => _smallRepo.ListNotifications(unreadOnly, ct), ct)
            .ConfigureAwait(true);
        Notifications = rows.ToList();
        OnPropertyChanged(nameof(Notifications));
        OnPropertyChanged(nameof(IsEmptyNotifications));
    }

    public async Task NotifyAsync(string title, string? body, string? mention, long? actorUserId,
        CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        await Task.Run(() => _small.Notify(title, body, mention, actorUserId, ct), ct)
            .ConfigureAwait(true);
        StatusMessage = "تم إرسال الإشعار";
    }
}
