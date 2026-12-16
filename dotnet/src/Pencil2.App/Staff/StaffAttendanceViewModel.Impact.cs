using Pencil2.App.Common.Errors;
using Pencil2.Application.Staff;
using Pencil2.Domain.Staff;

namespace Pencil2.App.Staff;

public sealed partial class StaffAttendanceViewModel
{
    private int? _impactSchedulableDaysCount;
    private IReadOnlyList<AbsenceImpactRow> _impactRows = [];
    private string _impactSummary = string.Empty;
    private string _impactSections = string.Empty;
    private string _impactNotice = string.Empty;
    private bool _isImpactLoading;

    public string ImpactCalendarNotice => _localizer.GetString("StaffAttendance.ImpactCalendarNotice");

    /// <summary>Lost sessions of the selected teacher over the form's range/period.</summary>
    public IReadOnlyList<AbsenceImpactRow> ImpactRows
    {
        get => _impactRows;
        private set
        {
            if (SetProperty(ref _impactRows, value))
            {
                OnPropertyChanged(nameof(HasImpactRows));
            }
        }
    }

    public bool HasImpactRows => ImpactRows.Count > 0;

    /// <summary>«N حصة ضائعة في M قسم خلال D يوم — يجب تعويضها».</summary>
    public string ImpactSummary
    {
        get => _impactSummary;
        private set => SetProperty(ref _impactSummary, value);
    }

    /// <summary>Affected (assigned) sections, comma-joined.</summary>
    public string ImpactSections
    {
        get => _impactSections;
        private set => SetProperty(ref _impactSections, value);
    }

    /// <summary>Why no impact can be shown (no timetable, teacher not scheduled, no lessons in range).</summary>
    public string ImpactNotice
    {
        get => _impactNotice;
        private set
        {
            if (SetProperty(ref _impactNotice, value))
            {
                OnPropertyChanged(nameof(HasImpactNotice));
            }
        }
    }

    public bool HasImpactNotice => !string.IsNullOrEmpty(ImpactNotice);

    public bool IsImpactLoading
    {
        get => _isImpactLoading;
        private set => SetProperty(ref _isImpactLoading, value);
    }

    /// <summary>The panel shows for absences once a teacher is selected.</summary>
    public bool ShowImpactPanel => IsAbsence && SelectedTeacher is not null;

    private void TriggerImpactReload()
    {
        if (IsServerReadOnly)
        {
            _impactDebouncer.Cancel();
            _impactRequestId++;
            ClearImpactData();
            return;
        }

        if (!_isActivated || string.IsNullOrWhiteSpace(SchoolYear))
        {
            return;
        }

        if (IsLate || SelectedTeacher is null)
        {
            _impactDebouncer.Cancel();
            _impactRequestId++;
            ClearImpactData();
            return;
        }

        if (!TryParseDate(FromDate, out DateOnly from))
        {
            _impactDebouncer.Cancel();
            _impactRequestId++;
            ClearImpactData();
            return;
        }

        DateOnly to = from;
        if (!string.IsNullOrWhiteSpace(ToDate) && (!TryParseDate(ToDate, out to) || to < from))
        {
            _impactDebouncer.Cancel();
            _impactRequestId++;
            ClearImpactData();
            return;
        }

        int requestId = ++_impactRequestId;
        int? teacherId = SelectedTeacher.Id;
        string teacherName = SelectedTeacher.Name;
        AbsencePeriod period = SelectedPeriod;

        ClearImpactData();
        IsImpactLoading = true;

        _impactDebouncer.Debounce(async ct =>
        {
            try
            {
                StaffAbsenceImpact impact = await _service.PreviewAbsenceImpactAsync(
                    teacherId, teacherName, from, to, period, ct).ConfigureAwait(true);

                if (requestId != _impactRequestId || ct.IsCancellationRequested)
                {
                    return;
                }

                ApplyImpact(impact, from, to);
            }
            catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation))
            {
            }
            catch (Exception ex)
            {
                if (requestId == _impactRequestId)
                {
                    UserError error = DescribeError(ex);
                    if (error.Kind == ErrorKind.Cancelled)
                    {
                        return;
                    }

                    ClearImpactData();
                    ImpactNotice = error.Kind is ErrorKind.Expected or ErrorKind.Known
                        ? error.Message
                        : _localizer.GetString("StaffAttendance.ImpactError") + error.ReferenceSuffix;
                }
            }
            finally
            {
                if (requestId == _impactRequestId)
                {
                    IsImpactLoading = false;
                }
            }
        });
    }

    private void ApplyImpact(StaffAbsenceImpact impact, DateOnly from, DateOnly to)
    {
        if (!impact.HasTimetableData)
        {
            _impactSchedulableDaysCount = null;
            ImpactRows = [];
            ImpactSections = string.Empty;
            ImpactSummary = string.Empty;
            ImpactNotice = _localizer.GetString("StaffAttendance.ImpactNoTimetable");
        }
        else if (!impact.TeacherInTimetable)
        {
            _impactSchedulableDaysCount = null;
            ImpactRows = [];
            ImpactSections = string.Empty;
            ImpactSummary = string.Empty;
            ImpactNotice = _localizer.GetString("StaffAttendance.ImpactTeacherMismatch");
        }
        else if (impact.Sessions.Count == 0)
        {
            _impactSchedulableDaysCount = 0;
            ImpactRows = [];
            ImpactSections = string.Empty;
            ImpactSummary = string.Empty;
            bool isSunday = from == to && from.DayOfWeek == DayOfWeek.Sunday;
            ImpactNotice = _localizer.GetString(
                isSunday
                    ? "StaffAttendance.ImpactNoLessonsSunday"
                    : "StaffAttendance.ImpactNoLessons");
        }
        else
        {
            _impactSchedulableDaysCount = impact.AffectedDates.Count;
            ImpactNotice = string.Empty;
            ImpactSections = string.Join("، ", impact.Sections);
            ImpactSummary = _localizer.GetString(
                "StaffAttendance.ImpactSummary", impact.Sessions.Count, impact.Sections.Count, impact.AffectedDates.Count);
            ImpactRows =
            [
                .. impact.Sessions.Select(s => new AbsenceImpactRow(
                    FormatDate(s.Date),
                    s.DayName,
                    s.Time,
                    s.Section,
                    s.Subject)),
            ];
        }

        OnPropertyChanged(nameof(DaysCountText));
    }

    private void ClearImpactData()
    {
        _impactSchedulableDaysCount = null;
        ImpactRows = [];
        ImpactSummary = string.Empty;
        ImpactSections = string.Empty;
        ImpactNotice = string.Empty;
        IsImpactLoading = false;
        OnPropertyChanged(nameof(DaysCountText));
    }
}
