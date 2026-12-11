using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grades;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;

namespace Pencil2.Application.Grades;

/// <summary>Computed status for one periodic exam cell in the tracking matrix.</summary>
public enum ExamPaperCellStatus
{
    NotRequired = 0,
    Pending = 1,
    Received = 2,
    MissingData = 3,
}

/// <summary>Row status filter options for exam paper receipt tracking.</summary>
public enum ExamPaperStatusFilter
{
    All = 0,
    PendingOnly = 1,
    ReceivedOnly = 2,
    MissingDataOnly = 3,
}

/// <summary>Stable error codes for exam paper receipt tracking.</summary>
public static class ExamPaperTrackingErrorCodes
{
    public const string InvalidScope = "EXAM_TRACKING_INVALID_SCOPE";
    public const string ReasonRequired = "EXAM_TRACKING_REASON_REQUIRED";
    public const string Conflict = "EXAM_TRACKING_CONFLICT";
    public const string Duplicate = "EXAM_TRACKING_DUPLICATE";
    public const string NotFound = "EXAM_TRACKING_NOT_FOUND";
    public const string RuleMissing = "EXAM_TRACKING_RULE_MISSING";
    public const string InvalidExamNumber = "EXAM_TRACKING_INVALID_EXAM_NUMBER";
    public const string ReceiptAlreadyInState = "EXAM_TRACKING_ALREADY_IN_STATE";
    public const string AssignmentMissingOrUnconfirmed = "EXAM_TRACKING_ASSIGNMENT_UNCONFIRMED";
}

/// <summary>Filter criteria defining the active scope for display, KPIs, and printing.</summary>
public sealed record ExamPaperTrackingFilter(
    string SchoolYear,
    string CycleCode,
    string Semester,
    string? Section = null,
    int? TeacherId = null,
    string? SubjectCode = null,
    ExamPaperStatusFilter StatusFilter = ExamPaperStatusFilter.All);

/// <summary>Lookup option exposed by the tracking query for filter pickers.</summary>
public sealed record ExamPaperTrackingOption(
    string Code,
    string LabelAr,
    string? SecondaryText = null);

/// <summary>Teacher lookup option exposed by the tracking query.</summary>
public sealed record ExamPaperTrackingTeacherOption(
    int TeacherId,
    string FullName);

/// <summary>Computed display &amp; persistence state of a single exam cell (فرض N).</summary>
public sealed record ExamPaperCell(
    int ExamNumber,
    ExamPaperCellStatus Status,
    string StatusText,
    int? ReceiptId,
    DateTime? UpdatedAt,
    DateTime? ReceivedAt,
    long? RecordedByUserId,
    string? RecordedByUserName,
    DateTime? CorrectedAt,
    long? CorrectedByUserId,
    string? CorrectedByUserName,
    string? CorrectionReason,
    int? ExpectedExamCountAtRecord,
    bool NeedsReview,
    string? ReviewReason,
    IReadOnlyList<ExamPaperReceiptEvent> History,
    string? PersistedReceiptStatus = null)
{
    public bool IsRequiredInKpi => Status is ExamPaperCellStatus.Pending or ExamPaperCellStatus.Received;
    public bool IsPersistedReceived => string.Equals(PersistedReceiptStatus, ExamPaperReceiptStatus.Received, StringComparison.Ordinal);
    public bool CanRecord => Status == ExamPaperCellStatus.Pending && !NeedsReview;
    public bool CanCorrect => ReceiptId is not null && Status is ExamPaperCellStatus.Received or ExamPaperCellStatus.Pending or ExamPaperCellStatus.MissingData;
}

/// <summary>One row representing a teacher + subject + section (or missing/historical review row).</summary>
public sealed record ExamPaperTrackingRow(
    string RowKey,
    int? AssignmentId,
    int? TeacherId,
    string TeacherName,
    string SubjectCode,
    string SubjectLabel,
    string Section,
    string? LevelCode,
    string LevelLabel,
    int? ExpectedExamCount,
    bool HasMissingData,
    string? MissingDataReason,
    bool IsOrphanedHistorical,
    int RowExpectedCount,
    int RowReceivedCount,
    int RowPendingCount,
    IReadOnlyList<ExamPaperCell> Cells)
{
    public bool HasPending => RowPendingCount > 0;
    public bool IsFullyReceived => !HasMissingData && RowExpectedCount > 0 && RowPendingCount == 0;
    public bool NeedsReview => HasMissingData || IsOrphanedHistorical || Cells.Any(c => c.NeedsReview);
}

/// <summary>KPI summary strictly computed from the active filter scope.</summary>
public sealed record ExamPaperTrackingKpis(
    int TotalRows,
    int ExpectedCount,
    int ReceivedCount,
    int PendingCount,
    int MissingDataRowsCount,
    int NeedsReviewCount)
{
    public double CompletionPercent => ExpectedCount <= 0
        ? 0.0
        : Math.Round((double)ReceivedCount * 100.0 / ExpectedCount, 1, MidpointRounding.AwayFromZero);
}

