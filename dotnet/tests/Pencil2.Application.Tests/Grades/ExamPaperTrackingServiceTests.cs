using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grades;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class ExamPaperTrackingServiceTests
{
    private const string SchoolYear = "2026/2027";
    private const string Cycle = CycleCodes.Collegial;

    [Fact]
    public async Task LoadComputesKpisFromActiveFilterScopeAndExcludesNotRequiredAndMissingData()
    {
        var repo = new InMemoryReceiptRepo
        {
            Assignments =
            [
                new(10, 1, "الأستاذ أحمد", SchoolYear, Cycle, "1AC", "الأولى إعدادي", "1AC-1", "MATH", "الرياضيات", AssignmentConfidence.Confirmed, true),
                new(11, 1, "الأستاذ أحمد", SchoolYear, Cycle, "1AC", "الأولى إعدادي", "1AC-2", "MATH", "الرياضيات", AssignmentConfidence.Confirmed, true),
                new(12, 2, "الأستاذة سلمى", SchoolYear, Cycle, "1AC", "الأولى إعدادي", "1AC-1", "FR", "اللغة الفرنسية", AssignmentConfidence.Confirmed, true),
                // ReviewRequired assignment -> MissingData (excluded from KPIs)
                new(13, 3, "أستاذ مراجعة", SchoolYear, Cycle, "1AC", "الأولى إعدادي", "1AC-2", "AR", "اللغة العربية", AssignmentConfidence.ReviewRequired, true),
                // Confirmed assignment missing ExamCountRule -> MissingData (excluded from KPIs)
                new(14, 4, "أستاذ بدون قاعدة", SchoolYear, Cycle, "1AC", "الأولى إعدادي", "1AC-1", "TECH", "التكنولوجيا", AssignmentConfidence.Confirmed, true),
            ],
            ActiveSections =
            [
                new("1AC-1", "1AC", "الأولى إعدادي"),
                new("1AC-2", "1AC", "الأولى إعدادي"),
                // Section with zero assignments -> MissingData row
                new("1AC-3", "1AC", "الأولى إعدادي"),
            ],
        };

        var rules = new FakeRuleStore(
        [
            new ExamCountRuleRow { Id = 1, RuleSetId = 1, CycleCode = Cycle, LevelCode = "1AC", SubjectCode = "MATH", ExamCount = 2 },
            new ExamCountRuleRow { Id = 2, RuleSetId = 1, CycleCode = Cycle, LevelCode = "1AC", SubjectCode = "FR", ExamCount = 5 },
        ]);

        ExamPaperTrackingService service = CreateService(repo, rules);

        // Full scope: MATH(1AC-1)=2, MATH(1AC-2)=2, FR(1AC-1)=5 => Expected=9, Received=0, Pending=9, MissingDataRows=3
        ExamPaperTrackingViewResult full = await service.LoadAsync(
            new ExamPaperTrackingFilter(SchoolYear, Cycle, "1"));

        Assert.Equal(5, full.MaxExamColumns);
        Assert.Equal(9, full.Kpis.ExpectedCount);
        Assert.Equal(0, full.Kpis.ReceivedCount);
        Assert.Equal(9, full.Kpis.PendingCount);
        Assert.Equal(3, full.Kpis.MissingDataRowsCount);

        // Verify NotRequired cells exist on MATH rows for exams 3..5 and are excluded from KPIs
        ExamPaperTrackingRow mathRow = full.FilteredRows.Single(r => r.AssignmentId == 10);
        Assert.Equal(ExamPaperCellStatus.Pending, mathRow.Cells[0].Status);
        Assert.Equal(ExamPaperCellStatus.Pending, mathRow.Cells[1].Status);
        Assert.Equal(ExamPaperCellStatus.NotRequired, mathRow.Cells[2].Status);
        Assert.Equal(ExamPaperTrackingService.StatusNotRequiredLabel, mathRow.Cells[2].StatusText);

        // Record one receipt for MATH 1AC-1 Exam 1 => Received=1, Pending=8
        ExamPaperReceiptMutationResult rec = await service.RecordReceiptAsync(
            new RecordExamPaperReceiptRequest(SchoolYear, "1", "1AC-1", "MATH", 10, 1));
        Assert.True(rec.Ok);

        ExamPaperTrackingViewResult afterRecord = await service.LoadAsync(
            new ExamPaperTrackingFilter(SchoolYear, Cycle, "1"));
        Assert.Equal(9, afterRecord.Kpis.ExpectedCount);
        Assert.Equal(1, afterRecord.Kpis.ReceivedCount);
        Assert.Equal(8, afterRecord.Kpis.PendingCount);

        // Filter to Teacher 1 across his two sections => Expected=4, Received=1, Pending=3
        ExamPaperTrackingViewResult teacherFiltered = await service.LoadAsync(
            new ExamPaperTrackingFilter(SchoolYear, Cycle, "1", TeacherId: 1));
        Assert.Equal(2, teacherFiltered.FilteredRows.Count);
        Assert.Equal(4, teacherFiltered.Kpis.ExpectedCount);
        Assert.Equal(1, teacherFiltered.Kpis.ReceivedCount);
        Assert.Equal(3, teacherFiltered.Kpis.PendingCount);

        // Filter to 1AC-1 only => MATH(2) + FR(5) + TECH(missing) => Expected=7, Received=1, Pending=6
        ExamPaperTrackingViewResult sectionFiltered = await service.LoadAsync(
            new ExamPaperTrackingFilter(SchoolYear, Cycle, "1", Section: "1AC-1"));
        Assert.Equal(7, sectionFiltered.Kpis.ExpectedCount);
        Assert.Equal(1, sectionFiltered.Kpis.ReceivedCount);
        Assert.Equal(6, sectionFiltered.Kpis.PendingCount);
    }

    [Fact]
    public async Task HistoricalTraceabilityPreservedWhenRuleShrinksOrAssignmentChanges()
    {
        var repo = new InMemoryReceiptRepo
        {
            Assignments =
            [
                new(10, 1, "الأستاذ القديم", SchoolYear, Cycle, "1AC", "الأولى إعدادي", "1AC-1", "MATH", "الرياضيات", AssignmentConfidence.Confirmed, false),
                new(20, 2, "الأستاذ الجديد", SchoolYear, Cycle, "1AC", "الأولى إعدادي", "1AC-1", "MATH", "الرياضيات", AssignmentConfidence.Confirmed, true),
                new(30, 3, "أستاذة الفيزياء", SchoolYear, Cycle, "1AC", "الأولى إعدادي", "1AC-1", "PC", "الفيزياء والكيمياء", AssignmentConfidence.Confirmed, true),
            ],
            ActiveSections = [new("1AC-1", "1AC", "الأولى إعدادي")],
            Receipts =
            [
                // Receipt recorded under deactivated assignment 10
                new ExamPaperReceipt
                {
                    Id = 100,
                    SchoolYear = SchoolYear,
                    CycleCode = Cycle,
                    Semester = "1",
                    Section = "1AC-1",
                    LevelCode = "1AC",
                    SubjectCode = "MATH",
                    SubjectLabel = "الرياضيات",
                    AssignmentId = 10,
                    TeacherId = 1,
                    TeacherNameSnapshot = "الأستاذ القديم",
                    ExamNumber = 1,
                    ExpectedExamCountAtRecord = 2,
                    Status = ExamPaperReceiptStatus.Received,
                    ReceivedAt = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc),
                    RecordedByUserId = 1,
                    RecordedByUserName = "admin",
                    UpdatedAt = new DateTime(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc),
                },
                // Receipt recorded for PC Exam 3 when expected count was 3, now rule shrunk to 2
                new ExamPaperReceipt
                {
                    Id = 101,
                    SchoolYear = SchoolYear,
                    CycleCode = Cycle,
                    Semester = "1",
                    Section = "1AC-1",
                    LevelCode = "1AC",
                    SubjectCode = "PC",
                    SubjectLabel = "الفيزياء والكيمياء",
                    AssignmentId = 30,
                    TeacherId = 3,
                    TeacherNameSnapshot = "أستاذة الفيزياء",
                    ExamNumber = 3,
                    ExpectedExamCountAtRecord = 3,
                    Status = ExamPaperReceiptStatus.Received,
                    ReceivedAt = new DateTime(2026, 11, 2, 10, 0, 0, DateTimeKind.Utc),
                    RecordedByUserId = 1,
                    RecordedByUserName = "admin",
                    UpdatedAt = new DateTime(2026, 11, 2, 10, 0, 0, DateTimeKind.Utc),
                },
            ],
        };

        var rules = new FakeRuleStore(
        [
            new ExamCountRuleRow { Id = 1, RuleSetId = 1, CycleCode = Cycle, LevelCode = "1AC", SubjectCode = "MATH", ExamCount = 2 },
            new ExamCountRuleRow { Id = 2, RuleSetId = 1, CycleCode = Cycle, LevelCode = "1AC", SubjectCode = "PC", ExamCount = 2 },
        ]);

        ExamPaperTrackingService service = CreateService(repo, rules);
        ExamPaperTrackingViewResult view = await service.LoadAsync(new ExamPaperTrackingFilter(SchoolYear, Cycle, "1"));

        // New assignment 20 starts pending (not attributed old teacher's receipt)
        ExamPaperTrackingRow newMathRow = view.AllRows.Single(r => r.AssignmentId == 20);
        Assert.Equal(2, newMathRow.RowPendingCount);
        Assert.Equal(0, newMathRow.RowReceivedCount);

        // Old assignment 10 remains visible as orphaned historical review row
        ExamPaperTrackingRow orphanedRow = view.AllRows.Single(r => r.AssignmentId == 10);
        Assert.True(orphanedRow.IsOrphanedHistorical);
        Assert.True(orphanedRow.HasMissingData);
        Assert.Equal(ExamPaperCellStatus.MissingData, orphanedRow.Cells[0].Status);

        // PC Exam 3 appears as MissingData/NeedsReview with drift reason rather than vanishing
        ExamPaperTrackingRow pcRow = view.AllRows.Single(r => r.AssignmentId == 30);
        Assert.Equal(ExamPaperCellStatus.MissingData, pcRow.Cells[2].Status);
        Assert.True(pcRow.Cells[2].NeedsReview);
        Assert.Contains("العدد الحالي", pcRow.Cells[2].ReviewReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EnforcesPermissionsClosedYearAndReasonRequirements()
    {
        var repo = new InMemoryReceiptRepo
        {
            Assignments =
            [
                new(10, 1, "الأستاذ أحمد", SchoolYear, Cycle, "1AC", "الأولى إعدادي", "1AC-1", "MATH", "الرياضيات", AssignmentConfidence.Confirmed, true),
            ],
            ActiveSections = [new("1AC-1", "1AC", "الأولى إعدادي")],
        };
        var rules = new FakeRuleStore(
        [
            new ExamCountRuleRow { Id = 1, RuleSetId = 1, CycleCode = Cycle, LevelCode = "1AC", SubjectCode = "MATH", ExamCount = 2 },
        ]);

        // Viewer cannot write
        ExamPaperTrackingService viewerService = CreateService(repo, rules, role: Roles.Specialiste);
        Assert.True(viewerService.EvaluateWriteAccess(SchoolYear).IsRefused);
        await Assert.ThrowsAsync<AuthorizationException>(() =>
            viewerService.RecordReceiptAsync(new RecordExamPaperReceiptRequest(SchoolYear, "1", "1AC-1", "MATH", 10, 1)));

        // Closed year blocks write even for Principal
        ExamPaperTrackingService closedYearService = CreateService(repo, rules, role: Roles.Directeur, isClosed: true);
        AcademicWriteDecision decision = closedYearService.EvaluateWriteAccess(SchoolYear);
        Assert.True(decision.IsRefused);
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, decision.Code);
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            closedYearService.RecordReceiptAsync(new RecordExamPaperReceiptRequest(SchoolYear, "1", "1AC-1", "MATH", 10, 1)));

        // Open year Principal: cannot record exam 3 (NotRequired) and cannot correct without reason
        ExamPaperTrackingService principalService = CreateService(repo, rules, role: Roles.Directeur);
        BusinessRuleException notReqEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            principalService.RecordReceiptAsync(new RecordExamPaperReceiptRequest(SchoolYear, "1", "1AC-1", "MATH", 10, 3)));
        Assert.Equal(ExamPaperTrackingErrorCodes.InvalidExamNumber, notReqEx.Code);

        ExamPaperReceiptMutationResult rec = await principalService.RecordReceiptAsync(
            new RecordExamPaperReceiptRequest(SchoolYear, "1", "1AC-1", "MATH", 10, 1));
        Assert.True(rec.Ok);

        BusinessRuleException reasonEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            principalService.CorrectReceiptAsync(new CorrectExamPaperReceiptRequest(
                rec.Receipt!.Id, SchoolYear, "1", "1AC-1", "MATH", 10,
                ExamPaperReceiptStatus.RevertedToPending, "   ", rec.Receipt.UpdatedAt)));
        Assert.Equal(ExamPaperTrackingErrorCodes.ReasonRequired, reasonEx.Code);
    }

    [Fact]
    public async Task LoadRejectsUnauthorizedRoleCrossCycleAndExcludesNonExamSubjects()
    {
        var repo = new InMemoryReceiptRepo
        {
            Assignments =
            [
                new(10, 1, "الأستاذ أحمد", SchoolYear, Cycle, "1AC", "الأولى إعدادي", "1AC-1", "MATH", "الرياضيات", AssignmentConfidence.Confirmed, true),
                new(11, 2, "الحارس العام", SchoolYear, Cycle, "1AC", "الأولى إعدادي", "1AC-1", "CONDUCT", "المواظبة والسلوك", AssignmentConfidence.Confirmed, true),
            ],
            ActiveSections = [new("1AC-1", "1AC", "الأولى إعدادي")],
        };
        var rules = new FakeRuleStore(
        [
            new ExamCountRuleRow { Id = 1, RuleSetId = 1, CycleCode = Cycle, LevelCode = "1AC", SubjectCode = "MATH", ExamCount = 2 },
        ]);

        // Teacher cannot view exam-paper-tracking page
        ExamPaperTrackingService teacherService = CreateService(repo, rules, role: Roles.Specialiste);
        await Assert.ThrowsAsync<AuthorizationException>(() =>
            teacherService.LoadAsync(new ExamPaperTrackingFilter(SchoolYear, Cycle, "1")));

        // Cross-cycle read is rejected
        ExamPaperTrackingService principalService = CreateService(repo, rules, role: Roles.Directeur);
        BusinessRuleException cycleEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            principalService.LoadAsync(new ExamPaperTrackingFilter(SchoolYear, CycleCodes.Qualifiant, "1")));
        Assert.Equal("CYCLE_SCOPE_MISMATCH", cycleEx.Code);

        // Non-exam subject (CONDUCT) is excluded from expected rows & rejected on write
        ExamPaperTrackingViewResult view = await principalService.LoadAsync(
            new ExamPaperTrackingFilter(SchoolYear, Cycle, "1"));
        Assert.Single(view.AllRows);
        Assert.Equal("MATH", view.AllRows[0].SubjectCode);
        Assert.Equal(0, view.Kpis.MissingDataRowsCount);

        BusinessRuleException nonExamEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            principalService.RecordReceiptAsync(new RecordExamPaperReceiptRequest(SchoolYear, "1", "1AC-1", "CONDUCT", 11, 1)));
        Assert.Equal(ExamPaperTrackingErrorCodes.InvalidScope, nonExamEx.Code);
    }

    private static ExamPaperTrackingService CreateService(
        InMemoryReceiptRepo repo,
        FakeRuleStore rules,
        string role = Roles.Directeur,
        bool isClosed = false)
    {
        var clock = new FixedSchoolClock();
        var actor = new FixedActor(new ActorContext(42, Cycle, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { role }, "user-42"));
        var snapshot = new FixedCalendarSnapshot(isClosed);
        var guard = new AcademicWriteGuard(actor, snapshot, clock);
        return new ExamPaperTrackingService(repo, rules, actor, guard);
    }

    private sealed class FixedSchoolClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
    }

    private sealed class FixedActor(ActorContext current) : IActorProvider
    {
        public ActorContext Current => current;
    }

    private sealed class FixedCalendarSnapshot(bool isClosed) : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) => isClosed;
    }

    private sealed class FakeRuleStore(IReadOnlyList<ExamCountRuleRow> examCounts) : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<RuleSetPayload?>(new RuleSetPayload
            {
                RuleSet = new StageRuleSet { Id = 1, SchoolYear = schoolYear, Revision = 1, Status = RuleSetStatuses.Active },
                ExamCounts = examCounts,
            });

        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            GetActiveAsync(schoolYear, cycleCode, ct);
    }

    private sealed class InMemoryReceiptRepo : IExamPaperReceiptRepository
    {
        private int _nextId = 1000;
        private int _nextEventId = 1;
        public List<ExamPaperTrackingAssignmentSource> Assignments { get; set; } = [];
        public List<ExamPaperTrackingSectionInfo> ActiveSections { get; set; } = [];
        public List<ExamPaperReceipt> Receipts { get; set; } = [];
        public List<ExamPaperReceiptEvent> Events { get; set; } = [];

        public Task<ExamPaperTrackingSnapshotData> LoadScopeDataAsync(string schoolYear, string cycleCode, string semester, CancellationToken ct = default)
        {
            List<ExamPaperReceipt> scoped = Receipts
                .Where(r => r.SchoolYear == schoolYear && r.CycleCode == cycleCode && r.Semester == semester && r.DeletedAt == null)
                .ToList();
            Dictionary<int, IReadOnlyList<ExamPaperReceiptEvent>> eventMap = Events
                .GroupBy(e => e.ReceiptId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<ExamPaperReceiptEvent>)g.ToList());
            return Task.FromResult(new ExamPaperTrackingSnapshotData(Assignments, ActiveSections, scoped, eventMap));
        }

        public Task<ExamPaperReceiptMutationResult> RecordReceiptAsync(RecordExamPaperReceiptCommand command, CancellationToken ct = default)
        {
            ExamPaperReceipt? existing = Receipts.FirstOrDefault(r =>
                r.SchoolYear == command.SchoolYear
                && r.CycleCode == command.CycleCode
                && r.Semester == command.Semester
                && r.Section == command.Section
                && r.SubjectCode == command.SubjectCode
                && r.AssignmentId == command.AssignmentId
                && r.ExamNumber == command.ExamNumber);

            if (existing is not null)
            {
                return Task.FromResult(new ExamPaperReceiptMutationResult(false, true, ExamPaperTrackingErrorCodes.Duplicate, "مكرر", existing, []));
            }

            var now = new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc);
            var created = new ExamPaperReceipt
            {
                Id = _nextId++,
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
                CreatedAt = now,
                UpdatedAt = now,
            };
            Receipts.Add(created);
            var evt = new ExamPaperReceiptEvent
            {
                Id = _nextEventId++,
                ReceiptId = created.Id,
                SchoolYear = created.SchoolYear,
                CycleCode = command.CycleCode,
                Action = ExamPaperReceiptEventActions.Recorded,
                NewStatus = ExamPaperReceiptStatus.Received,
                ActorUserId = command.ActorUserId,
                ActorUserName = command.ActorUserName,
                OccurredAt = now,
            };
            Events.Add(evt);
            return Task.FromResult(new ExamPaperReceiptMutationResult(true, false, null, null, created, [evt]));
        }

        public Task<ExamPaperReceiptMutationResult> CorrectReceiptAsync(CorrectExamPaperReceiptCommand command, CancellationToken ct = default)
        {
            ExamPaperReceipt? existing = Receipts.FirstOrDefault(r => r.Id == command.ReceiptId);
            if (existing is null || existing.UpdatedAt != command.ExpectedUpdatedAt)
            {
                return Task.FromResult(new ExamPaperReceiptMutationResult(false, true, ExamPaperTrackingErrorCodes.Conflict, "تعارض", existing, []));
            }

            var now = existing.UpdatedAt.AddMinutes(1);
            string prev = existing.Status;
            existing.Status = command.TargetStatus;
            existing.CorrectedAt = now;
            existing.CorrectedByUserId = command.ActorUserId;
            existing.CorrectedByUserName = command.ActorUserName;
            existing.CorrectionReason = command.Reason;
            existing.UpdatedAt = now;
            var evt = new ExamPaperReceiptEvent
            {
                Id = _nextEventId++,
                ReceiptId = existing.Id,
                SchoolYear = existing.SchoolYear,
                CycleCode = command.CycleCode,
                Action = ExamPaperReceiptEventActions.Corrected,
                PreviousStatus = prev,
                NewStatus = command.TargetStatus,
                ActorUserId = command.ActorUserId,
                ActorUserName = command.ActorUserName,
                OccurredAt = now,
                Reason = command.Reason,
            };
            Events.Add(evt);
            return Task.FromResult(new ExamPaperReceiptMutationResult(true, false, null, null, existing, [evt]));
        }
    }
}
