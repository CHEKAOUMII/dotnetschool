using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Default implementation of <see cref="ITimetableSaveService"/>.
/// Owns authorization, cycle binding, academic year guarding,
/// transaction-time revalidation against latest other-cycle occupancy,
/// revision advancement, generation tracking, and mandatory audit logging.
/// </summary>
public sealed class TimetableSaveService : ITimetableSaveService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ITimetableDataStore _dataStore;
    private readonly ITimetableValidator _validator;
    private readonly IAcademicWriteGuard _writeGuard;
    private readonly IActorProvider _actorProvider;
    private readonly ITimetableAuditSink _auditSink;
    private readonly ITimetableGradeSyncParticipantFactory? _gradeSyncParticipantFactory;
    private readonly Action<Exception>? _onUnexpectedFailure;

    public TimetableSaveService(
        IUnitOfWork unitOfWork,
        ITimetableDataStore dataStore,
        ITimetableValidator validator,
        IAcademicWriteGuard writeGuard,
        IActorProvider actorProvider,
        ITimetableAuditSink auditSink,
        ITimetableGradeSyncParticipantFactory? gradeSyncParticipantFactory = null,
        Action<Exception>? onUnexpectedFailure = null)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(dataStore);
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(writeGuard);
        ArgumentNullException.ThrowIfNull(actorProvider);
        ArgumentNullException.ThrowIfNull(auditSink);

        _unitOfWork = unitOfWork;
        _dataStore = dataStore;
        _validator = validator;
        _writeGuard = writeGuard;
        _actorProvider = actorProvider;
        _auditSink = auditSink;
        _gradeSyncParticipantFactory = gradeSyncParticipantFactory;
        _onUnexpectedFailure = onUnexpectedFailure;
    }

    public async Task<TimetableSaveResult> SaveAsync(TimetableSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SchoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.CycleCode);
        ArgumentNullException.ThrowIfNull(request.Document);

        ActorContext actor;
        try
        {
            actor = _actorProvider.Current;
        }
        catch (AuthorizationException)
        {
            // Unexpected provider failures must reach diagnostic handling.
            return TimetableSaveResult.Unauthorized("يجب تسجيل الدخول لحفظ جدول الحصص.");
        }

        if (actor is null)
        {
            return TimetableSaveResult.Unauthorized("تعذر التحقق من هوية المستخدم الحالي لحفظ جدول الحصص.");
        }

        // 1. Enforce Capability.TimetableWrite
        if (!AccessPolicy.IsAllowed(actor, Capability.TimetableWrite))
        {
            return TimetableSaveResult.Unauthorized("ليست لديك صلاحية تعديل وحفظ جدول الحصص.");
        }

        // 2. Enforce cycle binding unless in a bypass role
        bool isBypass = actor.Roles.Any(r =>
            string.Equals(r, Roles.Admin, StringComparison.OrdinalIgnoreCase)
            || string.Equals(r, Roles.Developer, StringComparison.OrdinalIgnoreCase));

        if (!isBypass)
        {
            if (string.IsNullOrWhiteSpace(actor.CycleCode))
            {
                return TimetableSaveResult.Unauthorized("يجب تحديد السلك التعليمي للمستخدم قبل حفظ جدول الحصص.");
            }

            if (!string.Equals(actor.CycleCode.Trim(), request.CycleCode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return TimetableSaveResult.Unauthorized(
                    $"سلك المستخدم '{actor.CycleCode}' لا يطابق السلك المستهدف '{request.CycleCode}'.");
            }
        }

        // 3. Enforce page permission for redistribution if applicable
        bool hasGradeSync = request.GradeSyncIntents is { Count: > 0 };
        if ((request.IsRedistribution || hasGradeSync)
            && !AccessPolicy.IsAllowed(actor, Capability.PageView("timetable-redistribution")))
        {
            return TimetableSaveResult.Unauthorized("ليست لديك صلاحية إعادة توزيع حصص الأساتذة.");
        }

        if (hasGradeSync && _gradeSyncParticipantFactory is null)
        {
            return TimetableSaveResult.GradeReassignmentFailed(
                "خدمة مزامنة النقط غير متاحة حاليًا. لم يتم حفظ التعديلات المعلقة.");
        }

        // 4. Enforce academic write guard for the school year
        try
        {
            await _writeGuard.EnsureWritableAsync(request.SchoolYear, Capability.TimetableWrite, ct).ConfigureAwait(false);
        }
        catch (BusinessRuleException ex) when (string.Equals(ex.Code, AcademicWriteGuardErrorCodes.YearClosed, StringComparison.OrdinalIgnoreCase))
        {
            string closedReason = ResolveClosedYearMessage(ex);
            return TimetableSaveResult.ClosedYear(closedReason);
        }
        catch (AuthorizationException ex)
        {
            string unauthorizedReason = ResolveUnauthorizedMessage(ex);
            return TimetableSaveResult.Unauthorized(unauthorizedReason);
        }

        // 5. In transaction: reload current state, re-validate against other-cycle occupancy, commit, and audit
        try
        {
            return await _unitOfWork.ExecuteAsync(async cancellationToken =>
            {
                var allRows = await _dataStore.ListByYearAsync(request.SchoolYear, cancellationToken).ConfigureAwait(false);
                TimetableDataRow? currentRow = allRows.FirstOrDefault(r =>
                    string.Equals(r.CycleCode, request.CycleCode, StringComparison.OrdinalIgnoreCase));

                // Validate expected revision
                if (request.ExpectedRevision == 0 && currentRow is not null)
                {
                    return TimetableSaveResult.StaleRevision("تم إنشاء جدول حصص لهذه الوجهة في هذه الأثناء. أعد تحميل الجدول ثم حاول مجددًا.");
                }
                if (request.ExpectedRevision is > 0)
                {
                    if (currentRow is null)
                    {
                        return TimetableSaveResult.StaleRevision(
                            $"لم يعد جدول الحصص للسنة '{request.SchoolYear}' والسلك '{request.CycleCode}' موجودًا (المراجعة المتوقعة: {request.ExpectedRevision.Value}). أعد تحميل الصفحة.");
                    }

                    if (currentRow.Revision != request.ExpectedRevision.Value)
                    {
                        return TimetableSaveResult.StaleRevision(
                            $"تعارض في مراجعة جدول الحصص (المتوقعة {request.ExpectedRevision.Value}، الحالية {currentRow.Revision}). أعد تحميل الجدول ثم حاول مجددًا.");
                    }
                }

                // Validate expected generation ID
                if (!string.IsNullOrWhiteSpace(request.ExpectedGenerationId))
                {
                    if (currentRow is null)
                    {
                        return TimetableSaveResult.StaleRevision(
                            $"لم يعد جدول الحصص للسنة '{request.SchoolYear}' والسلك '{request.CycleCode}' موجودًا. أعد تحميل الصفحة.");
                    }

                    if (!string.Equals(currentRow.GenerationId, request.ExpectedGenerationId, StringComparison.Ordinal))
                    {
                        return TimetableSaveResult.StaleRevision(
                            "تم استبدال جدول الحصص بنسخة جديدة في هذه الأثناء. أعد تحميل الجدول ثم حاول مجددًا.");
                    }
                }

                // Reload other-cycle occupancy in the transaction to protect against concurrent cross-cycle bookings
                OtherCycleOccupancy otherCycleOccupancy = OtherCycleOccupancy.FromStoredRows(allRows, request.CycleCode);

                // Baseline document if present
                TimetableDocument? baseline = null;
                if (currentRow is not null)
                {
                    if (string.IsNullOrWhiteSpace(currentRow.DataJson)
                        || !TimetableDocumentCodec.TryDecode(currentRow.DataJson, out baseline, out _))
                    {
                        return TimetableSaveResult.ValidationFailed(new TimetableValidationResult(
                        [
                            new TimetableViolation(TimetableViolationKind.MissingRequiredValue,
                                ViolationSeverity.Blocking, "تعذر قراءة جدول الحصص المحفوظ حاليًا.")
                        ]));
                    }
                }

                if ((request.UpdateSchoolPolicy || request.PolicyJson is not null)
                    && !AccessPolicy.IsAllowed(actor, Capability.RuleEdit))
                {
                    return TimetableSaveResult.Unauthorized("تعديل القواعد المدرسية لجدول الحصص يتطلب صلاحية تعديل القواعد.");
                }
                if (request.PolicyJson is not null && !request.UpdateSchoolPolicy)
                {
                    return TimetableSaveResult.Unauthorized("يجب طلب تعديل القواعد المدرسية بشكل صريح.");
                }

                TimetableValidationPolicy schoolPolicy;
                try
                {
                    schoolPolicy = ReadSchoolPolicy(currentRow?.PolicyJson);
                    if (request.UpdateSchoolPolicy)
                    {
                        schoolPolicy = request.PolicyJson is not null
                            ? ReadSchoolPolicy(request.PolicyJson)
                            : request.Policy ?? schoolPolicy;
                        ValidateSchoolPolicy(schoolPolicy);
                    }
                }
                catch (JsonException)
                {
                    return TimetableSaveResult.ValidationFailed(new TimetableValidationResult(
                    [
                        new TimetableViolation(TimetableViolationKind.MissingRequiredValue,
                            ViolationSeverity.Blocking, "تعذر قراءة القواعد المدرسية لجدول الحصص. راجع القواعد قبل الحفظ."),
                    ]));
                }
                TimetableValidationPolicy effectivePolicy = schoolPolicy with
                {
                    StrictRooms = request.Policy?.StrictRooms ?? schoolPolicy.StrictRooms,
                };

                // Validate candidate document using ITimetableValidator
                TimetableValidationResult validationResult = _validator.Validate(request.Document,
                    new TimetableValidationContext(baseline, otherCycleOccupancy, effectivePolicy,
                        request.BaselineOtherCycles ?? OtherCycleOccupancy.Empty));

                if (!validationResult.IsValid)
                {
                    return TimetableSaveResult.ValidationFailed(validationResult);
                }

                if (hasGradeSync && !GradeIntentsMatchAssignments(baseline, request.Document, request.GradeSyncIntents!))
                {
                    return TimetableSaveResult.GradeReassignmentFailed("لم تعد مراجعة مزامنة النقط مطابقة لإسنادات جدول الحصص الحالية. أعد مراجعة النقط قبل الحفظ.");
                }

                int previousRevision = currentRow?.Revision ?? 0;
                int newRevision = currentRow is null ? 1 : currentRow.Revision + 1;
                string newGenerationId = currentRow is null
                    ? Guid.NewGuid().ToString()
                    : (string.IsNullOrWhiteSpace(currentRow.GenerationId) ? Guid.NewGuid().ToString() : currentRow.GenerationId);

                // Support optional participant hook (e.g. grade synchronization) in the same ambient unit of work
                if (request.Participant is not null || hasGradeSync)
                {
                    var participantContext = new TimetableSaveParticipantContext(
                        request.SchoolYear,
                        request.CycleCode,
                        request.Document,
                        actor,
                        previousRevision > 0 ? previousRevision : null,
                        newRevision,
                        newGenerationId);
                    if (hasGradeSync)
                    {
                        ITimetableSaveParticipant gradeParticipant = _gradeSyncParticipantFactory!.Create(
                            request.SchoolYear, request.CycleCode, request.GradeSyncIntents!);
                        await gradeParticipant.ExecuteAsync(participantContext, cancellationToken).ConfigureAwait(false);
                    }
                    if (request.Participant is not null)
                    {
                        await request.Participant.ExecuteAsync(participantContext, cancellationToken).ConfigureAwait(false);
                    }
                }

                // Commit timetable document, advance revision, maintain generation ID, save PolicyJson
                string encodedJson = TimetableDocumentCodec.Encode(request.Document);
                string policyJson = schoolPolicy.ToJson();

                await _dataStore.UpsertAsync(
                    request.SchoolYear,
                    request.CycleCode,
                    encodedJson,
                    expectedRevision: currentRow?.Revision ?? 0,
                    expectedGenerationId: currentRow?.GenerationId,
                    policyJson: policyJson,
                    newGenerationId: currentRow is null ? newGenerationId : null,
                    ct: cancellationToken).ConfigureAwait(false);

                // Record audit entry in AuditLogEntry; if it throws, rolls back transaction
                try
                {
                    await _auditSink.RecordAsync(
                        actor,
                        request.SchoolYear,
                        request.CycleCode,
                        previousRevision > 0 ? previousRevision : null,
                        newRevision,
                        newGenerationId,
                        request.ChangeSummary,
                        request.Document,
                        isNew: currentRow is null,
                        ct: cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new TimetableAuditRollbackException("Timetable audit recording failed.", ex);
                }

                return TimetableSaveResult.Saved(newRevision, newGenerationId);
            }, ct).ConfigureAwait(false);
        }
        catch (TimetableAuditRollbackException ex)
        {
            Exception root = ex.InnerException ?? ex;
            _onUnexpectedFailure?.Invoke(root);
            return TimetableSaveResult.AuditFailed(
                "تعذر تسجيل أثر التدقيق لحفظ جدول الحصص. لم يتم حفظ التعديلات.",
                root);
        }
        catch (TimetableConcurrencyException ex)
        {
            _onUnexpectedFailure?.Invoke(ex);
            return TimetableSaveResult.ConcurrencyConflict(
                "تم تعديل جدول الحصص أو النقط المرتبطة به في هذه الأثناء. أعد تحميل الصفحة ثم حاول مجددًا.",
                ex);
        }
        catch (AuthorizationException ex)
        {
            string unauthorizedReason = ResolveUnauthorizedMessage(ex);
            return TimetableSaveResult.Unauthorized(unauthorizedReason);
        }
        catch (BusinessRuleException ex) when (string.Equals(ex.Code, AcademicWriteGuardErrorCodes.YearClosed, StringComparison.OrdinalIgnoreCase)
            || string.Equals(ex.Code, AcademicWriteGuardErrorCodes.TermClosed, StringComparison.OrdinalIgnoreCase))
        {
            string closedReason = ResolveClosedYearMessage(ex);
            return TimetableSaveResult.ClosedYear(closedReason);
        }
        catch (GradeReassignmentRollbackException ex)
        {
            Exception root = ex.InnerException ?? ex;
            _onUnexpectedFailure?.Invoke(root);
            return TimetableSaveResult.GradeReassignmentFailed(
                "تعذر تحديث إسناد الأساتذة في مسك النقط المرتبط بجدول الحصص.",
                root);
        }
    }

    private static string ResolveUnauthorizedMessage(AuthorizationException denied)
    {
        if (!string.IsNullOrWhiteSpace(denied.Message) && ContainsArabic(denied.Message))
        {
            return denied.Message;
        }

        return "ليست لديك صلاحية لحفظ جدول الحصص أو مزامنة النقط.";
    }

    private static string ResolveClosedYearMessage(BusinessRuleException closed)
    {
        if (!string.IsNullOrWhiteSpace(closed.Message) && ContainsArabic(closed.Message))
        {
            return closed.Message;
        }

        return string.Equals(closed.Code, AcademicWriteGuardErrorCodes.TermClosed, StringComparison.OrdinalIgnoreCase)
            ? "الفترة الدراسية مغلقة أمام تعديل النقط."
            : "السنة الدراسية أو الفترة مغلقة ولا تقبل التعديل.";
    }

    private static bool ContainsArabic(string text)
    {
        foreach (char c in text)
        {
            if (c is >= '\u0600' and <= '\u06FF')
            {
                return true;
            }
        }

        return false;
    }

    private static bool GradeIntentsMatchAssignments(
        TimetableDocument? baseline, TimetableDocument candidate, IReadOnlyList<TimetableGradeSyncIntent> intents)
    {
        if (baseline is null)
        {
            return false;
        }
        foreach (var intent in intents)
        {
            var affected = baseline.Activities.Where(a =>
                a.StudentGroups.Any(g => string.Equals(g.ClassName, intent.ClassName, StringComparison.OrdinalIgnoreCase))
                && string.Equals(a.Subject.SubjectCode, intent.SubjectCode, StringComparison.OrdinalIgnoreCase)).ToList();
            if (affected.Count == 0 || affected.Any(a =>
                a.StudentGroups.Count != 1
                || (!a.StudentGroups[0].IsWholeClass && (intent.AttributableStudentCodes is null || intent.AttributableStudentCodes.Count == 0))
                || !string.Equals(a.TeacherKey, intent.OldTeacherKey, StringComparison.Ordinal)
                || (intent.OldTeacherId is > 0
                    ? (a.Teacher ?? baseline.ResolveTeacher(a.TeacherKey)).TeacherId != intent.OldTeacherId
                    : !string.Equals((a.Teacher ?? baseline.ResolveTeacher(a.TeacherKey)).GetSafeDisplayName(), intent.OldTeacherName, StringComparison.Ordinal))
                || !candidate.Activities.Any(c => c.Id == a.Id
                    && string.Equals(c.TeacherKey, intent.NewTeacherKey, StringComparison.Ordinal)
                    && c.Teacher?.TeacherId == intent.NewTeacherId
                    && string.Equals(c.Subject.SubjectCode, intent.SubjectCode, StringComparison.OrdinalIgnoreCase)
                    && c.StudentGroups.SequenceEqual(a.StudentGroups))))
            {
                return false;
            }
        }
        return true;
    }

    private static TimetableValidationPolicy ReadSchoolPolicy(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return TimetableValidationPolicy.Default;
        }
        TimetableValidationPolicy policy = JsonSerializer.Deserialize<TimetableValidationPolicy>(
            json, TimetableDocumentCodec.JsonOptions) ?? throw new JsonException("Missing timetable rules.");
        ValidateSchoolPolicy(policy);
        return policy;
    }

    private static void ValidateSchoolPolicy(TimetableValidationPolicy policy)
    {
        if (policy.MaxDailyPeriodsPerClass is < 1 or > 8
            || !Enum.IsDefined(policy.InternalGapSeverity)
            || policy.DuplicateSubjectSeverity is ViolationSeverity.Blocking
            || !Enum.IsDefined(policy.DuplicateSubjectSeverity))
        {
            throw new JsonException("Invalid timetable rule values.");
        }
    }
}