/// <summary>Full loaded result for the tracking view and print/PDF reports.</summary>
public sealed record ExamPaperTrackingViewResult(
    string SchoolYear,
    string CycleCode,
    string Semester,
    int MaxExamColumns,
    bool HasActiveRuleSet,
    ExamPaperTrackingKpis Kpis,
    IReadOnlyList<ExamPaperTrackingRow> AllRows,
    IReadOnlyList<ExamPaperTrackingRow> FilteredRows,
    IReadOnlyList<ExamPaperTrackingOption> SectionOptions,
    IReadOnlyList<ExamPaperTrackingTeacherOption> TeacherOptions,
    IReadOnlyList<ExamPaperTrackingOption> SubjectOptions);

/// <summary>Request to record an exam paper receipt.</summary>
public sealed record RecordExamPaperReceiptRequest(
    string SchoolYear,
    string Semester,
    string Section,
    string SubjectCode,
    int AssignmentId,
    int ExamNumber,
    DateTime? ExpectedUpdatedAt = null);

/// <summary>Request to correct an existing exam paper receipt (requires a non-empty reason).</summary>
public sealed record CorrectExamPaperReceiptRequest(
    int ReceiptId,
    string SchoolYear,
    string Semester,
    string Section,
    string SubjectCode,
    int AssignmentId,
    string TargetStatus,
    string Reason,
    DateTime ExpectedUpdatedAt);

public interface IExamPaperTracking
{
    AcademicWriteDecision EvaluateWriteAccess(string schoolYear);

    Task<ExamPaperTrackingViewResult> LoadAsync(ExamPaperTrackingFilter filter, CancellationToken ct = default);

    Task<ExamPaperReceiptMutationResult> RecordReceiptAsync(
        RecordExamPaperReceiptRequest request, CancellationToken ct = default);

    Task<ExamPaperReceiptMutationResult> CorrectReceiptAsync(
        CorrectExamPaperReceiptRequest request, CancellationToken ct = default);
}

/// <summary>
/// Coordinates exam paper receipt tracking (تتبع أوراق التحرير) for periodic exams (فرض 1..N).
/// Enforces capability + academic write guard, prevents duplicates/stale overwrites,
/// preserves historical traceability, and keeps receipt state completely independent of grades.
/// </summary>
public sealed class ExamPaperTrackingService : IExamPaperTracking
{
    public const string PageId = "exam-paper-tracking";
    public const int MinDisplayExamColumns = 4;
    public const string StatusPendingLabel = "في الانتظار";
    public const string StatusReceivedLabel = "تم التسلم";
    public const string StatusNotRequiredLabel = "غير مطلوب";
    public const string StatusMissingDataLabel = "البيانات ناقصة";

    private readonly IExamPaperReceiptRepository _repository;
    private readonly IStageRuleSetStore _ruleStore;
    private readonly IActorProvider _actor;
    private readonly IAcademicWriteGuard _guard;

