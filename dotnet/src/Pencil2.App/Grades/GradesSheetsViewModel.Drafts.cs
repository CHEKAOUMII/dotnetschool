using System.Globalization;
using System.Text.Json;
using Pencil2.App.InputProtection;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;

namespace Pencil2.App.Grades;

public sealed partial class GradesSheetsViewModel
{
    internal sealed record GradeCell(int Id, string Student, string Subject, string? Assessment, string? Semester,
        DateTime? Revision, double? Original, string? Absence, string Text, double? Value);
    private sealed record GradeSubmission(string Id, List<GradeRowViewModel> Rows,
        List<GradeRecord> Records, int[] Versions);

    private readonly ILocalizer _draftLocalizer;
    private DraftSession<GradeCell[]>? _draft;
    private GradeSubmission? _pendingGrades;
    private bool _saving;
    private bool _loadingSheet;
    private string? _draftStatus;
    public string? DraftStatus { get => _draftStatus; private set => SetProperty(ref _draftStatus, value); }

    private string Local(string ar, string fr) => _draftLocalizer.CurrentCulture.TwoLetterISOLanguageName == "fr" ? fr : ar;

    private void OnGradeEdited()
    {
        if (_pendingGrades is null) { StatusMessage = null; }
        MarkDirty();
        _draft?.Changed();
    }

    private void RestoreFilters()
    {
        if (loadedScope is not { } scope) { return; }
        Filter.SchoolYear = scope.SchoolYear;
        Filter.CycleCode = scope.CycleCode;
        Filter.Subject = scope.Subject;
        Filter.ClassName = scope.ClassName;
        Filter.Semester = scope.Semester;
        Page = scope.Page;
        StatusMessage = null;
    }

    public async Task<bool> TryLeaveAsync(CancellationToken ct)
    {
        if (_saving) { return false; }
        if (!IsDirty) { return true; }
        if (_draft is not null) { return await _draft.LeaveAsync(CanSave, SaveAsync, () => IsDirty, ct); }
        return messages is not null && (await messages.ConfirmAsync(new("تغييرات غير محفوظة",
            "هل تريد تجاهل التغييرات؟", ConfirmType.Warning), ct)).Confirmed;
    }

    internal GradeCell[] CaptureCells() => Rows.Where(row => row.IsDirty).Select(row =>
        new GradeCell(row.Id, row.StudentCode, row.Subject, row.Assessment, row.Semester,
            row.OriginalUpdatedAt, row.OriginalGrade, row.Absence, row.GradeText, row.Grade)).ToArray();

    private async Task OpenDraftAsync(GradesSheetScope scope, CancellationToken ct)
    {
        if (_pilotSession is not { IsPilotMode: true } || messages is null || IsReadOnly) { return; }
        var target = new DraftTarget("grades-sheets", scope.CycleCode, scope.SchoolYear, scope.ClassName!,
            Subject: scope.Subject, Semester: scope.Semester, PageNumber: scope.Page);
        var draft = DraftSession<GradeCell[]>.Create(_pilotSession, target, CaptureCells,
            status => DraftStatus = status, messages, _draftLocalizer, clock);
        _draft = draft;
        await draft.OpenAsync((snapshot, outcome) => RestoreCellsAsync(snapshot, outcome, ct), () => IsDirty, ct);
    }

    internal async Task<bool> RestoreCellsAsync(DraftSnapshot<GradeCell[]> snapshot, DraftOutcome outcome, CancellationToken ct)
    {
        List<(GradeRowViewModel Row, GradeCell Cell)> matched = [];
        foreach (var cell in snapshot.Working)
        {
            var rows = Rows.Where(row => (cell.Id == 0 || row.Id == cell.Id)
                && row.StudentCode == cell.Student && row.Subject == cell.Subject
                && row.Assessment == cell.Assessment && row.Semester == cell.Semester).ToArray();
            if (rows.Length != 1) { return false; }
            matched.Add((rows[0], cell));
        }

        List<(GradeRowViewModel Row, GradeCell Cell)> changes = [];
        foreach (var (row, cell) in matched)
        {
            var sent = outcome == DraftOutcome.Applied ? snapshot.Pending?.Sent.FirstOrDefault(x =>
                x.Id == cell.Id && x.Student == cell.Student && x.Subject == cell.Subject
                && x.Assessment == cell.Assessment && x.Semester == cell.Semester) : null;
            if (sent == cell) { continue; }
            if (cell.Revision != row.OriginalUpdatedAt || row.Id != cell.Id
                || cell.Original != row.OriginalGrade || cell.Absence != row.Absence)
            {
                if (messages is null) { return false; }
                string original = (sent?.Value ?? cell.Original)?.ToString(CultureInfo.InvariantCulture) ?? cell.Absence ?? "—";
                string server = row.OriginalGrade?.ToString(CultureInfo.InvariantCulture) ?? row.Absence ?? "—";
                int choice = await messages.ActionAsync(new(Local("تعارض في سجل النقطة", "Conflit de note"),
                    Local($"السطر {Rows.IndexOf(row) + 1} · الأصل {original} · الخادم {server} · إدخالك {cell.Text}",
                        $"Ligne {Rows.IndexOf(row) + 1} · Initiale {original} · Serveur {server} · Saisie {cell.Text}"),
                    [Local("اعتماد الخادم", "Garder le serveur"), Local("مراجعة إدخالي", "Relire ma saisie"),
                        Local("تأجيل", "Plus tard")], ConfirmType.Warning), ct);
                if (choice == 0) { continue; }
                if (choice != 1) { return false; }
            }
            changes.Add((row, cell));
        }

        if (ct.IsCancellationRequested || _draft is { IsCurrent: false }) { return false; }
        foreach (var (row, cell) in changes) { row.GradeText = cell.Text; }
        return true;
    }

