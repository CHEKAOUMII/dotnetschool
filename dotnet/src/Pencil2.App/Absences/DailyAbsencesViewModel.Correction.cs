using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Services;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Calendar;

namespace Pencil2.App.Absences;

public sealed class AbsenceCorrectionSlot : ObservableObject
{
    private bool _selected;
    public required string Key { get; init; }
    public bool Selected { get => _selected; set => SetProperty(ref _selected, value); }
}

public sealed class AbsenceCorrectionEditor : ObservableObject
{
    private bool _isFullDay;
    private bool _clearDay;
    private AbsenceType _absenceType;
    private string _reason = string.Empty;

    public required AbsenceCorrectionSnapshot Snapshot { get; init; }

    public bool IsFullDay
    {
        get => _isFullDay;
        set
        {
            if (SetProperty(ref _isFullDay, value))
            {
                if (value)
                {
                    ClearDay = false;
                }
                NotifyProposalChanged();
            }
        }
    }

    public bool ClearDay
    {
        get => _clearDay;
        set
        {
            if (SetProperty(ref _clearDay, value))
            {
                if (value)
                {
                    IsFullDay = false;
                    foreach (AbsenceCorrectionSlot slot in Slots)
                    {
                        slot.Selected = false;
                    }
                }
                NotifyProposalChanged();
            }
        }
    }

    public bool CanEditSlots => !IsFullDay && !ClearDay;
    public bool CanEditDetails => !ClearDay;

    public bool IsProposalValid =>
        ClearDay
        || IsFullDay
        || Slots.Any(slot => slot.Selected)
        || (Snapshot.Day is { Slots.Length: 0, Hours: > 0 });

    public AbsenceType AbsenceType
    {
        get => _absenceType;
        set
        {
            if (SetProperty(ref _absenceType, value))
            {
                NotifyProposalChanged();
            }
        }
    }

    public string Reason
    {
        get => _reason;
        set
        {
            if (SetProperty(ref _reason, value))
            {
                NotifyProposalChanged();
            }
        }
    }
    public ObservableCollection<AbsenceCorrectionSlot> Slots { get; } = [];
    public string OldDayText => Snapshot.Day is null ? "لا يوجد سجل محفوظ" : Describe(Snapshot.Day.IsFullDay,
        Snapshot.Day.Slots, Snapshot.Day.Hours, Snapshot.Day.AbsenceType, Snapshot.Day.Reason);
    public string NewDayText => ClearDay ? "مسح سجل اليوم" : Describe(IsFullDay,
        IsFullDay ? string.Empty : string.Join(",", Slots.Where(slot => slot.Selected).Select(slot => slot.Key)),
        IsFullDay ? 0 : Slots.Any(slot => slot.Selected) ? Slots.Count(slot => slot.Selected)
            : Snapshot.Day is { Slots.Length: 0 } legacy ? legacy.Hours : 0,
        AbsenceType, Reason);

    public AbsenceDayCorrectionProposal? Proposal
    {
        get
        {
            if (ClearDay)
            {
                return null;
            }
            string slots = IsFullDay ? string.Empty
                : string.Join(",", Slots.Where(slot => slot.Selected).Select(slot => slot.Key));
            double hours = IsFullDay ? 0 : Slots.Any(slot => slot.Selected)
                ? Slots.Count(slot => slot.Selected)
                : Snapshot.Day is { Slots.Length: 0 } oldDay ? oldDay.Hours : 0;
            return new AbsenceDayCorrectionProposal(IsFullDay, slots, hours, AbsenceType,
                string.IsNullOrWhiteSpace(Reason) ? null : Reason.Trim());
        }
    }

    public AbsenceCorrectionEditor()
    {
        Slots.CollectionChanged += (_, args) =>
        {
            if (args.NewItems is not null)
            {
                foreach (AbsenceCorrectionSlot slot in args.NewItems)
                {
                    slot.PropertyChanged += (_, eventArgs) =>
                    {
                        if (eventArgs.PropertyName == nameof(AbsenceCorrectionSlot.Selected))
                        {
                            NotifyProposalChanged();
                        }
                    };
                }
            }
        };
    }

    private void NotifyProposalChanged()
    {
        OnPropertyChanged(nameof(CanEditSlots));
        OnPropertyChanged(nameof(CanEditDetails));
        OnPropertyChanged(nameof(IsProposalValid));
        OnPropertyChanged(nameof(NewDayText));
        OnPropertyChanged(nameof(Proposal));
    }

    private static string Describe(bool fullDay, string slots, double hours, AbsenceType type, string? reason)
    {
        string duration = fullDay ? "يوم كامل" : slots.Length > 0 ? $"الحصص: {slots}" : $"ساعات سابقة: {hours}";
        string justification = type == AbsenceType.Justified ? "مبرر" : "غير مبرر";
        return $"{duration}؛ {justification}؛ التبرير: {reason ?? "—"}";
    }
}

