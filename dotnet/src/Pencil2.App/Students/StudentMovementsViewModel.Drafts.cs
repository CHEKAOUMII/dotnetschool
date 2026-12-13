using System.Text.Json;
using Pencil2.App.InputProtection;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;

namespace Pencil2.App.Students;

public sealed partial class StudentMovementsViewModel
{
    private readonly PilotSessionState? _draftPilot;
    private readonly ILocalizer _draftLocalizer;
    private DraftTarget? _movementTarget;
    private DraftSession<AddMovementRequest>? _movementDraft;
    private bool _resettingMovement;
    private string? _draftStatus;
    public string? DraftStatus { get => _draftStatus; private set => SetProperty(ref _draftStatus, value); }

    private void MovementEdited()
    {
        if (_resettingMovement || _movementDraft is null) { return; }
        MarkDirty();
        _movementDraft.Changed();
    }

    private AddMovementRequest CaptureMovement() =>
        new(StudentCode, MovementType, FromSection, ToSection, MovementDate, Notes, SchoolYear);

    private async Task OpenMovementDraftAsync(CancellationToken ct)
    {
        if (_draftPilot is not { IsPilotMode: true, IsAuthenticated: true } || _messages is null
            || _pilotGateway is null || IsHistoricalYear || _movementDraft is not null) { return; }
        string cycle = _draftPilot.CaptureScope().CycleCode ?? "";
        _movementTarget = new("students-movement", cycle, SchoolYear, "new");
        _movementDraft = DraftSession<AddMovementRequest>.Create(_draftPilot, _movementTarget, CaptureMovement,
            status => DraftStatus = status, _messages, _draftLocalizer, _clock);
        await _movementDraft.OpenAsync(RestoreMovementAsync, () => IsDirty, ct);
    }

    internal Task<bool> RestoreMovementAsync(DraftSnapshot<AddMovementRequest> item, DraftOutcome outcome)
    {
        AddMovementRequest work = item.Working;
        if (work.SchoolYear != SchoolYear || IsHistoricalYear) { return Task.FromResult(false); }
        if (item.Pending is { } pending)
        {
            // An unverified create cannot become a fresh command. A later edit to an
            // applied movement belongs in the movement review flow, never a second insert.
            return Task.FromResult(outcome == DraftOutcome.Applied && work == pending.Sent);
        }
        MovementType = work.MovementType;
        StudentCode = work.StudentCode;
        FromSection = work.FromSection;
        ToSection = work.ToSection;
        MovementDate = work.MovementDate;
        Notes = work.Notes;
        MarkDirty();
        return Task.FromResult(true);
    }

    private async Task<bool> SubmitMovementAsync(AddMovementRequest request, CancellationToken ct)
    {
        var measurements = _draftPilot?.Measurements;
        long saveStartedAt = _clock.GetTimestamp();
        var draft = _movementDraft;
        if (draft is null)
        {
            try
            {
                await _pilotGateway!.RecordMovementAsync(request, ct);
                measurements?.Record(OfficeScreen.StudentMovements, OfficeMetric.SaveConfirmed,
                    OfficeMeasurements.ElapsedMs(_clock, saveStartedAt));
                return true;
            }
            catch (Exception ex)
            {
                measurements?.Record(OfficeScreen.StudentMovements,
                    ex is OperationCanceledException or JsonException || PilotIdempotentOperationRunner.IsTransientTransportException(ex, false)
                        || ex is Pencil2ApiException api && PilotIdempotentOperationRunner.ClassifyApiException(api) == PilotOperationFailureKind.Retryable
                        ? OfficeMetric.SaveUnconfirmed
                        : ex is Pencil2ApiException { StatusCode: System.Net.HttpStatusCode.Conflict }
                        ? OfficeMetric.SaveConflict
                        : OfficeMetric.SaveFailed,
                    OfficeMeasurements.ElapsedMs(_clock, saveStartedAt));
                throw;
            }
        }
        const string route = PilotStudentManagementGateway.MovementRecordOperationKey;
        if (draft.Pending is { } pending && pending.Sent != CaptureMovement())
        {
            DraftStatus = _draftLocalizer.CurrentCulture.TwoLetterISOLanguageName == "fr"
                ? "Vérifiez le mouvement précédent dans le registre avant de poursuivre."
                : "تحقق من الحركة السابقة في السجل قبل المتابعة.";
            return false;
        }
        bool retrying = draft.Pending is not null;
        string id = draft.Pending?.Receipt.OperationId ?? draft.NewOperationId();
        if (!await draft.PrepareAsync(route, id, PilotStudentManagementGateway.MovementPayload(request)))
        {
            if (!retrying && draft.IsCurrent) { await draft.CompleteAsync(true); }
            return false;
        }
        try
        {
            await PilotIdempotentOperationRunner.SendCheckpointAsync(route, id, async () =>
            {
                await _pilotGateway!.RecordMovementAsync(request, ct);
                return true;
            });
            measurements?.Record(OfficeScreen.StudentMovements, OfficeMetric.SaveConfirmed,
                OfficeMeasurements.ElapsedMs(_clock, saveStartedAt));
            return draft.IsCurrent && draft.Pending?.Sent == CaptureMovement();
        }
        catch (Exception ex) when (ex is OperationCanceledException or JsonException
            || PilotIdempotentOperationRunner.IsTransientTransportException(ex, false)
            || ex is Pencil2ApiException api && PilotIdempotentOperationRunner.ClassifyApiException(api) == PilotOperationFailureKind.Retryable)
        {
            DraftStatus = _draftLocalizer.CurrentCulture.TwoLetterISOLanguageName == "fr"
                ? "Enregistrement non confirmé. Vérifiez le registre avant de réessayer."
                : "تعذّر تأكيد تسجيل الحركة. تحقق من السجل قبل إعادة المحاولة.";
            measurements?.Record(OfficeScreen.StudentMovements, OfficeMetric.SaveUnconfirmed,
                OfficeMeasurements.ElapsedMs(_clock, saveStartedAt));
            return false;
        }
        catch (Exception ex)
        {
            measurements?.Record(OfficeScreen.StudentMovements,
                ex is Pencil2ApiException { StatusCode: System.Net.HttpStatusCode.Conflict }
                    ? OfficeMetric.SaveConflict
                    : OfficeMetric.SaveFailed,
                OfficeMeasurements.ElapsedMs(_clock, saveStartedAt));
            await draft.CompleteAsync(true);
            throw;
        }
    }


    public Task<bool> TryLeaveAsync(CancellationToken ct)
    {
        if (!IsDirty) { return Task.FromResult(true); }
        if (IsBusy || _movementDraft is null) { return Task.FromResult(false); }
        return _movementDraft.LeaveAsync(AddCommand.CanExecute(null), AddAsync, () => IsDirty, ct);
    }
}
