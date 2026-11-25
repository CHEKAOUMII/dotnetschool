using CommunityToolkit.Mvvm.ComponentModel;
using Pencil2.Application.Timetable;

namespace Pencil2.App.Timetable;

/// <summary>
/// ViewModel representing a single time slot cell in the weekly timetable grid.
/// Supports multi-period spans, selection state, move source/target state, and conflict display.
/// </summary>
public sealed class TimetableGridCellViewModel : ObservableObject
{
    private TimetableActivity? _lesson;
    private bool _isSelected;
    private bool _isMoveSource;
    private bool _isMoveTarget;
    private bool _isMoveBlocked;
    private bool? _canAcceptMove;
    private string? _conflictWarningText;
    private string? _noticeText;
    private bool _hasConflict;
    private bool _hasNotice;

    public string Day { get; }
    public DayPeriod Period { get; }
    public string SlotKey { get; }
    public string TimeLabel { get; }
    public string CellKey => $"{Day}|{Period}|{SlotKey}";

    public TimetableGridCellViewModel(string day, DayPeriod period, string slotKey)
    {
        Day = day ?? string.Empty;
        Period = period;
        SlotKey = slotKey ?? string.Empty;
        TimeLabel = TimetableSlots.SlotLabel(SlotKey, Period);
    }

    public TimetableActivity? Lesson
    {
        get => _lesson;
        private set
        {
            if (SetProperty(ref _lesson, value))
            {
                OnPropertyChanged(nameof(IsOccupied));
                OnPropertyChanged(nameof(IsMultiPeriod));
                OnPropertyChanged(nameof(SpanIndex));
                OnPropertyChanged(nameof(SpanDuration));
                OnPropertyChanged(nameof(IsFirstSlotOfSpan));
                OnPropertyChanged(nameof(SubjectText));
                OnPropertyChanged(nameof(StudentsText));
                OnPropertyChanged(nameof(RoomText));
                OnPropertyChanged(nameof(DurationText));
                OnPropertyChanged(nameof(DisplayText));
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public bool IsOccupied => _lesson is not null;
    public IReadOnlyList<TimetableActivity> Lessons { get; private set; } = [];
    public string FullText => string.Join("\n", Lessons.Select(a => $"{a.Subject.SubjectName} — {a.StudentsLabel} — {a.Room.OriginalLabel}"));
    public bool IsMultiPeriod => (_lesson?.Span.Duration ?? 1) > 1;
    public int SpanDuration => _lesson?.Span.Duration ?? 1;

    public int SpanIndex
    {
        get
        {
            if (_lesson?.Span is null)
            {
                return 0;
            }

            int slotIdx = 1;
            if (SlotKey.Length >= 2 && char.IsAsciiDigit(SlotKey[1]))
            {
                slotIdx = SlotKey[1] - '0';
            }

            return Math.Max(0, slotIdx - _lesson.Span.StartPeriodIndex);
        }
    }

    public bool IsFirstSlotOfSpan => SpanIndex == 0;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool IsMoveSource
    {
        get => _isMoveSource;
        set => SetProperty(ref _isMoveSource, value);
    }

    public bool IsMoveTarget
    {
        get => _isMoveTarget;
        set => SetProperty(ref _isMoveTarget, value);
    }

    public bool IsMoveBlocked
    {
        get => _isMoveBlocked;
        set => SetProperty(ref _isMoveBlocked, value);
    }

    public bool? CanAcceptMove
    {
        get => _canAcceptMove;
        set
        {
            if (SetProperty(ref _canAcceptMove, value))
            {
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public bool HasConflict
    {
        get => _hasConflict;
        set => SetProperty(ref _hasConflict, value);
    }

    public bool HasNotice
    {
        get => _hasNotice;
        set => SetProperty(ref _hasNotice, value);
    }

    public string? ConflictWarningText
    {
        get => _conflictWarningText;
        set
        {
            if (SetProperty(ref _conflictWarningText, value))
            {
                HasConflict = !string.IsNullOrWhiteSpace(value);
                OnPropertyChanged(nameof(AccessibleName));
            }
        }
    }

    public string? NoticeText
    {
        get => _noticeText;
        set
        {
            if (SetProperty(ref _noticeText, value))
            {
                HasNotice = !string.IsNullOrWhiteSpace(value);
            }
        }
    }

    public string SubjectText => _lesson?.Subject.SubjectName ?? string.Empty;
    public string StudentsText => _lesson?.StudentsLabel ?? string.Empty;
    public string RoomText => _lesson?.Room.OriginalLabel ?? string.Empty;
    public string DurationText => _lesson is not null && _lesson.Span.Duration > 1 ? $"{_lesson.Span.Duration} س" : string.Empty;

    public string DisplayText
    {
        get
        {
            if (_lesson is null)
            {
                return string.Empty;
            }

            if (Lessons.Count > 1)
            {
                return $"{Lessons.Count} حصص متزامنة — القائمة للتعديل";
            }

            if (!string.IsNullOrWhiteSpace(RoomText))
            {
                return $"{SubjectText} - {StudentsText} ({RoomText})";
            }

            return $"{SubjectText} - {StudentsText}";
        }
    }

    public string AccessibleName
    {
        get
        {
            string baseInfo = $"{Day} {TimeLabel}";
            if (_lesson is null)
            {
                string availability = CanAcceptMove is null ? string.Empty
                    : CanAcceptMove == true ? "، يمكن نقل الحصة إليها" : "، لا يمكن نقل الحصة إليها";
                return $"{baseInfo}: خانة فارغة{availability}";
            }
            string text = $"{baseInfo}: {SubjectText}، القسم {StudentsText}، القاعة {RoomText}";
            if (SpanDuration > 1)
            {
                text += $"، المدة {SpanDuration} ساعات";
            }
            if (HasConflict)
            {
                text += "، يوجد تعارض";
            }
            return text;
        }
    }

    public void SetLesson(TimetableActivity? lesson)
    {
        SetLessons(lesson is null ? [] : [lesson]);
    }

    public void SetLessons(IReadOnlyList<TimetableActivity> lessons)
    {
        Lessons = lessons;
        Lesson = lessons.Count > 0 ? lessons[0] : null;
        OnPropertyChanged(nameof(Lessons));
        OnPropertyChanged(nameof(FullText));
        OnPropertyChanged(nameof(DisplayText));
        OnPropertyChanged(nameof(AccessibleName));
    }

    public void ResetMoveState()
    {
        IsMoveSource = false;
        IsMoveTarget = false;
        IsMoveBlocked = false;
        CanAcceptMove = null;
    }

    public override string ToString() =>
        $"{CellKey}: {(IsOccupied ? $"{SubjectText} ({StudentsText})" : "Empty")}";
}
