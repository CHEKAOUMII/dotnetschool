using Pencil2.App.InputProtection;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Staff;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Calendar;

namespace Pencil2.App.Staff;

public sealed partial class DailyReportViewModel
{
    private sealed record NoteDraft(string Tag, string Time, string Title, string Text);
    private readonly PilotSessionState? _draftPilot;
    private DraftSession<NoteDraft>? _noteDraft;
    private string? _draftStatus;
    public string? DraftStatus { get => _draftStatus; private set => SetProperty(ref _draftStatus, value); }
    public bool CanUseNote => CanWrite && (_draftPilot is not { IsPilotMode: true }
        || (_noteDraft?.CanEdit == true && Report?.Date == ParseDateOrDefault()));
    public bool CanEditNote => CanUseNote && !IsBusy;

    private NoteDraft CaptureNote() => new(SelectedTagKey, NoteEventTime, NoteTitle, NoteText);

    private void NoteEdited()
    {
        MarkDirty();
        if (!IsEditingNote) { _noteDraft?.Changed(); }
    }

    private void CloseNoteDraft()
    {
        _noteDraft?.Dispose();
        _noteDraft = null;
        DraftStatus = null;
        OnPropertyChanged(nameof(CanUseNote));
    }

    private async Task OpenNoteDraftAsync(DailyReportDto report, CancellationToken ct)
    {
        if (_draftPilot is not { IsPilotMode: true, IsAuthenticated: true } || !CanWrite || _messages is null)
        {
            return;
        }
        CloseNoteDraft();
        if (SchoolYearCalendar.FromDate(report.Date) != report.SchoolYear) { return; }
        var target = new DraftTarget(StaffOperationsClient.DailyReportPageId, report.CycleCode, report.SchoolYear,
            "new", report.Date);
        var draft = DraftSession<NoteDraft>.Create(_draftPilot, target, CaptureNote,
            status => DraftStatus = status, _messages, _localizer, _clock);
        _noteDraft = draft;
        await draft.OpenAsync(RestoreNoteAsync, () => IsDirty, ct);
        OnPropertyChanged(nameof(CanUseNote));
    }

    private Task<bool> RestoreNoteAsync(DraftSnapshot<NoteDraft> item, DraftOutcome outcome)
    {
        if (IsDirty || !CanWrite || SystemTagTypes.Find(item.Working.Tag) is null) { return Task.FromResult(false); }
        // A confirmed insert must never be presented as a new note again.
        if (item.Pending is { } pending)
        {
            return Task.FromResult(outcome == DraftOutcome.Applied && pending.Sent == item.Working);
        }
        SelectedTagKey = item.Working.Tag;
        NoteEventTime = item.Working.Time;
        NoteTitle = item.Working.Title;
        NoteText = item.Working.Text;
        IsNoteEditorOpen = true;
        MarkDirty();
        return Task.FromResult(true);
    }

    private async Task<bool> SubmitNewNoteAsync(TagNoteSaveRequest request, CancellationToken ct)
    {
        var draft = _noteDraft;
        if (draft is null || !draft.Durable)
        {
            await _tagNotes.SaveAsync(request, ct);
            if (draft is not null) { await draft.CompleteAsync(false); }
            return true;
        }
        const string route = PilotTagNoteService.CreateOperation;
        if (draft.Pending is { } pending && pending.Sent != CaptureNote())
        {
            DraftStatus = _localizer.CurrentCulture.TwoLetterISOLanguageName == "fr"
                ? "Vérifiez la note précédente dans le registre avant de poursuivre."
                : "تحقق من الملاحظة السابقة في السجل قبل المتابعة.";
            return false;
        }
        string id = draft.Pending?.Receipt.OperationId ?? draft.NewOperationId();
        bool retrying = draft.Pending is not null;
        if (!await draft.PrepareAsync(route, id, PilotTagNoteService.CreatePayload(Report!.SchoolYear, request)))
        {
            if (!retrying && draft.IsCurrent) { await draft.CompleteAsync(true); }
            return false;
        }
        try
        {
            await PilotIdempotentOperationRunner.SendCheckpointAsync(route, id, async () =>
            {
                await _tagNotes.SaveAsync(request, ct);
                return true;
            });
        }
        catch (Pencil2ApiException e) when (PilotIdempotentOperationRunner.ClassifyApiException(e) == PilotOperationFailureKind.Permanent)
        {
            await draft.CompleteAsync(true);
            throw;
        }
        catch
        {
            DraftStatus = _localizer.CurrentCulture.TwoLetterISOLanguageName == "fr"
                ? "Enregistrement non confirmé. Vérifiez le registre avant de réessayer."
                : "تعذّر تأكيد حفظ الملاحظة. راجع السجل قبل إعادة المحاولة.";
            throw;
        }
        if (!draft.IsCurrent || draft.Pending?.Sent != CaptureNote()) { return false; }
        await draft.CompleteAsync(false);
        return draft.IsCurrent;
    }

    public async Task<bool> TryLeaveAsync(CancellationToken ct)
    {
        if (!IsDirty) { return true; }
        if (IsBusy) { return false; }
        if (IsEditingNote || _noteDraft is null) { return await MayReplaceNoteAsync(ct); }
        using var busy = BeginBusy();
        return await _noteDraft.LeaveAsync(CanUseNote, SaveNoteAsync, () => IsDirty, ct);
    }
}