    private async Task SendGradesAsync(GradeSubmission batch, CancellationToken ct)
    {
        using IDisposable busy = BeginBusy();
        _saving = true;
        RaisePagingCommandsChanged();
        var measurements = _pilotSession?.Measurements;
        long saveStartedAt = clock.GetTimestamp();
        var draft = _draft;
        try
        {
            const string route = PilotGradeStoreGateway.SaveManyOperationKey;
            if (draft is not null && !await draft.PrepareAsync(route, batch.Id, new GradeStoreSaveManyRequest(batch.Records)))
            {
                if (_pendingGrades is null) { await draft.CompleteAsync(true); }
                return;
            }
            var results = await PilotIdempotentOperationRunner.SendCheckpointAsync(route, batch.Id,
                () => grades.SaveManyWithResultsAsync(batch.Records, ct));
            if (correctionDisposed || draft is { IsCurrent: false }) { return; }
            _pendingGrades = null;
            RefreshRowRevisions(batch.Rows, batch.Records, results);
            for (int i = 0; i < batch.Rows.Count; i++)
            {
                var row = batch.Rows[i];
                row.OriginalGrade = batch.Records[i].Grade;
                row.Absence = batch.Records[i].Absence;
                if (row.EditVersion == batch.Versions[i]) { row.MarkClean(); }
            }
            IsDirty = Rows.Any(row => row.IsDirty);
            StatusMessage = IsDirty
                ? Local("تم حفظ الدفعة السابقة على الخادم. بقيت تعديلات أحدث.", "Envoi précédent confirmé. Modifications récentes non enregistrées.")
                : _pilotSession is null ? $"{batch.Records.Count} نتيجة محفوظة" : Local("تم الحفظ على الخادم", "Enregistré sur le serveur");
            measurements?.Record(OfficeScreen.Grades, OfficeMetric.SaveConfirmed,
                OfficeMeasurements.ElapsedMs(clock, saveStartedAt));
            if (draft is not null) { await draft.CompleteAsync(IsDirty); }
        }
        catch (Exception ex) when (ex is OperationCanceledException or JsonException
            || PilotIdempotentOperationRunner.IsTransientTransportException(ex, false)
            || ex is Pencil2ApiException api && PilotIdempotentOperationRunner.ClassifyApiException(api) == PilotOperationFailureKind.Retryable)
        {
            _pendingGrades = batch;
            MarkDirty();
            StatusMessage = Local("تعذّر تأكيد الحفظ. الحفظ التالي يعيد الطلب السابق فقط.",
                "Enregistrement non confirmé. Le prochain essai reprend uniquement la demande précédente.");
            measurements?.Record(OfficeScreen.Grades, OfficeMetric.SaveUnconfirmed,
                OfficeMeasurements.ElapsedMs(clock, saveStartedAt));
        }
        catch (Exception ex)
        {
            _pendingGrades = null;
            if (draft is not null) { await draft.CompleteAsync(true); }
            if (ex is BusinessRuleException { Code: "CONCURRENT_CHANGE" })
            {
                DescribeError(ex);
                StatusMessage = "تم تعديل سجل النقطة في جلسة أخرى؛ أعد تحميل كشف النقط ثم حاول مجدداً.";
                if (draft is { Durable: true })
                {
                    StatusMessage = Local("تعارض في النقطة. احتفظ بالمسودة وأعد تحميل الكشف لمقارنة القيم.",
                        "Conflit de note. Conservez le brouillon puis rechargez pour comparer.");
                }
                measurements?.Record(OfficeScreen.Grades, OfficeMetric.SaveConflict,
                    OfficeMeasurements.ElapsedMs(clock, saveStartedAt));
            }
            else
            {
                StatusMessage = DescribeError(ex).Message;
                measurements?.Record(OfficeScreen.Grades, OfficeMetric.SaveFailed,
                    OfficeMeasurements.ElapsedMs(clock, saveStartedAt));
            }
        }
        finally
        {
            _saving = false;
            RaisePagingCommandsChanged();
        }
    }

}
