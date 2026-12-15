using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Contracts;

namespace Pencil2.App.InputProtection;

internal interface IProtectedPage
{
    Task<bool> TryLeaveAsync(CancellationToken ct);
}

internal sealed class DraftSession<T>(
    Func<T> capture, Action<string?> report, IMessageService messages, ILocalizer localizer,
    Func<DraftReceipt?, CancellationToken, Task<DraftAccessResponse>> authorize, Func<bool> current,
    DraftTarget target, string directory, TimeProvider clock) : IDisposable
{
    internal static DraftSession<T> Create(PilotSessionState pilot, DraftTarget target, Func<T> capture,
        Action<string?> report, IMessageService messages, ILocalizer localizer, TimeProvider clock)
    {
        var scope = PilotAcademicScope.Capture(pilot, target.Year, target.Cycle);
        long? user = pilot.SessionInfo?.UserId;
        // T14: pin the school at open time. A draft issued for another tenant
        // (Institution != pinned TenantId) must never restore here, even when the
        // user id and target collide across schools on the same workstation.
        SchoolSessionIdentity? school = pilot.SessionInfo?.School;
        bool Current() => pilot.IsCurrentDraftScope(scope, user);
        async Task<DraftAccessResponse> Authorize(DraftReceipt? receipt, CancellationToken ct)
        {
            if (pilot.ServerBaseUri?.Scheme != Uri.UriSchemeHttps) { throw new InvalidOperationException(); }
            var result = await pilot.ExecuteAsync(scope,
                (client, token) => client.GetDraftAccessAsync(new(target, receipt), token), ct);
            if (result.UserId != user) { throw new InvalidDataException(); }
            if (school is not null && !InstitutionMatches(result.Institution, school.TenantId))
            {
                throw new InvalidDataException();
            }
            return result;
        }

        return new(capture, report, messages, localizer, Authorize, Current, target,
            pilot.DraftDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Pencil2", "Drafts"), clock);
    }

    private static bool InstitutionMatches(string? institution, Guid tenantId) =>
        Guid.TryParse(institution, out Guid parsed) && parsed == tenantId;

    private DraftFile<T>? _file;
    private long _revision;
    private long _editVersion;
    private DateTimeOffset _edited;
    private DateTimeOffset? _burst;
    private CancellationTokenSource? _timer;
    private bool _disposed;
    private bool _leaving;
    private bool _opening = true;
    private bool _deferred;
    internal PendingDraft<T>? Pending { get; private set; }
    internal bool IsCurrent => !_disposed && current();
    internal string NewOperationId() => _file?.NewOperationId() ?? Guid.NewGuid().ToString("N");
    internal bool Durable => _file is not null;
    internal bool BlocksRealtime => _opening || _deferred || _leaving || Pending is not null;
    internal bool CanEdit => !_opening && !_deferred && IsCurrent;
    private string Text(string ar, string fr) => localizer.CurrentCulture.TwoLetterISOLanguageName == "fr" ? fr : ar;
    private string MemoryOnly => Text("التعديلات الأخيرة في الذاكرة فقط. تعذّر حفظ المسودة على الجهاز.",
        "Dernières modifications en mémoire uniquement. Brouillon local indisponible.");
    private string Unconfirmed => Text("تعذّر تأكيد الحفظ. لم تُرسل التعديلات الأحدث.",
        "Enregistrement non confirmé. Les modifications récentes restent à envoyer.");

    internal async Task OpenAsync(Func<DraftSnapshot<T>, DraftOutcome, Task<bool>> restore, Func<bool> dirty, CancellationToken ct)
    {
        try
        {
            var access = await authorize(null, ct);
            try
            {
                if (!IsCurrent || ct.IsCancellationRequested) { return; }
                _file = new(directory, access, target);
            }
            finally { CryptographicOperations.ZeroMemory(access.Key); }

            var item = await Task.Run(_file.Read, ct);
            if (!IsCurrent || ct.IsCancellationRequested || item is null) { return; }
            _revision = item.Revision;
            _edited = item.Edited;
            bool expired = item.Pending is null && clock.GetUtcNow() >= item.Edited.AddDays(7);
            if (expired)
            {
                await DeleteAsync();
                return;
            }

            _deferred = true;
            string context = string.Join(" · ", new[] { target.Year, target.Cycle, target.Section,
                target.Date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), target.Subject, target.Semester }.Where(x => x is not null));
            string expiry = item.Pending is null
                ? Text("تنتهي في ", "Expire le ") + item.Edited.AddDays(7).ToLocalTime().ToString("g", localizer.CurrentCulture)
                : Unconfirmed;
            int result = await messages.ActionAsync(new ActionRequest(
                Text("مسودة على هذا الجهاز", "Brouillon sur cet appareil"),
                $"{context} — {item.Edited.ToLocalTime():g} — {expiry}",
                [Text("استرجاع للمراجعة", "Relire"), Text("حذف", "Supprimer"), Text("تأجيل", "Plus tard")]), ct);
            if (!IsCurrent || ct.IsCancellationRequested) { return; }
            if (result == 1 && await ConfirmDiscardAsync(item.Pending is not null, ct) && IsCurrent)
            {
                _deferred = !await DeleteAsync();
                return;
            }
            if (result != 0)
            {
                report(Text("المسودة مؤجلة. أعد التحميل للمراجعة.", "Brouillon différé. Rechargez pour le relire."));
                return;
            }

            // Recheck after the modal dialog: the user, permissions or year may have changed.
            var check = await authorize(item.Pending?.Receipt, ct);
            try
            {
                if (!IsCurrent || ct.IsCancellationRequested || access.UserId != check.UserId
                    || access.Deployment != check.Deployment || access.Institution != check.Institution
                    || !_file.Matches(check, target)) { return; }
            }
            finally { CryptographicOperations.ZeroMemory(check.Key); }

            if (check.Outcome == DraftOutcome.InFlight)
            {
                report(Text("لم يتأكد الحفظ بعد. أعد التحميل للتحقق. إذا استمر ذلك فاطلب من المسؤول مراجعة السجل قبل إعادة الإرسال.",
                    "Enregistrement non confirmé. Rechargez pour vérifier. Si le doute persiste, demandez à un responsable de vérifier le registre avant tout nouvel envoi."));
                return;
            }
            if (item.Pending is not null && check.Outcome == DraftOutcome.Unknown
                && target.Page is "students-movement" or "staff-daily-report")
            {
                report(Text("تعذّر تأكيد الحفظ. راجع السجل وأعد فتح الصفحة للتحقق، أو احذف المسودة بعد التحقق.",
                    "Enregistrement non confirmé. Vérifiez le registre puis rouvrez la page ou supprimez le brouillon après vérification."));
                return;
            }
            if (item.Pending is not null && check.Outcome == DraftOutcome.Unknown)
            {
                var review = await messages.ConfirmAsync(new(Text("نتيجة غير مؤكدة", "Résultat inconnu"),
                    Text("راجع بيانات الخادم قبل أي حفظ جديد. لن يعاد إرسال الطلب السابق. متابعة المراجعة؟",
                        "Vérifiez les données du serveur avant de sauvegarder. La demande précédente ne sera pas rejouée. Continuer ?"),
                    ConfirmType.Warning), ct);
                if (!review.Confirmed || !IsCurrent) { return; }
            }

            if (!await restore(item, check.Outcome) || !IsCurrent)
            {
                if (IsCurrent) { report(Text("تعذّر مطابقة السجلات. بقيت المسودة محفوظة.", "Dossiers différents. Brouillon conservé.")); }
                return;
            }
            _deferred = false;
            if (dirty()) { await FlushAsync(); }
            else if (!await DeleteAsync()) { return; }
            if (!dirty() && item.Pending is not null && check.Outcome == DraftOutcome.Applied)
            {
                report(Text("تأكد حفظ الطلب السابق على الخادم.", "Enregistrement précédent confirmé."));
            }
        }
        catch (Pencil2.Contracts.Client.Pencil2ApiException ex) when ((int)ex.StatusCode is 401 or 403 or 409 or 422)
        {
            _deferred = true;
            if (IsCurrent) { report(Text("تعذّر التحقق من صلاحية التعديل. أعد التحميل.", "Accès refusé. Rechargez la page.")); }
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            _file?.Dispose();
            _file = null;
            if (IsCurrent) { report(MemoryOnly); }
        }
        finally { _opening = false; }
    }

    internal void Changed()
    {
        if (!CanEdit) { return; }
        _editVersion++;
        _edited = clock.GetUtcNow();
        _revision++;
        if (_file is null) { report(MemoryOnly); return; }
        report(Pending is null ? Text("تعديلات غير محفوظة", "Modifications non enregistrées") : Unconfirmed);
        _burst ??= _edited;
        CancelTimer();
        _timer = new();
        var remaining = _burst.Value.AddSeconds(10) - _edited;
        ScheduleAsync(TimeSpan.FromSeconds(Math.Clamp(remaining.TotalSeconds, 0, 2)), _timer.Token).LogFault(nameof(ScheduleAsync));
    }

    private async Task ScheduleAsync(TimeSpan delay, CancellationToken token)
    {
        try
        {
            await Task.Delay(delay, clock, token);
            if (!token.IsCancellationRequested && CanEdit) { await FlushAsync(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void CancelTimer()
    {
        _timer?.Cancel();
        _timer?.Dispose();
        _timer = null;
    }

    internal Task<bool> FlushAsync() => CommitAsync(false);
    private Task<bool> DeleteAsync() => CommitAsync(true);

    internal async Task<bool> DiscardAsync()
    {
        if (!CanEdit || (_file is not null && !await DeleteAsync())) { return false; }
        Pending = null;
        report(null);
        return true;
    }

    private async Task<bool> CommitAsync(bool delete)
    {
        CancelTimer();
        _burst = null;
        long version = ++_revision;
        var file = _file;
        if (file is null || !IsCurrent) { return false; }
        try
        {
            if (_edited == default) { _edited = clock.GetUtcNow(); }
            DraftSnapshot<T>? item = delete ? null : new(1, version, _edited, capture(), Pending);
            bool saved = await Task.Run(() => file.Commit(version, item));
            if (version != _revision || !IsCurrent) { return false; }
            if (!saved) { report(MemoryOnly); return false; }
            report(delete ? null : (Pending is null ? "" : Text("طلب في انتظار التأكيد. ", "En attente de confirmation. ")) +
                Text("مسودة على هذا الجهاز", "Brouillon local") + $" · {clock.GetLocalNow():t}");
            return true;
        }
        catch (Exception)
        {
            if (IsCurrent && version == _revision)
            {
                report(delete ? Text("تعذّر حذف المسودة السابقة.", "Suppression du brouillon impossible.") : MemoryOnly);
            }
            return false;
        }
    }

    internal async Task<bool> PrepareAsync(string operation, string id, object request)
    {
        if (!CanEdit) { return false; }
        DraftReceipt receipt = new(id, OperationDigest.Compute(operation, target.Cycle, target.Year,
            JsonSerializer.Serialize(request, JsonSerializerOptions.Web)));
        if (Pending is { } existing && existing.Receipt != receipt)
        {
            report(Unconfirmed);
            return false;
        }
        Pending ??= new(receipt, capture(), clock.GetUtcNow());
        if (_file is null) { report(MemoryOnly); return true; }
        return await FlushAsync();
    }

    internal async Task CompleteAsync(bool dirty)
    {
        Pending = null;
        if (!IsCurrent) { return; }
        if (_file is null) { report(dirty ? MemoryOnly : null); return; }
        if (dirty) { await FlushAsync(); }
        else { await DeleteAsync(); }
    }

    internal async Task<bool> LeaveAsync(bool canSave, Func<CancellationToken, Task> save,
        Func<bool> dirty, CancellationToken ct)
    {
        if (_leaving || !CanEdit) { return false; }
        _leaving = true;
        try
        {
            // A delayed dialog answer only applies to the edits visible when it opened.
            // A timer flush advances the file revision without changing those edits.
            long shownVersion = _editVersion;
            bool StillCurrent() => IsCurrent && !ct.IsCancellationRequested && shownVersion == _editVersion;
            List<string> buttons = [];
            int saveIndex = -1, keepIndex = -1;
            if (canSave)
            {
                saveIndex = buttons.Count;
                buttons.Add(Pending is null ? Text("حفظ على الخادم", "Enregistrer") : Text("إعادة الطلب السابق", "Réessayer"));
            }
            if (_file is not null)
            {
                keepIndex = buttons.Count;
                buttons.Add(Text("احتفاظ بالمسودة", "Conserver"));
            }
            int discard = buttons.Count;
            buttons.Add(Text("تجاهل", "Abandonner"));
            buttons.Add(Text("بقاء", "Rester"));
            int choice = await messages.ActionAsync(new ActionRequest(
                Text("تعديلات غير محفوظة", "Modifications non enregistrées"),
                Pending is not null ? Unconfirmed : Text("كيف تريد المتابعة؟", "Comment poursuivre ?"), buttons), ct);
            if (choice < 0 || !StillCurrent()) { return false; }
            if (choice == saveIndex)
            {
                await save(ct);
                return IsCurrent && !dirty();
            }
            if (choice == keepIndex) { return await FlushAsync(); }
            return choice == discard && await ConfirmDiscardAsync(Pending is not null, ct) && StillCurrent()
                && await DiscardAsync();
        }
        finally { _leaving = false; }
    }

    private async Task<bool> ConfirmDiscardAsync(bool pending, CancellationToken ct) =>
        (await messages.ConfirmAsync(new(Text("تأكيد الحذف", "Confirmer la suppression"),
            pending ? Text("حذف المسودة لا يلغي طلباً وصل إلى الخادم. متابعة؟",
                "Supprimer le brouillon n’annule pas une opération reçue par le serveur. Continuer ?")
                : Text("هل تريد تجاهل التعديلات؟", "Abandonner les modifications ?"), ConfirmType.Danger), ct)).Confirmed;

    public void Dispose()
    {
        _disposed = true;
        CancelTimer();
        Pending = null;
        if (_file is { } file) { _ = Task.Run(file.Dispose); }
    }
}