    public ExamPaperTrackingService(
        IExamPaperReceiptRepository repository,
        IStageRuleSetStore ruleStore,
        IActorProvider actor,
        IAcademicWriteGuard guard)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _ruleStore = ruleStore ?? throw new ArgumentNullException(nameof(ruleStore));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
    }

    [ReadOnlyOperation("Evaluates whether the current actor may record paper receipts without writing.")]
    public AcademicWriteDecision EvaluateWriteAccess(string schoolYear)
    {
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            return AcademicWriteDecision.Refused(
                AcademicWriteGuardErrorCodes.InvalidSchoolYear,
                AcademicWriteGuard.DefaultYearRequiredReason);
        }

        return _guard.Evaluate(new AcademicWriteIntent(Capability.ExamPaperReceiptWrite, schoolYear.Trim()));
    }

    [ReadOnlyOperation]
    public async Task<ExamPaperTrackingViewResult> LoadAsync(
        ExamPaperTrackingFilter filter,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        AccessPolicy.Require(_actor.Current, Capability.PageView(PageId));
        string actorCycle = AccessPolicy.RequireCycle(_actor.Current);
        string year = ValidateYear(filter.SchoolYear);
        string cycle = RequireCycle(filter.CycleCode);
        if (!string.Equals(cycle, actorCycle, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "السلك المحدد في الطلب لا يطابق سلك الجلسة الحالي.",
                "CYCLE_SCOPE_MISMATCH");
        }
        string semester = NormalizeSemester(filter.Semester);

        ExamPaperTrackingSnapshotData data = await _repository
            .LoadScopeDataAsync(year, cycle, semester, ct)
            .ConfigureAwait(false);

        RuleSetPayload? ruleSet = await _ruleStore
            .GetActiveAsync(year, cycle, ct)
            .ConfigureAwait(false);
        bool hasActiveRuleSet = ruleSet is { HasActiveSet: true };

        Dictionary<(int AssignmentId, string Section, string SubjectCode), Dictionary<int, ExamPaperReceipt>> receiptMap =
            BuildReceiptMap(data.Receipts);

        HashSet<(int AssignmentId, string Section, string SubjectCode)> matchedReceiptGroups = [];
        HashSet<string> sectionsWithAssignments = new(StringComparer.OrdinalIgnoreCase);

        List<RawRowBuilder> rawRows = [];
        int maxColumns = MinDisplayExamColumns;

        // 1. Active teaching assignments (excluding explicitly rejected assignments).
        foreach (ExamPaperTrackingAssignmentSource assignment in data.Assignments
            .Where(a => a.IsActive && !string.Equals(a.Confidence, AssignmentConfidence.Rejected, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.TeacherName, StringComparer.Ordinal)
            .ThenBy(a => a.Section ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(a => a.SubjectLabel ?? a.SubjectCode ?? string.Empty, StringComparer.Ordinal))
        {
            string section = (assignment.Section ?? string.Empty).Trim();
            string subjectCode = (assignment.SubjectCode ?? string.Empty).Trim();
            string subjectLabel = string.IsNullOrWhiteSpace(assignment.SubjectLabel)
                ? subjectCode
                : assignment.SubjectLabel.Trim();
            string levelCode = (assignment.LevelCode ?? string.Empty).Trim();
            string levelLabel = string.IsNullOrWhiteSpace(assignment.LevelLabel)
                ? (levelCode.Length > 0 ? levelCode : "—")
                : assignment.LevelLabel.Trim();

            if (subjectCode.Length > 0 && SubjectCatalog.IsNonExamSubject(subjectCode))
            {
                continue;
            }

            if (section.Length > 0)
            {
                sectionsWithAssignments.Add(section);
            }

            var groupKey = (assignment.AssignmentId, section, subjectCode);
            Dictionary<int, ExamPaperReceipt>? groupReceipts = null;
            if (section.Length > 0 && subjectCode.Length > 0 && receiptMap.TryGetValue(groupKey, out groupReceipts))
            {
                matchedReceiptGroups.Add(groupKey);
            }

            bool assignmentIncomplete =
                !string.Equals(assignment.Confidence, AssignmentConfidence.Confirmed, StringComparison.OrdinalIgnoreCase)
                || section.Length == 0
                || levelCode.Length == 0
                || subjectCode.Length == 0;

            int? expectedCount = null;
            string? missingReason = null;

            if (!string.Equals(assignment.Confidence, AssignmentConfidence.Confirmed, StringComparison.OrdinalIgnoreCase))
            {
                missingReason = "التكليف التدريسي قيد المراجعة ولم يُعتمد بعد";
            }
            else if (section.Length == 0 || levelCode.Length == 0 || subjectCode.Length == 0)
            {
                missingReason = "بيانات القسم أو المستوى أو المادة غير مكتملة في التكليف التدريسي";
            }
            else
            {
                string? branch = BranchDetection.DetectBranch(section);
                ExamCountResolution resolution = StageRuleResolver.ResolveExamCount(
                    subjectLabel,
                    branch: branch,
                    new GradingContextInput
                    {
                        SchoolYear = year,
                        CycleCode = cycle,
                        LevelCode = levelCode,
                        LevelLabel = levelLabel,
                        StreamCode = branch,
                        Section = section,
                        SubjectCode = subjectCode,
                        Subject = subjectLabel,
                        RuleSet = ruleSet,
                    });

                if (resolution.Ok && resolution.ExamCount >= StageRuleEditing.MinExamCount)
                {
                    expectedCount = Math.Min(resolution.ExamCount, StageRuleEditing.MaxExamCount);
                    maxColumns = Math.Max(maxColumns, expectedCount.Value);
                }
                else
                {
                    missingReason = resolution.Error?.Message
                        ?? "لا توجد قاعدة معتمدة لعدد الفروض لهذه المادة والمستوى";
                }
            }

            if (groupReceipts is not null)
            {
                foreach (int examNo in groupReceipts.Keys)
                {
                    maxColumns = Math.Max(maxColumns, Math.Clamp(examNo, 1, StageRuleEditing.MaxExamCount));
                }
            }

            rawRows.Add(
                new RawRowBuilder(
                    RowKey: $"A:{assignment.AssignmentId}:{section}:{subjectCode}",
                    AssignmentId: assignment.AssignmentId,
                    TeacherId: assignment.TeacherId,
                    TeacherName: assignment.TeacherName,
                    SubjectCode: subjectCode,
                    SubjectLabel: subjectLabel.Length > 0 ? subjectLabel : "—",
                    Section: section.Length > 0 ? section : "—",
                    LevelCode: levelCode.Length > 0 ? levelCode : null,
                    LevelLabel: levelLabel,
                    ExpectedExamCount: expectedCount,
                    HasMissingData: assignmentIncomplete || expectedCount is null,
                    MissingDataReason: missingReason,
                    IsOrphanedHistorical: false,
                    GroupReceipts: groupReceipts));
        }

        // 2. Orphaned historical receipts (when an assignment was changed/deactivated/rejected after receipts were recorded).
        foreach (KeyValuePair<(int AssignmentId, string Section, string SubjectCode), Dictionary<int, ExamPaperReceipt>> entry
            in receiptMap.OrderBy(e => e.Key.Section, StringComparer.Ordinal).ThenBy(e => e.Key.SubjectCode, StringComparer.Ordinal))
        {
            if (matchedReceiptGroups.Contains(entry.Key))
            {
                continue;
            }

            ExamPaperReceipt sample = entry.Value.Values.OrderBy(r => r.ExamNumber).First();
            foreach (int examNo in entry.Value.Keys)
            {
                maxColumns = Math.Max(maxColumns, Math.Clamp(examNo, 1, StageRuleEditing.MaxExamCount));
            }

            string levelLabel = data.ActiveSections
                .FirstOrDefault(s => string.Equals(s.SectionCode, sample.Section, StringComparison.OrdinalIgnoreCase))
                ?.LevelLabel ?? sample.LevelCode ?? "—";

            rawRows.Add(
                new RawRowBuilder(
                    RowKey: $"H:{sample.AssignmentId}:{sample.Section}:{sample.SubjectCode}",
                    AssignmentId: sample.AssignmentId,
                    TeacherId: sample.TeacherId,
                    TeacherName: sample.TeacherNameSnapshot,
                    SubjectCode: sample.SubjectCode,
                    SubjectLabel: sample.SubjectLabel,
                    Section: sample.Section,
                    LevelCode: sample.LevelCode,
                    LevelLabel: levelLabel,
                    ExpectedExamCount: null,
                    HasMissingData: true,
                    MissingDataReason: "تم تغيير أو إلغاء التكليف التدريسي المرتبط بهذا التسجيل — سجل تاريخي يحتاج مراجعة",
                    IsOrphanedHistorical: true,
                    GroupReceipts: entry.Value));
        }

        // 3. Active sections that have zero active teaching assignments (explicit missing-data warning).
        foreach (ExamPaperTrackingSectionInfo sec in data.ActiveSections
            .OrderBy(s => s.SectionCode, StringComparer.Ordinal))
        {
            if (sectionsWithAssignments.Contains(sec.SectionCode))
            {
                continue;
            }

            rawRows.Add(
                new RawRowBuilder(
                    RowKey: $"S:{sec.SectionCode}",
                    AssignmentId: null,
                    TeacherId: null,
                    TeacherName: "—",
                    SubjectCode: string.Empty,
                    SubjectLabel: "—",
                    Section: sec.SectionCode,
                    LevelCode: sec.LevelCode,
                    LevelLabel: string.IsNullOrWhiteSpace(sec.LevelLabel) ? (sec.LevelCode ?? "—") : sec.LevelLabel!,
                    ExpectedExamCount: null,
                    HasMissingData: true,
                    MissingDataReason: "القسم لا يتوفر على أي تكليف تدريسي نشط في هذه السنة",
                    IsOrphanedHistorical: false,
                    GroupReceipts: null));
        }

        maxColumns = Math.Clamp(maxColumns, MinDisplayExamColumns, StageRuleEditing.MaxExamCount);

        List<ExamPaperTrackingRow> allRows = rawRows
            .Select(builder => MaterializeRow(builder, maxColumns, data.EventsByReceiptId))
            .OrderBy(r => r.IsOrphanedHistorical ? 1 : 0)
            .ThenBy(r => r.Section, StringComparer.Ordinal)
            .ThenBy(r => r.TeacherName, StringComparer.Ordinal)
            .ThenBy(r => r.SubjectLabel, StringComparer.Ordinal)
            .ToList();

        List<ExamPaperTrackingOption> sectionOptions = allRows
            .Where(r => r.Section != "—")
            .GroupBy(r => r.Section, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ExamPaperTrackingOption(g.Key, g.Key, g.First().LevelLabel))
            .OrderBy(o => o.LabelAr, StringComparer.Ordinal)
            .ToList();

        List<ExamPaperTrackingTeacherOption> teacherOptions = allRows
            .Where(r => r.TeacherId is > 0 && r.TeacherName != "—")
            .GroupBy(r => r.TeacherId!.Value)
            .Select(g => new ExamPaperTrackingTeacherOption(g.Key, g.First().TeacherName))
            .OrderBy(o => o.FullName, StringComparer.Ordinal)
            .ToList();

        List<ExamPaperTrackingOption> subjectOptions = allRows
            .Where(r => r.SubjectCode.Length > 0)
            .GroupBy(r => r.SubjectCode, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ExamPaperTrackingOption(g.Key, g.First().SubjectLabel, g.Key))
            .OrderBy(o => o.LabelAr, StringComparer.Ordinal)
            .ToList();

        List<ExamPaperTrackingRow> filteredRows = ApplyFilter(allRows, filter);
        ExamPaperTrackingKpis kpis = ComputeKpis(filteredRows);

        return new ExamPaperTrackingViewResult(
            year,
            cycle,
            semester,
            maxColumns,
            hasActiveRuleSet,
            kpis,
            allRows,
            filteredRows,
            sectionOptions,
            teacherOptions,
            subjectOptions);
    }

    public async Task<ExamPaperReceiptMutationResult> RecordReceiptAsync(
        RecordExamPaperReceiptRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string year = ValidateYear(request.SchoolYear);
        string semester = NormalizeSemester(request.Semester);
        string section = RequireText(request.Section, "القسم مطلوب.");
        string subjectCode = RequireText(request.SubjectCode, "المادة مطلوبة.");
        if (SubjectCatalog.IsNonExamSubject(subjectCode))
        {
            throw new BusinessRuleException(
                "هذه المادة لا تخضع لتتبع أوراق الفروض الدورية.",
                ExamPaperTrackingErrorCodes.InvalidScope);
        }
        if (request.AssignmentId <= 0)
        {
            throw new BusinessRuleException("التكليف التدريسي غير صالح.", ExamPaperTrackingErrorCodes.InvalidScope);
        }

        if (request.ExamNumber is < StageRuleEditing.MinExamCount or > StageRuleEditing.MaxExamCount)
        {
            throw new BusinessRuleException(
                "رقم الفرض خارج النطاق المعتمد (1 إلى 12).",
                ExamPaperTrackingErrorCodes.InvalidExamNumber);
        }

        ActorContext actor = _actor.Current;
        string cycle = _guard.Require(new AcademicWriteIntent(
            Capability.ExamPaperReceiptWrite,
            year,
            Section: section,
            SubjectCode: subjectCode,
            TermCode: semester,
            AssignmentId: request.AssignmentId));

        ExamPaperTrackingSnapshotData data = await _repository
            .LoadScopeDataAsync(year, cycle, semester, ct)
            .ConfigureAwait(false);

        ExamPaperTrackingAssignmentSource? assignment = data.Assignments.FirstOrDefault(a =>
            a.AssignmentId == request.AssignmentId
            && a.IsActive
            && string.Equals(a.Confidence, AssignmentConfidence.Confirmed, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.Section, section, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.SubjectCode, subjectCode, StringComparison.OrdinalIgnoreCase));

        if (assignment is null)
        {
            throw new BusinessRuleException(
                "لا يمكن تسجيل التسلم لأن التكليف التدريسي غير موجود أو غير معتمد لهذه المادة والقسم.",
                ExamPaperTrackingErrorCodes.AssignmentMissingOrUnconfirmed);
        }

        RuleSetPayload? ruleSet = await _ruleStore.GetActiveAsync(year, cycle, ct).ConfigureAwait(false);
        string subjectLabel = string.IsNullOrWhiteSpace(assignment.SubjectLabel)
            ? subjectCode
            : assignment.SubjectLabel.Trim();

        string? branch = BranchDetection.DetectBranch(section);
        ExamCountResolution resolution = StageRuleResolver.ResolveExamCount(
            subjectLabel,
            branch: branch,
            new GradingContextInput
            {
                SchoolYear = year,
                CycleCode = cycle,
                LevelCode = assignment.LevelCode,
                LevelLabel = assignment.LevelLabel,
                StreamCode = branch,
                Section = section,
                SubjectCode = subjectCode,
                Subject = subjectLabel,
                RuleSet = ruleSet,
            });

        if (!resolution.Ok || resolution.ExamCount < StageRuleEditing.MinExamCount)
        {
            throw new BusinessRuleException(
                resolution.Error?.Message ?? "لا توجد قاعدة معتمدة لعدد الفروض لهذه المادة والمستوى.",
                ExamPaperTrackingErrorCodes.RuleMissing);
        }

        int expectedCount = Math.Min(resolution.ExamCount, StageRuleEditing.MaxExamCount);
        if (request.ExamNumber > expectedCount)
        {
            throw new BusinessRuleException(
                $"الفرض رقم {request.ExamNumber} غير مطلوب حسب قاعدة المادة ({expectedCount} فروض).",
                ExamPaperTrackingErrorCodes.InvalidExamNumber);
        }

        string actorName = string.IsNullOrWhiteSpace(actor.Username)
            ? actor.UserId.ToString(CultureInfo.InvariantCulture)
            : actor.Username.Trim();

        return await _repository.RecordReceiptAsync(
            new RecordExamPaperReceiptCommand(
                SchoolYear: year,
                CycleCode: cycle,
                Semester: semester,
                Section: section,
                LevelCode: assignment.LevelCode,
                SubjectCode: subjectCode,
                SubjectLabel: subjectLabel,
                AssignmentId: assignment.AssignmentId,
                TeacherId: assignment.TeacherId,
                TeacherNameSnapshot: assignment.TeacherName,
                ExamNumber: request.ExamNumber,
                ExpectedExamCount: expectedCount,
                ActorUserId: actor.UserId,
                ActorUserName: actorName,
                ExpectedUpdatedAt: request.ExpectedUpdatedAt),
            ct).ConfigureAwait(false);
    }

    public async Task<ExamPaperReceiptMutationResult> CorrectReceiptAsync(
        CorrectExamPaperReceiptRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string year = ValidateYear(request.SchoolYear);
        string semester = NormalizeSemester(request.Semester);
        string section = RequireText(request.Section, "القسم مطلوب.");
        string subjectCode = RequireText(request.SubjectCode, "المادة مطلوبة.");
        if (request.ReceiptId <= 0)
        {
            throw new BusinessRuleException("معرف سجل التسلم غير صالح.", ExamPaperTrackingErrorCodes.NotFound);
        }

        if (!ExamPaperReceiptStatus.IsValid(request.TargetStatus))
        {
            throw new BusinessRuleException("حالة التصحيح المطلوبة غير صالحة.", ExamPaperTrackingErrorCodes.InvalidScope);
        }

        string reason = (request.Reason ?? string.Empty).Trim();
        if (reason.Length == 0)
        {
            throw new BusinessRuleException(
                "سبب التصحيح مطلوب لتوثيق تعديل سجل التسلم.",
                ExamPaperTrackingErrorCodes.ReasonRequired);
        }

        ActorContext actor = _actor.Current;
        string cycle = _guard.Require(new AcademicWriteIntent(
            Capability.ExamPaperReceiptWrite,
            year,
            Section: section,
            SubjectCode: subjectCode,
            TermCode: semester,
            AssignmentId: request.AssignmentId));

        RuleSetPayload? ruleSet = await _ruleStore.GetActiveAsync(year, cycle, ct).ConfigureAwait(false);
        ExamPaperTrackingSnapshotData data = await _repository
            .LoadScopeDataAsync(year, cycle, semester, ct)
            .ConfigureAwait(false);

        ExamPaperReceipt? existing = data.Receipts.FirstOrDefault(r => r.Id == request.ReceiptId);
        int currentExpectedCount = existing?.ExpectedExamCountAtRecord ?? 0;
        if (existing is not null && ruleSet is { HasActiveSet: true })
        {
            string? branch = BranchDetection.DetectBranch(existing.Section);
            ExamCountResolution resolution = StageRuleResolver.ResolveExamCount(
                existing.SubjectLabel,
                branch: branch,
                new GradingContextInput
                {
                    SchoolYear = year,
                    CycleCode = cycle,
                    LevelCode = existing.LevelCode,
                    StreamCode = branch,
                    Section = existing.Section,
                    SubjectCode = existing.SubjectCode,
                    Subject = existing.SubjectLabel,
                    RuleSet = ruleSet,
                });
            if (resolution.Ok)
            {
                currentExpectedCount = Math.Min(resolution.ExamCount, StageRuleEditing.MaxExamCount);
            }
        }

        string actorName = string.IsNullOrWhiteSpace(actor.Username)
            ? actor.UserId.ToString(CultureInfo.InvariantCulture)
            : actor.Username.Trim();

        return await _repository.CorrectReceiptAsync(
            new CorrectExamPaperReceiptCommand(
                ReceiptId: request.ReceiptId,
                SchoolYear: year,
                CycleCode: cycle,
                TargetStatus: request.TargetStatus,
                Reason: reason,
                CurrentExpectedExamCount: currentExpectedCount,
                ActorUserId: actor.UserId,
                ActorUserName: actorName,
                ExpectedUpdatedAt: request.ExpectedUpdatedAt),
            ct).ConfigureAwait(false);
    }

    public static ExamPaperTrackingKpis ComputeKpis(IReadOnlyList<ExamPaperTrackingRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        int expected = 0;
        int received = 0;
        int pending = 0;
        int missingDataRows = 0;
        int needsReview = 0;

        foreach (ExamPaperTrackingRow row in rows)
        {
            expected += row.RowExpectedCount;
            received += row.RowReceivedCount;
            pending += row.RowPendingCount;
            if (row.HasMissingData)
            {
                missingDataRows++;
            }
            if (row.NeedsReview)
            {
                needsReview++;
            }
        }

        return new ExamPaperTrackingKpis(
            TotalRows: rows.Count,
            ExpectedCount: expected,
            ReceivedCount: received,
            PendingCount: pending,
            MissingDataRowsCount: missingDataRows,
            NeedsReviewCount: needsReview);
    }

    private static List<ExamPaperTrackingRow> ApplyFilter(
        IReadOnlyList<ExamPaperTrackingRow> rows,
        ExamPaperTrackingFilter filter)
    {
        string? section = string.IsNullOrWhiteSpace(filter.Section) ? null : filter.Section.Trim();
        string? subjectCode = string.IsNullOrWhiteSpace(filter.SubjectCode) ? null : filter.SubjectCode.Trim();

        return rows.Where(row =>
        {
            if (section is not null && !string.Equals(row.Section, section, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (filter.TeacherId is > 0 && row.TeacherId != filter.TeacherId.Value)
            {
                return false;
            }

            if (subjectCode is not null && !string.Equals(row.SubjectCode, subjectCode, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return filter.StatusFilter switch
            {
                ExamPaperStatusFilter.PendingOnly => row.HasPending,
                ExamPaperStatusFilter.ReceivedOnly => row.IsFullyReceived,
                ExamPaperStatusFilter.MissingDataOnly => row.NeedsReview,
                _ => true,
            };
        }).ToList();
    }

    private static ExamPaperTrackingRow MaterializeRow(
        RawRowBuilder builder,
        int maxColumns,
        IReadOnlyDictionary<int, IReadOnlyList<ExamPaperReceiptEvent>> eventsByReceipt)
    {
        var cells = new List<ExamPaperCell>(maxColumns);
        int rowExpected = 0;
        int rowReceived = 0;
        int rowPending = 0;

        for (int examNumber = 1; examNumber <= maxColumns; examNumber++)
        {
            ExamPaperReceipt? receipt = null;
            builder.GroupReceipts?.TryGetValue(examNumber, out receipt);
            IReadOnlyList<ExamPaperReceiptEvent> history = receipt is not null && eventsByReceipt.TryGetValue(receipt.Id, out var list)
                ? list
                : [];

            bool hasRecordedReceipt = receipt is not null && receipt.Status == ExamPaperReceiptStatus.Received;

            // Orphaned historical row or missing assignment/rule row
            if (builder.IsOrphanedHistorical || builder.HasMissingData || builder.ExpectedExamCount is null)
            {
                if (receipt is not null)
                {
                    cells.Add(BuildCell(
                        examNumber,
                        ExamPaperCellStatus.MissingData,
                        StatusMissingDataLabel,
                        receipt,
                        needsReview: true,
                        reviewReason: builder.MissingDataReason ?? "البيانات ناقصة — يحتاج مراجعة",
                        history));
                }
                else if (builder.ExpectedExamCount is int exp && examNumber > exp)
                {
                    cells.Add(BuildNotRequiredCell(examNumber, history));
                }
                else
                {
                    cells.Add(new ExamPaperCell(
                        examNumber,
                        ExamPaperCellStatus.MissingData,
                        StatusMissingDataLabel,
                        ReceiptId: null,
                        UpdatedAt: null,
                        ReceivedAt: null,
                        RecordedByUserId: null,
                        RecordedByUserName: null,
                        CorrectedAt: null,
                        CorrectedByUserId: null,
                        CorrectedByUserName: null,
                        CorrectionReason: null,
                        ExpectedExamCountAtRecord: null,
                        NeedsReview: true,
                        ReviewReason: builder.MissingDataReason ?? "البيانات ناقصة",
                        History: history));
                }
                continue;
            }

            int expectedCount = builder.ExpectedExamCount.Value;
            if (examNumber <= expectedCount)
            {
                rowExpected++;
                if (hasRecordedReceipt && receipt is not null)
                {
                    rowReceived++;
                    bool countDrifted = receipt.ExpectedExamCountAtRecord > 0
                        && receipt.ExpectedExamCountAtRecord != expectedCount;
                    string? reviewReason = countDrifted
                        ? $"تغيّر عدد الفروض المعتمد من {receipt.ExpectedExamCountAtRecord} إلى {expectedCount}"
                        : null;
                    cells.Add(BuildCell(
                        examNumber,
                        ExamPaperCellStatus.Received,
                        StatusReceivedLabel,
                        receipt,
                        needsReview: countDrifted,
                        reviewReason: reviewReason,
                        history));
                }
                else
                {
                    rowPending++;
                    cells.Add(BuildCell(
                        examNumber,
                        ExamPaperCellStatus.Pending,
                        StatusPendingLabel,
                        receipt,
                        needsReview: false,
                        reviewReason: null,
                        history));
                }
            }
            else if (hasRecordedReceipt && receipt is not null)
            {
                // Historical receipt exists beyond current expected exam count -> surface for review rather than losing or counting silently.
                cells.Add(BuildCell(
                    examNumber,
                    ExamPaperCellStatus.MissingData,
                    StatusMissingDataLabel,
                    receipt,
                    needsReview: true,
                    reviewReason: $"تم تسجيل الفرض {examNumber} سابقًا عندما كان العدد {receipt.ExpectedExamCountAtRecord}، بينما العدد الحالي {expectedCount} — يحتاج مراجعة",
                    history));
            }
            else
            {
                cells.Add(BuildNotRequiredCell(examNumber, history));
            }
        }

        return new ExamPaperTrackingRow(
            builder.RowKey,
            builder.AssignmentId,
            builder.TeacherId,
            builder.TeacherName,
            builder.SubjectCode,
            builder.SubjectLabel,
            builder.Section,
            builder.LevelCode,
            builder.LevelLabel,
            builder.ExpectedExamCount,
            builder.HasMissingData,
            builder.MissingDataReason,
            builder.IsOrphanedHistorical,
            rowExpected,
            rowReceived,
            rowPending,
            cells);
    }

    private static ExamPaperCell BuildNotRequiredCell(int examNumber, IReadOnlyList<ExamPaperReceiptEvent> history) =>
        new(
            examNumber,
            ExamPaperCellStatus.NotRequired,
            StatusNotRequiredLabel,
            ReceiptId: null,
            UpdatedAt: null,
            ReceivedAt: null,
            RecordedByUserId: null,
            RecordedByUserName: null,
            CorrectedAt: null,
            CorrectedByUserId: null,
            CorrectedByUserName: null,
            CorrectionReason: null,
            ExpectedExamCountAtRecord: null,
            NeedsReview: false,
            ReviewReason: null,
            History: history);

    private static ExamPaperCell BuildCell(
        int examNumber,
        ExamPaperCellStatus status,
        string statusText,
        ExamPaperReceipt? receipt,
        bool needsReview,
        string? reviewReason,
        IReadOnlyList<ExamPaperReceiptEvent> history) =>
        new(
            examNumber,
            status,
            statusText,
            ReceiptId: receipt?.Id,
            UpdatedAt: receipt?.UpdatedAt,
            ReceivedAt: receipt?.ReceivedAt,
            RecordedByUserId: receipt?.RecordedByUserId,
            RecordedByUserName: receipt?.RecordedByUserName,
            CorrectedAt: receipt?.CorrectedAt,
            CorrectedByUserId: receipt?.CorrectedByUserId,
            CorrectedByUserName: receipt?.CorrectedByUserName,
            CorrectionReason: receipt?.CorrectionReason,
            ExpectedExamCountAtRecord: receipt?.ExpectedExamCountAtRecord,
            NeedsReview: needsReview,
            ReviewReason: reviewReason,
            History: history,
            PersistedReceiptStatus: receipt?.Status);

    private static Dictionary<(int AssignmentId, string Section, string SubjectCode), Dictionary<int, ExamPaperReceipt>> BuildReceiptMap(
        IReadOnlyList<ExamPaperReceipt> receipts)
    {
        var map = new Dictionary<(int AssignmentId, string Section, string SubjectCode), Dictionary<int, ExamPaperReceipt>>();
        foreach (ExamPaperReceipt receipt in receipts)
        {
            var key = (receipt.AssignmentId, receipt.Section.Trim(), receipt.SubjectCode.Trim());
            if (!map.TryGetValue(key, out Dictionary<int, ExamPaperReceipt>? byExam))
            {
                byExam = new Dictionary<int, ExamPaperReceipt>();
                map[key] = byExam;
            }
            byExam[receipt.ExamNumber] = receipt;
        }
        return map;
    }

    private static string ValidateYear(string? schoolYear)
    {
        try
        {
            return SchoolYearCalendar.ValidateSchoolYear(schoolYear ?? string.Empty);
        }
        catch (ArgumentException)
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultYearRequiredReason,
                AcademicWriteGuardErrorCodes.InvalidSchoolYear);
        }
    }

    private static string RequireCycle(string? cycleCode)
    {
        string cycle = (cycleCode ?? string.Empty).Trim();
        if (cycle.Length == 0)
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultCycleRequiredReason,
                AuthorizationErrorCodes.CycleRequired);
        }
        return cycle;
    }

    private static string NormalizeSemester(string? semester)
    {
        string sem = (semester ?? string.Empty).Trim();
        if (sem is not ("1" or "2"))
        {
            throw new BusinessRuleException(
                "يرجى اختيار الدورة (الأولى أو الثانية).",
                ExamPaperTrackingErrorCodes.InvalidScope);
        }
        return sem;
    }

    private static string RequireText(string? value, string message)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new BusinessRuleException(message, ExamPaperTrackingErrorCodes.InvalidScope);
        }
        return trimmed;
    }

    private sealed record RawRowBuilder(
        string RowKey,
        int? AssignmentId,
        int? TeacherId,
        string TeacherName,
        string SubjectCode,
        string SubjectLabel,
        string Section,
        string? LevelCode,
        string LevelLabel,
        int? ExpectedExamCount,
        bool HasMissingData,
        string? MissingDataReason,
        bool IsOrphanedHistorical,
        Dictionary<int, ExamPaperReceipt>? GroupReceipts);
}
