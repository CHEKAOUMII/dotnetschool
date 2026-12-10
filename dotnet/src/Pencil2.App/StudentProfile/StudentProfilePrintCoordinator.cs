using System.Globalization;
using System.Windows.Documents;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Auth;
using Pencil2.Application.Issuance;
using Pencil2.Application.Students;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Issuance;

namespace Pencil2.App.StudentProfile;

/// <summary>
/// Legacy preview context. The production path now captures a full
/// <see cref="ProfilePrintPreviewFrame"/> before any await, so this minimal form
/// is retained only for callers/tests that already capture it explicitly.
/// Submissions through this overload never fabricate a fresh session stamp;
/// the captured frame fields are validated exactly as supplied.
/// </summary>
public sealed record ProfilePrintContext(
    string ActorUserId,
    string? ActorCycleCode,
    string? SessionSchoolYear,
    string StudentCode);

public sealed record ProfilePrintPreviewFrame(
    string ActorUserId,
    string ActorUsername,
    IReadOnlySet<string> ActorRoles,
    string? ActorCycleCode,
    string? SessionSchoolYear,
    CorrectionSessionStamp? SessionStamp,
    string StudentCode,
    int? StudentId,
    string? StudentName,
    string DocumentSchoolYear,
    bool IsBlank,
    AcademicGradingSnapshot? AcademicSnapshot,
    string? GradingSnapshotJson,
    string? GradingSnapshotHash,
    FrozenPrintContent? Frozen = null,
    string? PreviewToken = null,
    DateTimeOffset? PreviewExpiresAtUtc = null)
{
    internal bool MatchesCurrent(IActorProvider? provider)
    {
        if (provider is null)
        {
            return false;
        }
        try
        {
            ActorContext actor = provider.Current;
            return ActorUserId == actor.UserId.ToString(CultureInfo.InvariantCulture)
                && ActorCycleCode == actor.CycleCode && ActorRoles.SetEquals(actor.Roles)
                && AccessPolicy.IsAllowed(actor, Capability.PageView("student-profile-prototype"))
                && (provider is not ICorrectionSession session
                    || SessionStamp is not null && session.CorrectionStamp == SessionStamp);
        }
        catch (AuthorizationException)
        {
            return false;
        }
    }

    public static ProfilePrintPreviewFrame Capture(
        StudentProfilePrintRequest request,
        IActorProvider? actorProvider,
        ISchoolYearProvider? schoolYears,
        string? activeSessionYear = null)
    {
        FrozenPrintContent frozen = IssuanceFreeze.Capture(request);
        AcademicGradingSnapshot? profileSnapshot = request.Profile is null || frozen.IsBlank
            ? null
            : AcademicGradingSnapshot.FromProfile(request.Profile, frozen.DocumentSchoolYear, string.Empty, blank: false);
        ProfilePrintPreviewFrame frame = FromFrozen(frozen, actorProvider, schoolYears, activeSessionYear, profileSnapshot);
        string? contentError = ValidateAcademicContent(frame);
        if (contentError is not null)
        {
            throw new InvalidOperationException(contentError);
        }
        return frame;
    }

    internal static ProfilePrintPreviewFrame FromFrozen(
        FrozenPrintContent frozen,
        IActorProvider? actorProvider,
        ISchoolYearProvider? schoolYears,
        string? activeSessionYear = null,
        AcademicGradingSnapshot? profileSnapshot = null)
    {
        ArgumentNullException.ThrowIfNull(frozen);

        ActorContext? current = actorProvider?.Current;
        if (current is not null)
        {
            AccessPolicy.Require(current, Capability.PageView("student-profile-prototype"));
        }

        string userId = current?.UserId.ToString(CultureInfo.InvariantCulture) ?? "0";
        string username = current?.Username ?? "system";
        HashSet<string> roles = current?.Roles is not null
            ? new HashSet<string>(current.Roles, StringComparer.Ordinal)
            : [];
        string? cycleCode = current?.CycleCode;

        CorrectionSessionStamp? stamp = (actorProvider as ICorrectionSession)?.CorrectionStamp;
        string? sessionYear = activeSessionYear ?? stamp?.SelectedYear;

        AcademicGradingSnapshot? snapshot = null;
        string? snapshotJson = null;
        string? snapshotHash = null;

        if (!frozen.IsBlank)
        {
            // Prefer the policy snapshot built from the live DTO (rule identity, dates,
            // algorithm) but reconcile its frozen headers with the frozen content so
            // later mutations cannot alter rule identity, averages or provenance.
            snapshot = profileSnapshot is not null
                ? ReconcileWithFrozen(profileSnapshot, frozen, cycleCode ?? string.Empty)
                : BuildSnapshotFromFrozen(frozen, cycleCode ?? string.Empty);
            (snapshotJson, snapshotHash) = AcademicGradingSnapshot.SerializeAndHash(snapshot);
        }

        return new ProfilePrintPreviewFrame(
            ActorUserId: userId,
            ActorUsername: username,
            ActorRoles: roles,
            ActorCycleCode: cycleCode,
            SessionSchoolYear: sessionYear,
            SessionStamp: stamp,
            StudentCode: frozen.StudentCode,
            StudentId: frozen.StudentId,
            StudentName: frozen.FullName,
            DocumentSchoolYear: frozen.DocumentSchoolYear,
            IsBlank: frozen.IsBlank,
            AcademicSnapshot: snapshot,
            GradingSnapshotJson: snapshotJson,
            GradingSnapshotHash: snapshotHash,
            Frozen: frozen,
            PreviewToken: frozen.PreviewToken,
            PreviewExpiresAtUtc: frozen.PreviewExpiresAtUtc);
    }

    private static AcademicGradingSnapshot BuildSnapshotFromFrozen(FrozenPrintContent frozen, string cycleCode)
    {
        var sorted = new SortedDictionary<string, double>(
            frozen.SubjectAverages.ToDictionary(k => k.Key, v => v.Value),
            StringComparer.Ordinal);
        return new AcademicGradingSnapshot(
            DocumentSchoolYear: frozen.DocumentSchoolYear,
            DataSchoolYear: frozen.DataSchoolYear ?? frozen.DocumentSchoolYear,
            CycleCode: cycleCode,
            StudentCode: frozen.StudentCode,
            StudentName: frozen.FullName,
            RuleSetId: null,
            RuleRevision: null,
            Algorithm: null,
            ReferenceDate: null,
            ReferenceDateSource: null,
            ReferenceDateLabel: frozen.ReferenceDateLabel,
            GeneralAverage: frozen.General,
            Term1Average: frozen.Term1,
            Term2Average: frozen.Term2,
            SubjectCount: frozen.SubjectCount,
            SubjectAverages: sorted,
            PassingText: frozen.PassingText,
            Mention: frozen.Mention,
            IsBlank: false,
            IsLegacy: frozen.IsLegacy,
            Incomplete: frozen.Incomplete,
            OfficialExportBlocked: true,
            MetadataStatus: null,
            MetadataCode: null,
            StudentId: frozen.StudentId,
            IsProvisional: frozen.Incomplete);
    }

    private static AcademicGradingSnapshot ReconcileWithFrozen(
        AcademicGradingSnapshot profileSnapshot,
        FrozenPrintContent frozen,
        string cycleCode)
    {
        var sorted = new SortedDictionary<string, double>(
            frozen.SubjectAverages.ToDictionary(k => k.Key, v => v.Value),
            StringComparer.Ordinal);
        return profileSnapshot with
        {
            DocumentSchoolYear = frozen.DocumentSchoolYear,
            DataSchoolYear = frozen.DataSchoolYear ?? profileSnapshot.DataSchoolYear,
            CycleCode = cycleCode,
            StudentCode = frozen.StudentCode,
            StudentName = frozen.FullName,
            ReferenceDateLabel = frozen.ReferenceDateLabel ?? profileSnapshot.ReferenceDateLabel,
            GeneralAverage = frozen.General,
            Term1Average = frozen.Term1,
            Term2Average = frozen.Term2,
            SubjectCount = frozen.SubjectCount,
            SubjectAverages = sorted,
            PassingText = frozen.PassingText,
            Mention = frozen.Mention,
            IsLegacy = frozen.IsLegacy,
            Incomplete = frozen.Incomplete,
            StudentId = frozen.StudentId,
            IsProvisional = frozen.Incomplete,
        };
    }

    internal static string? ValidateAcademicContent(ProfilePrintPreviewFrame frame)
    {
        if (frame.IsBlank)
        {
            return frame.Frozen?.IsBlank == true
                ? null
                : "حالة المستند الفارغ لا تطابق محتوى المعاينة الملتقطة.";
        }

        FrozenPrintContent? frozen = frame.Frozen;
        AcademicGradingSnapshot? snapshot = frame.AcademicSnapshot;
        if (frozen is null || snapshot is null)
        {
            return "لا تتوفر معاينة أكاديمية ثابتة صالحة للإصدار.";
        }
        if (!HasRequiredAcademicIdentity(frozen))
        {
            return "بيانات التلميذ أو السنة الدراسية غير مكتملة؛ تم إيقاف المعاينة.";
        }
        if (!HasMatchingSchoolYear(frozen))
        {
            return "السنة الدراسية المعروضة لا تطابق سنة بيانات التلميذ؛ تم إيقاف المعاينة.";
        }
        if (!HasMatchingCycle(frame, frozen))
        {
            return "السلك التعليمي للتلميذ لا يطابق سياق المستخدم؛ تم إيقاف المعاينة.";
        }
        if (!SnapshotMatchesFrozen(frame, frozen, snapshot))
        {
            return "محتوى المعاينة لا يطابق بيانات التلميذ الملتقطة؛ تم إيقاف الإصدار.";
        }

        if (!SnapshotFingerprintMatches(frame, snapshot))
        {
            return "بصمة بيانات المعاينة غير مطابقة؛ تم إيقاف الإصدار.";
        }
        return null;
    }

    private static bool HasRequiredAcademicIdentity(FrozenPrintContent frozen) =>
        !string.IsNullOrWhiteSpace(frozen.StudentCode)
        && !string.IsNullOrWhiteSpace(frozen.DocumentSchoolYear)
        && !string.IsNullOrWhiteSpace(frozen.DataSchoolYear);

    private static bool HasMatchingSchoolYear(FrozenPrintContent frozen) =>
        string.Equals(frozen.DocumentSchoolYear, frozen.DataSchoolYear, StringComparison.Ordinal);

    private static bool HasMatchingCycle(ProfilePrintPreviewFrame frame, FrozenPrintContent frozen) =>
        !string.IsNullOrWhiteSpace(frame.ActorCycleCode)
        && string.Equals(frozen.StudentCycleCode, frame.ActorCycleCode, StringComparison.Ordinal);

    private static bool SnapshotMatchesFrozen(
        ProfilePrintPreviewFrame frame,
        FrozenPrintContent frozen,
        AcademicGradingSnapshot snapshot) =>
        frame.StudentCode == frozen.StudentCode
        && frame.StudentId == frozen.StudentId
        && frame.StudentName == frozen.FullName
        && frame.DocumentSchoolYear == frozen.DocumentSchoolYear
        && snapshot.StudentCode == frozen.StudentCode
        && snapshot.StudentId == frozen.StudentId
        && snapshot.StudentName == frozen.FullName
        && snapshot.DocumentSchoolYear == frozen.DocumentSchoolYear
        && snapshot.DataSchoolYear == frozen.DataSchoolYear
        && snapshot.CycleCode == frame.ActorCycleCode
        && snapshot.GeneralAverage == frozen.General
        && snapshot.Term1Average == frozen.Term1
        && snapshot.Term2Average == frozen.Term2
        && snapshot.ReferenceDateLabel == frozen.ReferenceDateLabel
        && snapshot.PassingText == frozen.PassingText
        && snapshot.Mention == frozen.Mention
        && snapshot.SubjectCount == frozen.SubjectCount
        && snapshot.IsLegacy == frozen.IsLegacy
        && snapshot.Incomplete == frozen.Incomplete
        && snapshot.IsProvisional == frozen.Incomplete
        && !snapshot.IsBlank
        && snapshot.SubjectAverages.OrderBy(x => x.Key, StringComparer.Ordinal)
            .SequenceEqual(frozen.SubjectAverages.OrderBy(x => x.Key, StringComparer.Ordinal));

    private static bool SnapshotFingerprintMatches(ProfilePrintPreviewFrame frame, AcademicGradingSnapshot snapshot)
    {
        (string json, string hash) = AcademicGradingSnapshot.SerializeAndHash(snapshot);
        return string.Equals(json, frame.GradingSnapshotJson, StringComparison.Ordinal)
            && string.Equals(hash, frame.GradingSnapshotHash, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record ProfilePrintSubmissionResult(
    bool SubmittedToPrinter,
    CalculationIssuanceRecord? Issuance,
    string? ErrorMessage,
    bool PostSubmitDbFailure = false);

public interface IStudentProfilePrintCoordinator
{
    Task<ProfilePrintSubmissionResult> ExecutePrintSubmissionAsync(
        FlowDocument document,
        StudentProfilePrintRequest request,
        ProfilePrintContext capturedContext,
        CancellationToken ct = default);

    Task<ProfilePrintSubmissionResult> ExecutePrintSubmissionAsync(
        FlowDocument document,
        StudentProfilePrintRequest request,
        ProfilePrintPreviewFrame frame,
        CancellationToken ct = default);
}

public interface IAuthenticatedCalculationIssuanceStore
{
    Task<CalculationIssuanceRecord> AuthorizedPrepareAsync(
        CalculationIssuanceRecord record,
        string previewToken,
        ActorContext? actor,
        CancellationToken ct = default);
}

public sealed class StudentProfilePrintCoordinator : IStudentProfilePrintCoordinator
{
    private const string RefreshPreviewMessage =
        "تعذر استخدام معاينة الحساب الحالية؛ يرجى تحديث المعاينة وإعادة فتحها قبل الطباعة.";

    private readonly ICalculationIssuanceStore _issuanceStore;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly IProfilePrinterAdapter _printerAdapter;
    private readonly ICommandErrorSink _errors;
    private readonly TimeProvider _clock;

    public StudentProfilePrintCoordinator(
        ICalculationIssuanceStore issuanceStore,
        IActorProvider actor,
        IProfilePrinterAdapter printerAdapter,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(issuanceStore);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(printerAdapter);
        ArgumentNullException.ThrowIfNull(errors);

        _issuanceStore = issuanceStore;
        _actor = actor;
        _printerAdapter = printerAdapter;
        _errors = errors;
        _schoolYears = schoolYears;
        _clock = clock ?? TimeProvider.System;
    }

    public Task<ProfilePrintSubmissionResult> ExecutePrintSubmissionAsync(
        FlowDocument document,
        StudentProfilePrintRequest request,
        ProfilePrintContext capturedContext,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(capturedContext);

        FrozenPrintContent frozen = IssuanceFreeze.Capture(request);
        if (!string.Equals(capturedContext.StudentCode, frozen.StudentCode, StringComparison.Ordinal))
        {
            return Task.FromResult(new ProfilePrintSubmissionResult(
                SubmittedToPrinter: false,
                Issuance: null,
                ErrorMessage: "سياق الطباعة لا يطابق التلميذ المعروض؛ تم إلغاء الطباعة لحماية البيانات."));
        }

        if (!string.Equals(capturedContext.ActorUserId, _actor.Current?.UserId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            return Task.FromResult(new ProfilePrintSubmissionResult(
                SubmittedToPrinter: false,
                Issuance: null,
                ErrorMessage: "تغير المستخدم أثناء المعاينة؛ تم إلغاء الطباعة لحماية البيانات."));
        }

        if (!string.Equals(capturedContext.ActorCycleCode, _actor.Current?.CycleCode, StringComparison.Ordinal))
        {
            return Task.FromResult(new ProfilePrintSubmissionResult(
                SubmittedToPrinter: false,
                Issuance: null,
                ErrorMessage: "تغير السلك التعليمي أثناء المعاينة؛ تم إلغاء الطباعة لحماية البيانات."));
        }

        AcademicGradingSnapshot? profileSnapshot = request.Profile is null || frozen.IsBlank
            ? null
            : AcademicGradingSnapshot.FromProfile(request.Profile, request.SchoolYear, capturedContext.ActorCycleCode ?? string.Empty, blank: false);

        // Never stamp a fresh session here: the legacy context carries no generation
        // evidence, so validation must not be bypassed by fabricating it. A null
        // SessionStamp means the caller is validated against actor/role/cycle only,
        // and submission is still refused when the current actor has drifted.
        var frame = ProfilePrintPreviewFrame.FromFrozen(
            frozen,
            _actor,
            _schoolYears,
            capturedContext.SessionSchoolYear,
            profileSnapshot);

        // Preserve the legacy caller's identity for the record while refusing drift.
        frame = frame with
        {
            ActorUserId = capturedContext.ActorUserId,
            SessionSchoolYear = capturedContext.SessionSchoolYear,
            SessionStamp = null,
        };

        return ExecutePrintSubmissionAsync(document, request, frame, ct);
    }

    public async Task<ProfilePrintSubmissionResult> ExecutePrintSubmissionAsync(
        FlowDocument document,
        StudentProfilePrintRequest request,
        ProfilePrintPreviewFrame frame,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(frame);

        // 1. Initial pre-submission revalidation
        // The frozen frame is the sole source of truth for what may be submitted.
        // When a frame was captured from frozen content, the live request must
        // still reference the same student; a swapped request is refused.
        if (frame.Frozen is not null
            && !string.Equals(request.Profile?.Student?.Code ?? frame.StudentCode, frame.StudentCode, StringComparison.Ordinal))
        {
            return new ProfilePrintSubmissionResult(
                SubmittedToPrinter: false,
                Issuance: null,
                ErrorMessage: "المستند المعروض لا يطابق التلميذ الملتقط في المعاينة؛ تم إلغاء الطباعة لحماية البيانات.");
        }

        string? contentError = ProfilePrintPreviewFrame.ValidateAcademicContent(frame);
        if (contentError is not null)
        {
            return new ProfilePrintSubmissionResult(false, null, contentError);
        }
        string? preError = await ValidateContextAsync(frame, ct).ConfigureAwait(true);
        if (preError is not null)
        {
            return new ProfilePrintSubmissionResult(
                SubmittedToPrinter: false,
                Issuance: null,
                ErrorMessage: preError);
        }
        if (!ReferenceEquals(document.Tag, frame.Frozen))
        {
            return new ProfilePrintSubmissionResult(
                false,
                null,
                "المستند المعروض لا يطابق محتوى المعاينة الملتقطة؛ أعد فتح المعاينة قبل الطباعة.");
        }

        // 2. Blank template handling
        if (frame.IsBlank)
        {
            // Explicit lifetime recheck before opening the native dialog;
            // no durable record exists on the blank path.
            if (ct.IsCancellationRequested)
            {
                return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: null, ErrorMessage: "تم إلغاء عملية الطباعة.");
            }

            PrintDialogResult blankDialogResult = _printerAdapter.ShowPrintDialog();
            if (!blankDialogResult.Confirmed)
            {
                return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: null, ErrorMessage: "تم إلغاء نافذة الطباعة.");
            }

            // Post-dialog revalidation on blank path
            string? blankPostDialogError = await ValidateContextAsync(frame, ct).ConfigureAwait(true);
            if (blankPostDialogError is not null)
            {
                return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: null, ErrorMessage: blankPostDialogError);
            }

            try
            {
                _printerAdapter.PrintDocument(document, "بطاقة تتبع فارغة", blankDialogResult);
                return new ProfilePrintSubmissionResult(SubmittedToPrinter: true, Issuance: null, ErrorMessage: null);
            }
            catch (Exception failure)
            {
                return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: null, ErrorMessage: SafeFailureMessage(failure));
            }
        }

        // 3. Prepare durable issuance record from frozen preview snapshot
        if (_issuanceStore is IAuthenticatedCalculationIssuanceStore)
        {
            string? previewError = ValidateAuthenticatedPreview(frame);
            if (previewError is not null)
            {
                return new ProfilePrintSubmissionResult(false, null, previewError);
            }
        }

        string cycleCode = frame.ActorCycleCode ?? string.Empty;
        string docYear = frame.DocumentSchoolYear;
        string issuanceKey = $"ISS-{docYear.Replace('/', '-')}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
        DateTime preparedAt = _clock.GetUtcNow().UtcDateTime;

        CalculationIssuanceRecord record = new()
        {
            IssuanceKey = issuanceKey,
            DocumentSchoolYear = docYear,
            DataSchoolYear = frame.AcademicSnapshot?.DataSchoolYear ?? docYear,
            CycleCode = cycleCode,
            StudentCode = frame.StudentCode,
            StudentId = frame.StudentId,
            StudentName = frame.StudentName ?? frame.AcademicSnapshot?.StudentName,
            RuleSetId = frame.AcademicSnapshot?.RuleSetId,
            RuleRevision = frame.AcademicSnapshot?.RuleRevision,
            Algorithm = frame.AcademicSnapshot?.Algorithm,
            ReferenceDate = frame.AcademicSnapshot?.ReferenceDate is { } referenceDate
                ? DateOnly.ParseExact(referenceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture)
                : null,
            ReferenceDateSource = frame.AcademicSnapshot?.ReferenceDateSource,
            ReferenceDateLabel = frame.AcademicSnapshot?.ReferenceDateLabel,
            Status = CalculationIssuanceStatus.Prepared,
            IsBlank = false,
            IsLegacy = frame.AcademicSnapshot?.IsLegacy ?? false,
            IsProvisional = frame.AcademicSnapshot?.Incomplete ?? false,
            GeneralAverage = frame.AcademicSnapshot?.GeneralAverage,
            Term1Average = frame.AcademicSnapshot?.Term1Average,
            Term2Average = frame.AcademicSnapshot?.Term2Average,
            PassingText = frame.AcademicSnapshot?.PassingText,
            Mention = frame.AcademicSnapshot?.Mention,
            GradingSnapshotJson = frame.GradingSnapshotJson
                ?? throw new InvalidOperationException("The print preview has no academic snapshot."),
            GradingSnapshotHash = frame.GradingSnapshotHash
                ?? throw new InvalidOperationException("The print preview has no academic snapshot hash."),
            ActorUserId = frame.ActorUserId,
            ActorName = frame.ActorUsername,
            PreparedAt = preparedAt,
        };

        // 4. Persist preparation BEFORE invoking printer adapter. If DB preparation fails, do NOT submit.
        CalculationIssuanceRecord prepared;
        try
        {
            // The coordinator also enforces the actor cycle boundary so a role or
            // cycle drift between frame capture and preparation cannot persist an
            // issuance for an unauthorized cycle.
            prepared = _issuanceStore is IAuthenticatedCalculationIssuanceStore authenticated
                ? await authenticated.AuthorizedPrepareAsync(
                    record,
                    frame.PreviewToken!,
                    _actor.Current,
                    ct).ConfigureAwait(true)
                : await _issuanceStore.AuthorizedPrepareAsync(record, _actor.Current, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException cancelled)
        {
            // Classify through the real sink (Cancelled yields no user text), then
            // keep the stable cancelled copy: the preparation attempt was
            // cancelled before any spool handoff and must not be reported as a
            // generic failure.
            _errors.Describe(cancelled);
            CalculationIssuanceRecord? uncertainPreparation = null;
            try
            {
                uncertainPreparation = await _issuanceStore.AuthorizedGetByKeyAsync(
                    issuanceKey, _actor.Current, cycleCode, CancellationToken.None).ConfigureAwait(true);
            }
            catch (Exception lookupFailure)
            {
                return new ProfilePrintSubmissionResult(
                    false,
                    null,
                    $"أُلغيت عملية حفظ التجهيز قبل إرسال المستند. تعذر التحقق مما إذا كان سجل التجهيز قد حُفظ: {SafeFailureMessage(lookupFailure)}");
            }
            if (uncertainPreparation is not null)
            {
                string? cleanupError = await TryMarkCancelledAsync(uncertainPreparation.Id).ConfigureAwait(true);
                string cleanupMessage = cleanupError is null
                    ? "سُجل التجهيز ثم أُلغي قبل إرسال المستند."
                    : $"سُجل التجهيز ثم أُلغي قبل إرسال المستند، لكن تعذر تحديث حالته: {cleanupError}";
                return new ProfilePrintSubmissionResult(false, uncertainPreparation, cleanupMessage);
            }
            return new ProfilePrintSubmissionResult(false, null, "أُلغيت عملية حفظ التجهيز؛ لم يُرسل المستند إلى الطابعة.");
        }
        catch (Exception failure)
        {
            if (failure is Pencil2ApiException apiFailure
                && IsPreviewRefreshError(apiFailure.ErrorCode))
            {
                return new ProfilePrintSubmissionResult(false, null, RefreshPreviewMessage);
            }

            return new ProfilePrintSubmissionResult(
                SubmittedToPrinter: false,
                Issuance: null,
                ErrorMessage: $"فشل حفظ تجهيز سجل الإصدار في قاعدة البيانات: {SafeFailureMessage(failure)}");
        }

        // 5. Post-preparation revalidation
        string? postPrepareError = await ValidateContextAsync(frame, ct).ConfigureAwait(true);
        if (postPrepareError is not null)
        {
            string? cleanupError = await TryMarkCancelledAsync(prepared.Id).ConfigureAwait(true);
            string message = cleanupError is null ? postPrepareError : $"{postPrepareError} (تعذر تحديث سجل التجهيز: {cleanupError})";
            return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: prepared, ErrorMessage: message);
        }

        // 6. Invoke external printer dialog
        // Explicit lifetime recheck immediately before opening the native
        // dialog: a preview closed after preparation must never show a dialog.
        if (ct.IsCancellationRequested)
        {
            string? cleanupError = await TryMarkCancelledAsync(prepared.Id).ConfigureAwait(true);
            string message = cleanupError is null
                ? "تم إلغاء عملية الطباعة."
                : $"تم إلغاء عملية الطباعة. (تعذر تحديث سجل التجهيز: {cleanupError})";
            return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: prepared, ErrorMessage: message);
        }

        PrintDialogResult dialogResult;
        try
        {
            dialogResult = _printerAdapter.ShowPrintDialog();
        }
        catch (Exception failure)
        {
            string safeFailure = SafeFailureMessage(failure);
            string? cleanupError = await TryMarkFailedAsync(prepared.Id, $"فشل فتح نافذة الطباعة: {safeFailure}").ConfigureAwait(true);
            string message = cleanupError is null ? safeFailure : $"{safeFailure} (تعذر تحديث سجل التجهيز: {cleanupError})";
            return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: prepared, ErrorMessage: message);
        }

        // If user cancelled print dialog, record cancellation
        if (!dialogResult.Confirmed)
        {
            string? cleanupError = await TryMarkCancelledAsync(prepared.Id).ConfigureAwait(true);
            string message = cleanupError is null ? "تم إلغاء نافذة الطباعة." : $"تم إلغاء نافذة الطباعة. (تعذر تحديث سجل التجهيز: {cleanupError})";
            return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: prepared, ErrorMessage: message);
        }

        // 7. Post-dialog revalidation (dialog message loop may have permitted user/context changes).
        // This is the mandatory recheck before the external handoff: it first
        // observes the caller/lifetime token, then every session and approval
        // condition, so a preview closed inside or behind the dialog never spools.
        string? postDialogError = await ValidateContextAsync(frame, ct).ConfigureAwait(true);
        if (postDialogError is not null)
        {
            string? cleanupError = await TryMarkCancelledAsync(prepared.Id).ConfigureAwait(true);
            string message = cleanupError is null ? postDialogError : $"{postDialogError} (تعذر تحديث سجل التجهيز: {cleanupError})";
            return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: prepared, ErrorMessage: message);
        }

        // 8. Inject the prepared issuance key into the FlowDocument only now,
        // after every failure/cancellation path above has been cleared. The
        // submitted document therefore carries exactly the record that was prepared.
        StudentProfilePrintService.ApplyIssuanceKeyToDocument(document, prepared.IssuanceKey);

        // 9. Submit to OS printer spooler
        try
        {
            _printerAdapter.PrintDocument(document, "الملف التربوي للتلميذ", dialogResult);
        }
        catch (Exception failure)
        {
            string safeFailure = SafeFailureMessage(failure);
            string? cleanupError = await TryMarkFailedAsync(prepared.Id, $"فشل إرسال المستند إلى الطابعة: {safeFailure}").ConfigureAwait(true);
            string message = cleanupError is null ? safeFailure : $"{safeFailure} (تعذر تحديث سجل التجهيز: {cleanupError})";
            return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: prepared, ErrorMessage: message);
        }

        // 10. Mark submitted only on actual API success.
        // The external handoff already succeeded, so finalization must not be
        // cancelled by the preview or caller lifetime token, which only guarded
        // the pre-handoff work above. A cancelled token here would leave a
        // spooled document recorded as merely Prepared. Genuine database
        // failures are still reported honestly as PostSubmitDbFailure.
        try
        {
            CalculationIssuanceRecord submitted = await _issuanceStore
                .AuthorizedMarkSubmittedAsync(
                    prepared.Id,
                    dialogResult.Destination,
                    _actor.Current,
                    CancellationToken.None)
                .ConfigureAwait(true);
            return new ProfilePrintSubmissionResult(
                SubmittedToPrinter: true,
                Issuance: submitted,
                ErrorMessage: null);
        }
        catch (Exception failure)
        {
            return new ProfilePrintSubmissionResult(
                SubmittedToPrinter: true,
                Issuance: prepared,
                ErrorMessage: $"وصل المستند إلى قائمة انتظار الطباعة، لكن تعذر تأكيد حالة الإرسال في قاعدة البيانات: {SafeFailureMessage(failure)}",
                PostSubmitDbFailure: true);
        }
    }

    /// <summary>
    /// D-RF11/D-EH7: forward the full exception to the real sink for
    /// classification and logging; only its safe localized text (or reference)
    /// reaches a user-facing result or a stored failure reason.
    /// </summary>
    private string SafeFailureMessage(Exception failure)
    {
        UserError presented = _errors.Describe(failure);
        return string.IsNullOrWhiteSpace(presented.Message) ? "تعذر إتمام الطباعة." : presented.Message;
    }

    private async Task<string?> TryMarkCancelledAsync(int id)
    {
        try
        {
            await _issuanceStore.AuthorizedMarkCancelledAsync(id, _actor.Current, CancellationToken.None).ConfigureAwait(true);
            return null;
        }
        catch (Exception failure)
        {
            return SafeFailureMessage(failure);
        }
    }

    private async Task<string?> TryMarkFailedAsync(int id, string reason)
    {
        try
        {
            await _issuanceStore.AuthorizedMarkFailedAsync(id, reason, _actor.Current, CancellationToken.None).ConfigureAwait(true);
            return null;
        }
        catch (Exception failure)
        {
            return SafeFailureMessage(failure);
        }
    }

    private async Task<string?> ValidateContextAsync(ProfilePrintPreviewFrame frame, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return "تم إلغاء عملية الطباعة.";
        }

        ActorContext? current;
        try
        {
            current = _actor.Current;
        }
        catch (AuthorizationException)
        {
            return "انتهت الجلسة؛ يرجى فتح معاينة جديدة بعد تسجيل الدخول.";
        }
        if (current is null)
        {
            return "سياق المستخدم غير متاح.";
        }

        string currentUserId = current.UserId.ToString(CultureInfo.InvariantCulture);
        if (!string.Equals(frame.ActorUserId, currentUserId, StringComparison.Ordinal))
        {
            return "تغير المستخدم أثناء المعاينة؛ تم إلغاء الطباعة لحماية البيانات.";
        }

        if (!string.Equals(frame.ActorCycleCode, current.CycleCode, StringComparison.Ordinal))
        {
            return "تغير السلك التعليمي أثناء المعاينة؛ تم إلغاء الطباعة لحماية البيانات.";
        }

        if (current.Roles is null || !frame.ActorRoles.SetEquals(current.Roles))
        {
            return "تغيرت صلاحيات المستخدم أثناء المعاينة؛ تم إلغاء الطباعة لحماية البيانات.";
        }

        if (!AccessPolicy.IsAllowed(current, Capability.PageView("student-profile-prototype")))
        {
            return "المستخدم الحالي غير مخول بطباعة الملف التربوي.";
        }

        if (_schoolYears is not null)
        {
            string? activeYear;
            try
            {
                activeYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return "تم إلغاء عملية الطباعة أثناء التحقق من السنة الدراسية.";
            }
            if (!string.IsNullOrWhiteSpace(frame.SessionSchoolYear)
                && !string.IsNullOrWhiteSpace(activeYear)
                && !string.Equals(frame.SessionSchoolYear, activeYear, StringComparison.Ordinal))
            {
                return "تغيرت سنة الجلسة أثناء المعاينة؛ تم إلغاء الطباعة لحماية البيانات.";
            }
        }

        if (_actor is ICorrectionSession correctionSession)
        {
            CorrectionSessionStamp currentStamp = correctionSession.CorrectionStamp;
            if (frame.SessionStamp is not null)
            {
                if (currentStamp.LoginGeneration != frame.SessionStamp.LoginGeneration)
                {
                    return "تم تسجيل الدخول بحساب جديد؛ تم إلغاء معاينة الطباعة السابقة.";
                }

                if (currentStamp.ContextGeneration != frame.SessionStamp.ContextGeneration)
                {
                    return "تغير سياق الجلسة أثناء المعاينة؛ تم إلغاء الطباعة لحماية البيانات.";
                }

                if (!string.Equals(currentStamp.SelectedYear, frame.SessionStamp.SelectedYear, StringComparison.Ordinal))
                {
                    return "تغيرت السنة الدراسية المختارة في الجلسة؛ تم إلغاء الطباعة.";
                }
            }
        }

        return frame.MatchesCurrent(_actor) ? null
            : "تغير سياق الجلسة أو غاب مرجعها؛ يرجى فتح معاينة جديدة.";
    }

    private string? ValidateAuthenticatedPreview(ProfilePrintPreviewFrame frame)
    {
        if (string.IsNullOrWhiteSpace(frame.PreviewToken)
            || frame.PreviewExpiresAtUtc is not { } expiresAtUtc
            || expiresAtUtc.ToUniversalTime() <= _clock.GetUtcNow())
        {
            return RefreshPreviewMessage;
        }

        return null;
    }

    private static bool IsPreviewRefreshError(string? code) =>
        string.Equals(code, "CALCULATION_PREVIEW_EXPIRED", StringComparison.OrdinalIgnoreCase)
        || string.Equals(code, "CALCULATION_PREVIEW_MISMATCH", StringComparison.OrdinalIgnoreCase)
        || string.Equals(code, "CALCULATION_PREVIEW_REQUIRED", StringComparison.OrdinalIgnoreCase);
}
