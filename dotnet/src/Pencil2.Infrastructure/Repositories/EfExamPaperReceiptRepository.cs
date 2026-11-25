using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Domain.Grades;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfExamPaperReceiptRepository : IExamPaperReceiptRepository
{
    private readonly AmbientDbScope _db;
    private readonly IUnitOfWork _unitOfWork;

    public EfExamPaperReceiptRepository(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null,
        IUnitOfWork? unitOfWork = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
        _unitOfWork = unitOfWork ?? new EfUnitOfWork(_db);
    }

    public async Task<ExamPaperTrackingSnapshotData> LoadScopeDataAsync(
        string schoolYear,
        string cycleCode,
        string semester,
        CancellationToken ct = default)
    {
        string year = (schoolYear ?? string.Empty).Trim();
        string cycle = (cycleCode ?? string.Empty).Trim();
        string sem = (semester ?? string.Empty).Trim();

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        List<ExamPaperTrackingSectionInfo> sections = await (
            from sec in context.Sections.AsNoTracking()
            join lvl in context.EducationLevels.AsNoTracking()
                on new { LevelCode = sec.LevelCode ?? string.Empty, sec.CycleCode }
                equals new { lvl.LevelCode, lvl.CycleCode } into levelGroup
            from lvl in levelGroup.DefaultIfEmpty()
            where sec.SchoolYear == year
                  && sec.CycleCode == cycle
                  && sec.IsActive
                  && sec.DeletedAt == null
            orderby sec.SectionCode
            select new ExamPaperTrackingSectionInfo(
                sec.SectionCode,
                sec.LevelCode,
                lvl != null ? lvl.LabelAr : sec.LevelCode))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        Dictionary<string, string?> levelLabels = sections
            .Where(s => !string.IsNullOrWhiteSpace(s.LevelCode))
            .GroupBy(s => s.LevelCode!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().LevelLabel, StringComparer.OrdinalIgnoreCase);

        var rawAssignments = await (
            from a in context.Set<TeacherTeachingAssignment>().AsNoTracking()
            join t in context.Teachers.AsNoTracking()
                on new { a.TeacherId, a.SchoolYear } equals new { TeacherId = t.Id, t.SchoolYear }
            join sub in context.EducationSubjects.AsNoTracking()
                on a.SubjectCode equals sub.SubjectCode into subGroup
            from sub in subGroup.DefaultIfEmpty()
            where a.SchoolYear == year && a.CycleCode == cycle
            orderby t.FullName, a.Section, a.SubjectCode
            select new
            {
                a.Id,
                a.TeacherId,
                TeacherName = t.FullName,
                a.SchoolYear,
                a.CycleCode,
                a.LevelCode,
                a.Section,
                a.SubjectCode,
                a.SubjectLabel,
                SubjectCatalogLabel = sub != null ? sub.LabelAr : null,
                a.Confidence,
                a.IsActive,
            })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        List<ExamPaperTrackingAssignmentSource> assignments = rawAssignments
            .Select(a =>
            {
                string? levelLabel = null;
                if (!string.IsNullOrWhiteSpace(a.LevelCode))
                {
                    levelLabels.TryGetValue(a.LevelCode.Trim(), out levelLabel);
                }

                string? resolvedSubjectLabel = !string.IsNullOrWhiteSpace(a.SubjectCatalogLabel)
                    ? a.SubjectCatalogLabel
                    : a.SubjectLabel;

                return new ExamPaperTrackingAssignmentSource(
                    a.Id,
                    a.TeacherId,
                    a.TeacherName,
                    a.SchoolYear,
                    a.CycleCode,
                    a.LevelCode,
                    levelLabel,
                    a.Section,
                    a.SubjectCode,
                    resolvedSubjectLabel,
                    a.Confidence,
                    a.IsActive);
            })
            .ToList();

        List<ExamPaperReceipt> receipts = await context.Set<ExamPaperReceipt>()
            .AsNoTracking()
            .Where(r => r.SchoolYear == year
                        && r.CycleCode == cycle
                        && r.Semester == sem
                        && r.DeletedAt == null)
            .OrderBy(r => r.Section)
            .ThenBy(r => r.SubjectCode)
            .ThenBy(r => r.ExamNumber)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        Dictionary<int, IReadOnlyList<ExamPaperReceiptEvent>> eventsByReceipt = new();
        if (receipts.Count > 0)
        {
            List<int> receiptIds = receipts.Select(r => r.Id).ToList();
            List<ExamPaperReceiptEvent> events = await context.Set<ExamPaperReceiptEvent>()
                .AsNoTracking()
                .Where(e => receiptIds.Contains(e.ReceiptId))
                .OrderByDescending(e => e.OccurredAt)
                .ThenByDescending(e => e.Id)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            eventsByReceipt = events
                .GroupBy(e => e.ReceiptId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<ExamPaperReceiptEvent>)g.ToList());
        }

        return new ExamPaperTrackingSnapshotData(assignments, sections, receipts, eventsByReceipt);
    }

    public async Task<ExamPaperReceiptMutationResult> RecordReceiptAsync(
        RecordExamPaperReceiptCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        try
        {
            return await _unitOfWork.ExecuteAsync(async token =>
            {
                await using DbContextLease lease = _db.Lease();
                Pencil2DbContext context = lease.Context;

                ExamPaperReceipt? existing = await context.Set<ExamPaperReceipt>()
                    .FirstOrDefaultAsync(r =>
                        r.SchoolYear == command.SchoolYear
                        && r.CycleCode == command.CycleCode
                        && r.Semester == command.Semester
                        && r.Section == command.Section
                        && r.SubjectCode == command.SubjectCode
                        && r.AssignmentId == command.AssignmentId
                        && r.ExamNumber == command.ExamNumber
                        && r.DeletedAt == null, token)
                    .ConfigureAwait(false);

                DateTime now = context.UtcNow;

                if (existing is not null)
                {
                    if (existing.Status == ExamPaperReceiptStatus.Received
                        || command.ExpectedUpdatedAt is null
                        || existing.UpdatedAt != command.ExpectedUpdatedAt.Value)
                    {
                        return new ExamPaperReceiptMutationResult(
                            Ok: false,
                            IsConflict: true,
                            ErrorCode: ExamPaperTrackingErrorCodes.Duplicate,
                            ErrorMessage: "تم تحديث حالة هذا الفرض من قبل جلسة أخرى؛ يُرجى إعادة التحميل.",
                            Receipt: existing,
                            Events: await LoadEventsAsync(context, existing.Id, token).ConfigureAwait(false));
                    }

                    // Re-recording a previously reverted receipt whose timestamp matches caller's snapshot.
                    context.Entry(existing).Property(r => r.UpdatedAt).OriginalValue = command.ExpectedUpdatedAt.Value;
                    string previousStatus = existing.Status;
                    existing.Status = ExamPaperReceiptStatus.Received;
                    existing.ReceivedAt = now;
                    existing.RecordedByUserId = command.ActorUserId;
                    existing.RecordedByUserName = command.ActorUserName;
                    existing.ExpectedExamCountAtRecord = command.ExpectedExamCount;
                    existing.TeacherNameSnapshot = command.TeacherNameSnapshot;

                    string auditReason = $"إعادة تسجيل تسلم أوراق الفرض {command.ExamNumber} ({command.SubjectLabel} - {command.Section})";
                    using (AuditSaveChangesInterceptor.WithReason(auditReason))
                    {
                        await context.SaveChangesAsync(token).ConfigureAwait(false);
                    }

                    var reRecordEvent = new ExamPaperReceiptEvent
                    {
                        ReceiptId = existing.Id,
                        SchoolYear = existing.SchoolYear,
                        CycleCode = existing.CycleCode ?? command.CycleCode,
                        Action = ExamPaperReceiptEventActions.Recorded,
                        PreviousStatus = previousStatus,
                        NewStatus = ExamPaperReceiptStatus.Received,
                        ActorUserId = command.ActorUserId,
                        ActorUserName = command.ActorUserName,
                        OccurredAt = now,
                        Reason = null,
                    };
                    context.Set<ExamPaperReceiptEvent>().Add(reRecordEvent);
                    await context.SaveChangesAsync(token).ConfigureAwait(false);

                    return new ExamPaperReceiptMutationResult(
                        Ok: true,
                        IsConflict: false,
                        ErrorCode: null,
                        ErrorMessage: null,
                        Receipt: existing,
                        Events: await LoadEventsAsync(context, existing.Id, token).ConfigureAwait(false));
                }

                if (command.ExpectedUpdatedAt is not null)
                {
                    return new ExamPaperReceiptMutationResult(
                        Ok: false,
                        IsConflict: true,
                        ErrorCode: ExamPaperTrackingErrorCodes.Conflict,
                        ErrorMessage: "لم يعد سجل التسلم مطابقًا للحالة الحالية؛ أعد تحميل الجدول.",
                        Receipt: null,
                        Events: []);
                }

                var created = new ExamPaperReceipt
                {
                    SchoolYear = command.SchoolYear,
                    CycleCode = command.CycleCode,
                    Semester = command.Semester,
                    Section = command.Section,
                    LevelCode = command.LevelCode,
                    SubjectCode = command.SubjectCode,
                    SubjectLabel = command.SubjectLabel,
                    AssignmentId = command.AssignmentId,
                    TeacherId = command.TeacherId,
                    TeacherNameSnapshot = command.TeacherNameSnapshot,
                    ExamNumber = command.ExamNumber,
                    ExpectedExamCountAtRecord = command.ExpectedExamCount,
                    Status = ExamPaperReceiptStatus.Received,
                    ReceivedAt = now,
                    RecordedByUserId = command.ActorUserId,
                    RecordedByUserName = command.ActorUserName,
                };

                context.Set<ExamPaperReceipt>().Add(created);
                string createAuditReason = $"تسجيل تسلم أوراق الفرض {command.ExamNumber} ({command.SubjectLabel} - {command.Section})";
                using (AuditSaveChangesInterceptor.WithReason(createAuditReason))
                {
                    await context.SaveChangesAsync(token).ConfigureAwait(false);
                }

                var createdEvent = new ExamPaperReceiptEvent
                {
                    ReceiptId = created.Id,
                    SchoolYear = created.SchoolYear,
                    CycleCode = created.CycleCode ?? command.CycleCode,
                    Action = ExamPaperReceiptEventActions.Recorded,
                    PreviousStatus = null,
                    NewStatus = ExamPaperReceiptStatus.Received,
                    ActorUserId = command.ActorUserId,
                    ActorUserName = command.ActorUserName,
                    OccurredAt = now,
                    Reason = null,
                };
                context.Set<ExamPaperReceiptEvent>().Add(createdEvent);
                await context.SaveChangesAsync(token).ConfigureAwait(false);

                return new ExamPaperReceiptMutationResult(
                    Ok: true,
                    IsConflict: false,
                    ErrorCode: null,
                    ErrorMessage: null,
                    Receipt: created,
                    Events: [createdEvent]);
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (DbFailureClassifier.ClassifyChain(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
        {
            return new ExamPaperReceiptMutationResult(
                Ok: false,
                IsConflict: true,
                ErrorCode: ExamPaperTrackingErrorCodes.Conflict,
                ErrorMessage: "تعارض أثناء الحفظ أو تسجيل مكرر؛ أعد تحميل الجدول للمتابعة.",
                Receipt: null,
                Events: []);
        }
    }

    public async Task<ExamPaperReceiptMutationResult> CorrectReceiptAsync(
        CorrectExamPaperReceiptCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        try
        {
            return await _unitOfWork.ExecuteAsync(async token =>
            {
                await using DbContextLease lease = _db.Lease();
                Pencil2DbContext context = lease.Context;

                ExamPaperReceipt? receipt = await context.Set<ExamPaperReceipt>()
                    .FirstOrDefaultAsync(r =>
                        r.Id == command.ReceiptId
                        && r.SchoolYear == command.SchoolYear
                        && r.CycleCode == command.CycleCode
                        && r.DeletedAt == null, token)
                    .ConfigureAwait(false);

                if (receipt is null)
                {
                    return new ExamPaperReceiptMutationResult(
                        Ok: false,
                        IsConflict: true,
                        ErrorCode: ExamPaperTrackingErrorCodes.NotFound,
                        ErrorMessage: "سجل التسلم غير موجود أو تم تغييره.",
                        Receipt: null,
                        Events: []);
                }

                if (receipt.UpdatedAt != command.ExpectedUpdatedAt)
                {
                    return new ExamPaperReceiptMutationResult(
                        Ok: false,
                        IsConflict: true,
                        ErrorCode: ExamPaperTrackingErrorCodes.Conflict,
                        ErrorMessage: "تم تعديل هذا السجل في جلسة أخرى؛ يُرجى إعادة التحميل قبل التصحيح.",
                        Receipt: receipt,
                        Events: await LoadEventsAsync(context, receipt.Id, token).ConfigureAwait(false));
                }

                if (string.Equals(receipt.Status, command.TargetStatus, StringComparison.Ordinal))
                {
                    return new ExamPaperReceiptMutationResult(
                        Ok: false,
                        IsConflict: false,
                        ErrorCode: ExamPaperTrackingErrorCodes.ReceiptAlreadyInState,
                        ErrorMessage: "السجل يحمل الحالة نفسها بالفعل.",
                        Receipt: receipt,
                        Events: await LoadEventsAsync(context, receipt.Id, token).ConfigureAwait(false));
                }

                context.Entry(receipt).Property(r => r.UpdatedAt).OriginalValue = command.ExpectedUpdatedAt;

                DateTime now = context.UtcNow;
                string previousStatus = receipt.Status;
                receipt.Status = command.TargetStatus;
                receipt.CorrectedAt = now;
                receipt.CorrectedByUserId = command.ActorUserId;
                receipt.CorrectedByUserName = command.ActorUserName;
                receipt.CorrectionReason = command.Reason;
                if (command.CurrentExpectedExamCount > 0)
                {
                    receipt.ExpectedExamCountAtRecord = command.CurrentExpectedExamCount;
                }

                if (command.TargetStatus == ExamPaperReceiptStatus.Received)
                {
                    receipt.ReceivedAt = now;
                }

                string auditReason = $"تصحيح تسلم أوراق الفرض {receipt.ExamNumber} ({receipt.SubjectLabel} - {receipt.Section}): {command.Reason}";
                using (AuditSaveChangesInterceptor.WithReason(auditReason))
                {
                    await context.SaveChangesAsync(token).ConfigureAwait(false);
                }

                var evt = new ExamPaperReceiptEvent
                {
                    ReceiptId = receipt.Id,
                    SchoolYear = receipt.SchoolYear,
                    CycleCode = receipt.CycleCode ?? command.CycleCode,
                    Action = ExamPaperReceiptEventActions.Corrected,
                    PreviousStatus = previousStatus,
                    NewStatus = command.TargetStatus,
                    ActorUserId = command.ActorUserId,
                    ActorUserName = command.ActorUserName,
                    OccurredAt = now,
                    Reason = command.Reason,
                };
                context.Set<ExamPaperReceiptEvent>().Add(evt);
                await context.SaveChangesAsync(token).ConfigureAwait(false);

                return new ExamPaperReceiptMutationResult(
                    Ok: true,
                    IsConflict: false,
                    ErrorCode: null,
                    ErrorMessage: null,
                    Receipt: receipt,
                    Events: await LoadEventsAsync(context, receipt.Id, token).ConfigureAwait(false));
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (DbFailureClassifier.ClassifyChain(ex) is DbFailure.Duplicate or DbFailure.ConcurrentChange)
        {
            return new ExamPaperReceiptMutationResult(
                Ok: false,
                IsConflict: true,
                ErrorCode: ExamPaperTrackingErrorCodes.Conflict,
                ErrorMessage: "تعارض أثناء التصحيح؛ أعد تحميل الجدول للمتابعة.",
                Receipt: null,
                Events: []);
        }
    }

    private static async Task<IReadOnlyList<ExamPaperReceiptEvent>> LoadEventsAsync(
        Pencil2DbContext context,
        int receiptId,
        CancellationToken ct) =>
        await context.Set<ExamPaperReceiptEvent>()
            .AsNoTracking()
            .Where(e => e.ReceiptId == receiptId)
            .OrderByDescending(e => e.OccurredAt)
            .ThenByDescending(e => e.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
}