public sealed partial class DailyAbsencesViewModel
{
    private readonly ICorrectionSession? _correctionSession;
    private readonly ICorrectionSessionEvents? _correctionSessionEvents;
    private readonly CorrectionExecution? _corrections;
    private DailyAbsenceStudentRow? _selectedCorrectionStudent;
    private AbsenceCorrectionEditor? _correctionEditor;
    private CorrectionContext? _correctionContext;
    private CancellationTokenSource? _correctionCts;
    private int _correctionGeneration;
    private bool _correctionDisposed;

    public DailyAbsenceStudentRow? SelectedCorrectionStudent
    {
        get => _selectedCorrectionStudent;
        set
        {
            if (SetProperty(ref _selectedCorrectionStudent, value))
            {
                InvalidateAbsenceCorrection();
                RaiseCorrectionState();
            }
        }
    }

    public AbsenceCorrectionEditor? CorrectionEditor
    {
        get => _correctionEditor;
        private set => SetProperty(ref _correctionEditor, value);
    }

    public IAsyncRelayCommand BeginAbsenceCorrectionCommand { get; private set; } = null!;
    public IAsyncRelayCommand ConfirmAbsenceCorrectionCommand { get; private set; } = null!;
    public IRelayCommand CancelAbsenceCorrectionCommand { get; private set; } = null!;

    public bool CanCorrectAbsence
    {
        get
        {
            if (_correctionDisposed || _correctionSession is null || _corrections is null || _messages is null
                || !IsReadOnly || string.IsNullOrWhiteSpace(SelectedSection)
                || SelectedCorrectionStudent is not { } student || !Students.Contains(student)
                || student.StudentId is not > 0)
            {
                return false;
            }
            try
            {
                ActorContext actor = _correctionSession.Current;
                return CorrectionEligibility.CanCorrectHistoricalYear(
                        actor,
                        AcademicWriteIntent.ForYear(Capability.AbsencesWrite, SchoolYear),
                        _timeProvider)
                    && SchoolYearCalendar.FromDate(Date) == SchoolYear?.Trim()
                    && actor.CycleCode == _cycleCode
                    && _correctionSession.CorrectionStamp.SelectedYear == SchoolYear?.Trim();
            }
            catch (Exception ex) when (ex is AuthorizationException or ArgumentException)
            {
                return false;
            }
        }
    }

    private sealed record CorrectionContext(DailyAbsenceStudentRow Student, string Year, string Cycle,
        string Section, DateOnly Date, long ActorId, HashSet<string> Roles,
        CorrectionSessionStamp Stamp, int Generation);

    private bool IsCorrectionCurrent(CorrectionContext captured)
    {
        if (!CanCorrectAbsence || !ReferenceEquals(SelectedCorrectionStudent, captured.Student)
            || SchoolYear != captured.Year || _cycleCode != captured.Cycle
            || SelectedSection != captured.Section || Date != captured.Date
            || _correctionGeneration != captured.Generation)
        {
            return false;
        }
        ActorContext actor = _correctionSession!.Current;
        return actor.UserId == captured.ActorId && captured.Roles.SetEquals(actor.Roles)
            && _correctionSession.CorrectionStamp == captured.Stamp;
    }

    private async Task BeginAbsenceCorrectionAsync(CancellationToken ct)
    {
        if (!CanCorrectAbsence)
        {
            return;
        }
        InvalidateAbsenceCorrection();
        ActorContext actor = _correctionSession!.Current;
        CorrectionContext captured = new(SelectedCorrectionStudent!, SchoolYear, _cycleCode,
            SelectedSection!, Date, actor.UserId, new HashSet<string>(actor.Roles, StringComparer.Ordinal),
            _correctionSession.CorrectionStamp, _correctionGeneration);
        _correctionCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken token = _correctionCts.Token;
        AbsenceCorrectionSnapshot? snapshot = await _service.GetHistoricalCorrectionSnapshotAsync(
            captured.Student.StudentId!.Value, captured.Year, captured.Date, token).ConfigureAwait(true);
        if (!IsCorrectionCurrent(captured) || token.IsCancellationRequested || snapshot is null
            || snapshot.SchoolYear != captured.Year || snapshot.CycleCode != captured.Cycle
            || snapshot.StudentId != captured.Student.StudentId || snapshot.Section != captured.Section
            || snapshot.AbsenceDate != captured.Date)
        {
            InvalidateAbsenceCorrection();
            StatusMessage = "تغيرت البيانات أو وجهة التصحيح؛ أعد تحميل القائمة.";
            return;
        }
        _correctionContext = captured;
        CorrectionEditor = CreateEditor(snapshot);
        RaiseCorrectionState();
    }

