using Pencil2.App.Common.Errors;
using Pencil2.App.InputProtection;
using Pencil2.App.Services;
using Pencil2.Contracts;
using Pencil2.Domain.Absences;

namespace Pencil2.App.Absences;

public sealed partial class DailyAbsencesViewModel
{
    internal sealed record DayValue(bool FullDay, string Slots, AbsenceType Type, string? Reason, double LegacyHours);
    internal sealed record DayChange(long? StudentId, string Code, DayValue Original, DayValue Value);
    internal sealed record DailyDraft(DayChange[] Rows, string OriginalSessions, string Sessions);

    private DraftSession<DailyDraft>? _draft;
    private bool _sending;
    private string? _draftStatus;
    private readonly Dictionary<string, DayValue> _baseline = new(StringComparer.Ordinal);
    private string _sessionBaseline = "";
    public string? DraftStatus { get => _draftStatus; private set => SetProperty(ref _draftStatus, value); }

    public async Task<bool> TryLeaveAsync(CancellationToken ct)
    {
        if (_sending) { return false; }
        if (!IsDirty) { return true; }
        if (_draft is not null) { return await _draft.LeaveAsync(CanSave, SaveAsync, () => IsDirty, ct); }
        return _messages is not null && (await _messages.ConfirmAsync(new("تغييرات غير محفوظة",
            "هل تريد تجاهل التغييرات؟", ConfirmType.Warning), ct)).Confirmed;
    }

    private async Task ChangeAfterLeaveAsync(Action apply, Action revert)
    {
        var draft = _draft;
        try
        {
            if (await TryLeaveAsync(PageToken) && draft == _draft && draft is { IsCurrent: true })
            {
                ClearDirty();
                apply();
            }
            else if (!_correctionDisposed) { revert(); }
        }
        catch (OperationCanceledException cancellation) when (ErrorClassifier.IsCancellation(cancellation)) { }
        catch (Exception ex) { if (!_correctionDisposed) { revert(); ReportError(ex); } }
    }

    private static DayValue CaptureDay(DailyAbsenceStudentRow row) => new(row.IsFullDay,
        string.Join(",", row.Slots.Where(s => s.IsChecked).Select(s => s.SlotKey)),
        row.AbsenceType, row.Reason, row.LegacyHours);

    private string CaptureSessions() => new(SessionSlots.Select(s => s.NotHeld ? 'N' : s.NoAbsence ? 'A' : '-').ToArray());

    internal DailyDraft CaptureDailyDraft() => new(Students.Where(row => row.IsDirty).Select(row =>
        new DayChange(row.StudentId, row.StudentCode, _baseline[row.StudentCode], CaptureDay(row))).ToArray(),
        _sessionBaseline, CaptureSessions());

    private void AdvanceDailyBaseline(DailyDraft sent)
    {
        foreach (var change in sent.Rows) { _baseline[change.Code] = change.Value; }
        _sessionBaseline = sent.Sessions;
    }

    private async Task OpenDailyDraftAsync(string year, string section, DateOnly date, CancellationToken ct)
    {
        _baseline.Clear();
        foreach (var row in Students) { _baseline[row.StudentCode] = CaptureDay(row); }
        _sessionBaseline = CaptureSessions();
        if (_pilotSession is not { IsPilotMode: true } || _messages is null || IsReadOnly) { return; }
        _draft = DraftSession<DailyDraft>.Create(_pilotSession, new("absence-daily", _cycleCode, year, section, date),
            CaptureDailyDraft, status => DraftStatus = status, _messages, _localizer, _timeProvider);
        OnPropertyChanged(nameof(CanSave));
        await _draft.OpenAsync((snapshot, outcome) => RestoreDailyAsync(snapshot, outcome, ct), () => IsDirty, ct);
    }

    internal async Task<bool> RestoreDailyAsync(DraftSnapshot<DailyDraft> snapshot, DraftOutcome outcome, CancellationToken ct)
    {
        DailyDraft work = snapshot.Working;
        var sent = outcome == DraftOutcome.Applied ? snapshot.Pending?.Sent : null;
        if (work.Sessions.Length != SessionSlots.Count) { return false; }
        List<(DailyAbsenceStudentRow Row, DayValue Value)> changes = [];
        foreach (var change in work.Rows)
        {
            var row = Students.SingleOrDefault(r => r.StudentId == change.StudentId && r.StudentCode == change.Code);
            if (row is null) { return false; }
            var previous = sent?.Rows.FirstOrDefault(x => x.StudentId == change.StudentId && x.Code == change.Code);
            if (previous?.Value == change.Value) { continue; }
            var original = previous?.Value ?? change.Original;
            var server = CaptureDay(row);
            if (original != server)
            {
                int decision = await ReviewDayAsync(row.Rank, Describe(original), Describe(server), Describe(change.Value), ct);
                if (decision == 0) { continue; }
                if (decision != 1) { return false; }
            }
            changes.Add((row, change.Value));
        }

        string source = sent?.Sessions ?? work.OriginalSessions;
        string resolved = CaptureSessions();
        if (source.Length != resolved.Length) { return false; }
        char[] slots = resolved.ToCharArray();
        for (int i = 0; i < slots.Length; i++)
        {
            if (source[i] == work.Sessions[i]) { continue; }
            if (source[i] != resolved[i])
            {
                int decision = await ReviewDayAsync(0, Slot(i, source), Slot(i, resolved), Slot(i, work.Sessions), ct);
                if (decision == 0) { continue; }
                if (decision != 1) { return false; }
            }
            slots[i] = work.Sessions[i];
        }
        if (ct.IsCancellationRequested || _draft is { IsCurrent: false }) { return false; }
        foreach (var (row, value) in changes)
        {
            row.IsFullDay = value.FullDay;
            row.AbsenceType = value.Type;
            row.Reason = value.Reason;
            row.LegacyHours = value.LegacyHours;
            string[] selected = value.Slots.Split(',');
            foreach (var slot in row.Slots) { slot.IsChecked = selected.Contains(slot.SlotKey); }
            row.IsDirty = true;
        }
        for (int i = 0; i < slots.Length; i++)
        {
            SessionSlots[i].NotHeld = slots[i] == 'N';
            SessionSlots[i].NoAbsence = slots[i] == 'A';
        }
        return true;

        string Slot(int i, string state) => SessionSlots[i].Slot + " " + (state[i] switch
        {
            'N' => French ? "Non tenue" : "لم تنعقد",
            'A' => French ? "Aucune absence" : "لا غياب",
            _ => "—",
        });
    }

    private bool French => _localizer.CurrentCulture.TwoLetterISOLanguageName == "fr";
    private string Describe(DayValue value) =>
        $"{(value.FullDay ? French ? "Journée" : "يوم كامل" : value.Slots)} · {value.LegacyHours} · " +
        (value.Type == AbsenceType.Justified ? French ? "Justifiée" : "مبرر" : French ? "Non justifiée" : "غير مبرر")
        + " · " + value.Reason;

    private Task<int> ReviewDayAsync(int rank, string original, string server, string work, CancellationToken ct) =>
        _messages?.ActionAsync(new(French ? "Conflit d’absence" : "تعارض في الغياب",
            French ? $"Ligne {rank} · Initial {original} · Serveur {server} · Saisie {work}"
                : $"السطر {rank} · الأصل {original} · الخادم {server} · إدخالك {work}",
            French ? ["Garder le serveur", "Relire ma saisie", "Plus tard"] : ["اعتماد الخادم", "مراجعة إدخالي", "تأجيل"],
            ConfirmType.Warning), ct) ?? Task.FromResult(-1);
}
