using System.Globalization;
using System.Windows.Documents;
using Pencil2.Application.Auth;
using Pencil2.Application.Issuance;
using Pencil2.Application.Students;
using Pencil2.Domain.Issuance;

namespace Pencil2.App.StudentProfile;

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
    string? GradingSnapshotHash)
{
    public static ProfilePrintPreviewFrame Capture(
        StudentProfilePrintRequest request,
        IActorProvider? actorProvider,
        ISchoolYearProvider? schoolYears,
        string? activeSessionYear = null)
    {
        ArgumentNullException.ThrowIfNull(request);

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

        string studentCode = request.Profile?.Student?.Code ?? string.Empty;
        int? studentId = (int?)request.Profile?.Student?.Id;
        string? studentName = request.Profile?.Student?.FullName;
        string docYear = request.SchoolYear;
        bool isBlank = request.Blank;

        AcademicGradingSnapshot? snapshot = null;
        string? snapshotJson = null;
        string? snapshotHash = null;

        if (!isBlank)
        {
            snapshot = AcademicGradingSnapshot.FromProfile(request.Profile, docYear, cycleCode ?? string.Empty, blank: false);
            (snapshotJson, snapshotHash) = AcademicGradingSnapshot.SerializeAndHash(snapshot);
        }

        return new ProfilePrintPreviewFrame(
            ActorUserId: userId,
            ActorUsername: username,
            ActorRoles: roles,
            ActorCycleCode: cycleCode,
            SessionSchoolYear: sessionYear,
            SessionStamp: stamp,
            StudentCode: studentCode,
            StudentId: studentId,
            StudentName: studentName,
            DocumentSchoolYear: docYear,
            IsBlank: isBlank,
            AcademicSnapshot: snapshot,
            GradingSnapshotJson: snapshotJson,
            GradingSnapshotHash: snapshotHash);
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

public sealed class StudentProfilePrintCoordinator : IStudentProfilePrintCoordinator
{
    private readonly ICalculationIssuanceStore _issuanceStore;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly IProfilePrinterAdapter _printerAdapter;
    private readonly TimeProvider _clock;

    public StudentProfilePrintCoordinator(
        ICalculationIssuanceStore issuanceStore,
        IActorProvider actor,
        IProfilePrinterAdapter printerAdapter,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(issuanceStore);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(printerAdapter);

        _issuanceStore = issuanceStore;
        _actor = actor;
        _printerAdapter = printerAdapter;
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

        AcademicGradingSnapshot? snapshot = null;
        string? snapshotJson = null;
        string? snapshotHash = null;
        if (!request.Blank)
        {
            snapshot = AcademicGradingSnapshot.FromProfile(request.Profile, request.SchoolYear, capturedContext.ActorCycleCode ?? string.Empty, blank: false);
            (snapshotJson, snapshotHash) = AcademicGradingSnapshot.SerializeAndHash(snapshot);
        }

        HashSet<string> roles = _actor.Current?.Roles is not null
            ? new HashSet<string>(_actor.Current.Roles, StringComparer.Ordinal)
            : [];

        var frame = new ProfilePrintPreviewFrame(
            ActorUserId: capturedContext.ActorUserId,
            ActorUsername: _actor.Current?.Username ?? string.Empty,
            ActorRoles: roles,
            ActorCycleCode: capturedContext.ActorCycleCode,
            SessionSchoolYear: capturedContext.SessionSchoolYear,
            SessionStamp: (_actor as ICorrectionSession)?.CorrectionStamp,
            StudentCode: capturedContext.StudentCode,
            StudentId: (int?)request.Profile?.Student?.Id,
            StudentName: request.Profile?.Student?.FullName,
            DocumentSchoolYear: request.SchoolYear,
            IsBlank: request.Blank,
            AcademicSnapshot: snapshot,
            GradingSnapshotJson: snapshotJson,
            GradingSnapshotHash: snapshotHash);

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
        string? preError = await ValidateContextAsync(frame, ct).ConfigureAwait(true);
        if (preError is not null)
        {
            return new ProfilePrintSubmissionResult(
                SubmittedToPrinter: false,
                Issuance: null,
                ErrorMessage: preError);
        }

        // 2. Blank template handling
        if (frame.IsBlank)
        {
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
            catch (Exception ex)
            {
                return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: null, ErrorMessage: ex.Message);
            }
        }

        // 3. Prepare durable issuance record from frozen preview snapshot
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
            Algorithm = frame.AcademicSnapshot?.Algorithm ?? "standard",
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
            prepared = await _issuanceStore.PrepareAsync(record, ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ProfilePrintSubmissionResult(
                SubmittedToPrinter: false,
                Issuance: null,
                ErrorMessage: $"فشل حفظ تجهيز سجل الإصدار في قاعدة البيانات: {ex.Message}");
        }

        // 5. Inject exactly prepared issuance key into FlowDocument
        StudentProfilePrintService.ApplyIssuanceKeyToDocument(document, prepared.IssuanceKey);

        // 6. Post-preparation revalidation
        string? postPrepareError = await ValidateContextAsync(frame, ct).ConfigureAwait(true);
        if (postPrepareError is not null)
        {
            try { await _issuanceStore.MarkCancelledAsync(prepared.Id, CancellationToken.None).ConfigureAwait(true); } catch { }
            return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: prepared, ErrorMessage: postPrepareError);
        }

        // 7. Invoke external printer dialog
        PrintDialogResult dialogResult;
        try
        {
            dialogResult = _printerAdapter.ShowPrintDialog();
        }
        catch (Exception ex)
        {
            try { await _issuanceStore.MarkFailedAsync(prepared.Id, $"فشل فتح نافذة الطباعة: {ex.Message}", CancellationToken.None).ConfigureAwait(true); } catch { }
            return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: prepared, ErrorMessage: ex.Message);
        }

        // If user cancelled print dialog, record cancellation
        if (!dialogResult.Confirmed)
        {
            try { await _issuanceStore.MarkCancelledAsync(prepared.Id, CancellationToken.None).ConfigureAwait(true); } catch { }
            return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: prepared, ErrorMessage: "تم إلغاء نافذة الطباعة.");
        }

        // 8. Post-dialog revalidation (dialog message loop may have permitted user/context changes)
        string? postDialogError = await ValidateContextAsync(frame, ct).ConfigureAwait(true);
        if (postDialogError is not null)
        {
            try { await _issuanceStore.MarkCancelledAsync(prepared.Id, CancellationToken.None).ConfigureAwait(true); } catch { }
            return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: prepared, ErrorMessage: postDialogError);
        }

        // 9. Submit to OS printer spooler
        try
        {
            _printerAdapter.PrintDocument(document, "الملف التربوي للتلميذ", dialogResult);
        }
        catch (Exception ex)
        {
            try { await _issuanceStore.MarkFailedAsync(prepared.Id, $"فشل إرسال المستند إلى الطابعة: {ex.Message}", CancellationToken.None).ConfigureAwait(true); } catch { }
            return new ProfilePrintSubmissionResult(SubmittedToPrinter: false, Issuance: prepared, ErrorMessage: ex.Message);
        }

        // 10. Mark submitted only on actual API success.
        // Catch all exceptions (including OperationCanceledException) because physical submission succeeded!
        try
        {
            await _issuanceStore.MarkSubmittedAsync(prepared.Id, dialogResult.Destination, ct).ConfigureAwait(true);
            prepared.Status = CalculationIssuanceStatus.Submitted;
            prepared.SubmittedAt = _clock.GetUtcNow().UtcDateTime;
            prepared.Destination = dialogResult.Destination;
            return new ProfilePrintSubmissionResult(SubmittedToPrinter: true, Issuance: prepared, ErrorMessage: null);
        }
        catch (Exception ex)
        {
            return new ProfilePrintSubmissionResult(
                SubmittedToPrinter: true,
                Issuance: prepared,
                ErrorMessage: $"تم إرسال المستند إلى الطابعة بنجاح، لكن تعذر تسجيل حالة الإرسال في قاعدة البيانات: {ex.Message}",
                PostSubmitDbFailure: true);
        }
    }

    private async Task<string?> ValidateContextAsync(ProfilePrintPreviewFrame frame, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return "تم إلغاء عملية الطباعة.";
        }

        ActorContext? current = _actor.Current;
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
            string? activeYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true);
            if (!string.IsNullOrWhiteSpace(frame.SessionSchoolYear)
                && !string.IsNullOrWhiteSpace(activeYear)
                && !string.Equals(frame.SessionSchoolYear, activeYear, StringComparison.Ordinal))
            {
                return "تغيرت السنة الدراسية النشطة أثناء المعاينة؛ تم إلغاء الطباعة لحماية البيانات.";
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

        return null;
    }
}