    private static AbsenceCorrectionEditor CreateEditor(AbsenceCorrectionSnapshot snapshot)
    {
        AbsenceCorrectionEditor editor = new()
        {
            Snapshot = snapshot,
            IsFullDay = snapshot.Day?.IsFullDay ?? false,
            AbsenceType = snapshot.Day?.AbsenceType ?? AbsenceType.Unjustified,
            Reason = snapshot.Day?.Reason ?? string.Empty,
        };
        HashSet<string> selected = AbsenceSlotMapping.ParseRecordedSlots(snapshot.Day?.Slots);
        foreach (string key in DailyAbsencesViewModel.SlotKeys)
        {
            editor.Slots.Add(new AbsenceCorrectionSlot { Key = key, Selected = selected.Contains(key) });
        }
        return editor;
    }

    private async Task ConfirmAbsenceCorrectionAsync(CancellationToken ct)
    {
        AbsenceCorrectionEditor? editor = CorrectionEditor;
        CorrectionContext? captured = _correctionContext;
        if (editor is null || captured is null || !IsCorrectionCurrent(captured)
            || SelectedCorrectionStudent is null)
        {
            InvalidateAbsenceCorrection();
            return;
        }
        if (!editor.IsProposalValid)
        {
            StatusMessage = "اختر حصة واحدة على الأقل، أو فعّل خيار يوم كامل أو مسح السجل الخاطئ.";
            return;
        }
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(
            ct, PageToken, _correctionCts?.Token ?? PageToken);
        CancellationToken token = linked.Token;
        AbsenceCorrectionRequest request = AbsenceCorrection.CreateRequest(editor.Snapshot, editor.Proposal);
        using PendingCorrection pending = _corrections!.Prepare(AbsenceCorrection.For(request));
        IReadOnlyList<AbsenceMonthlyImpact> impact = request.ExpectedImpact;
        string impactText = impact.Count == 0 ? "لا يتغير المجموع الشهري."
            : string.Join("؛ ", impact.Select(row =>
                $"{(row.Type == AbsenceType.Justified ? "مبرر" : "غير مبرر")}: "
                + $"{row.OldDays} يوم/{row.OldHours} ساعة ← {row.NewDays} يوم/{row.NewHours} ساعة"));
        ConfirmResult answer = await _messages!.ConfirmAsync(new ConfirmRequest(
            "تصحيح غياب يومي تاريخي",
            $"التلميذ: {editor.Snapshot.StudentName} ({editor.Snapshot.StudentCode})، التاريخ: {captured.Date:dd/MM/yyyy}، السنة: {captured.Year}.",
            ConfirmType.Warning,
            Detail: $"الحالة السابقة: {editor.OldDayText}\nالحالة المطلوبة: {editor.NewDayText}\n"
                + $"الأثر على مجموع الشهر/النوع: {impactText}\n"
                + "سيتم تعديل هذا التلميذ وهذا اليوم فقط، وتبقى حالات الحصص وسائر المجاميع دون تغيير.",
            ConfirmText: "تأكيد التصحيح", RequireInput: true, InputPlaceholder: "سبب التصحيح مطلوب"), token)
            .ConfigureAwait(true);
        if (!IsCorrectionCurrent(captured) || token.IsCancellationRequested
            || !ReferenceEquals(editor, CorrectionEditor))
        {
            InvalidateAbsenceCorrection();
            return;
        }
        if (!answer.Confirmed)
        {
            InvalidateAbsenceCorrection();
            return;
        }
        if (string.IsNullOrWhiteSpace(answer.Input))
        {
            StatusMessage = "سبب التصحيح مطلوب.";
            return;
        }
        if (!IsCorrectionCurrent(captured) || !ReferenceEquals(editor, CorrectionEditor)
            || token.IsCancellationRequested || !Equals(editor.Proposal, request.ProposedDay))
        {
            InvalidateAbsenceCorrection();
            StatusMessage = "تغير سياق التصحيح أو قيمه أثناء التأكيد؛ أعد المحاولة.";
            return;
        }
        using ConfirmedCorrection confirmed = pending.Confirm(answer.Input);
        await confirmed.ExecuteAsync(unitToken => _service.CorrectHistoricalDayAsync(
            request with { Reason = answer.Input.Trim() }, unitToken), token).ConfigureAwait(true);
        if (!IsCorrectionCurrent(captured) || !ReferenceEquals(editor, CorrectionEditor))
        {
            InvalidateAbsenceCorrection();
            return;
        }
        InvalidateAbsenceCorrection();
        await LoadRosterAsync(CancellationToken.None).ConfigureAwait(true);
        StatusMessage = "تم تصحيح الغياب وحفظ سبب التصحيح.";
    }

    private void InvalidateAbsenceCorrection()
    {
        _correctionGeneration++;
        _correctionCts?.Cancel();
        _correctionCts?.Dispose();
        _correctionCts = null;
        _correctionContext = null;
        CorrectionEditor = null;
        RaiseCorrectionState();
    }

    private void RaiseCorrectionState()
    {
        if (_correctionDisposed)
        {
            return;
        }

        OnPropertyChanged(nameof(CanCorrectAbsence));
        BeginAbsenceCorrectionCommand?.NotifyCanExecuteChanged();
        ConfirmAbsenceCorrectionCommand?.NotifyCanExecuteChanged();
    }
}
