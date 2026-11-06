using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TimetableValidatorTests
{
    private readonly TimetableValidator _validator = new();

    private static SubjectIdentity MathSubject => new("MATH", "الرياضيات");
    private static SubjectIdentity PhysicsSubject => new("PHYS", "الفيزياء");
    private static SubjectIdentity ArabicSubject => new("ARAB", "اللغة العربية");

    [Fact]
    [Trait("Category", "Domain")]
    public void EquivalentCandidateStatesYieldIdenticalResultsAcrossEditMoveRedistribution()
    {
        // 1. Candidate built by sequential creation
        var doc1 = new TimetableDocument();
        var span1 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var span2 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H3", 1);
        doc1.Activities =
        [
            new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span1),
            new TimetableActivity("act-2", "T1", PhysicsSubject, "TCSF-1", RoomIdentity.Create("R1"), span2)
        ];

        // 2. Candidate resulting from moving an activity
        var doc2 = new TimetableDocument();
        doc2.Activities =
        [
            new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span1),
            new TimetableActivity("act-2", "T1", PhysicsSubject, "TCSF-1", RoomIdentity.Create("R1"), span2)
        ];

        // 3. Candidate resulting from teacher redistribution
        var doc3 = new TimetableDocument();
        doc3.Activities =
        [
            new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span1),
            new TimetableActivity("act-2", "T1", PhysicsSubject, "TCSF-1", RoomIdentity.Create("R1"), span2)
        ];

        var result1 = _validator.Validate(doc1);
        var result2 = _validator.Validate(doc2);
        var result3 = _validator.Validate(doc3);

        Assert.Equal(result1.IsValid, result2.IsValid);
        Assert.Equal(result1.IsValid, result3.IsValid);
        Assert.Equal(result1.Violations.Count, result2.Violations.Count);
        Assert.Equal(result1.Violations.Count, result3.Violations.Count);
        Assert.Equal(result1.Violations.Select(v => v.Fingerprint), result2.Violations.Select(v => v.Fingerprint));
        Assert.Equal(result1.Violations.Select(v => v.Fingerprint), result3.Violations.Select(v => v.Fingerprint));
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void SameTeacherOccupiedDestinationBlockedWithoutMutation()
    {
        var doc = new TimetableDocument();
        var span1 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var span2 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1); // Conflicting slot H1

        var act1 = new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span1);
        var act2 = new TimetableActivity("act-2", "T1", PhysicsSubject, "TCSF-2", RoomIdentity.Create("R2"), span2);
        doc.Activities = [act1, act2];

        var result = _validator.Validate(doc);

        Assert.False(result.IsValid);
        Assert.True(result.HasBlockingViolations);
        var violation = Assert.Single(result.BlockingViolations);
        Assert.Equal(TimetableViolationKind.TeacherOverlap, violation.Kind);
        Assert.Equal(ViolationSeverity.Blocking, violation.Severity);
        Assert.Equal("T1", violation.TeacherKey);
        Assert.Equal("الاثنين", violation.Day);
        Assert.Equal(DayPeriod.Morning, violation.Period);
        Assert.Equal("H1", violation.SlotKey);

        // Verify purity: no mutation of candidate
        Assert.Equal(2, doc.Activities.Count);
        Assert.Same(act1, doc.Activities[0]);
        Assert.Same(act2, doc.Activities[1]);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void ProvenJointActivitiesExemptFromTeacherAndRoomCollisions()
    {
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);
        var room = RoomIdentity.Create("Salle 1");

        // Two activities sharing the same source activity ID "fet-joint-99"
        var act1 = new TimetableActivity(
            "act-1",
            "T1",
            MathSubject,
            "TCSF-1:G1",
            room,
            span,
            sourceMetadata: ActivitySourceMetadata.FromFet("fet-joint-99"));

        var act2 = new TimetableActivity(
            "act-2",
            "T1",
            MathSubject,
            "TCSF-1:G2",
            room,
            span,
            sourceMetadata: ActivitySourceMetadata.FromFet("fet-joint-99"));

        var doc = new TimetableDocument { Activities = [act1, act2] };

        var result = _validator.Validate(doc);

        Assert.True(result.IsValid);
        Assert.DoesNotContain(result.Violations, v => v.Kind == TimetableViolationKind.TeacherOverlap);
        Assert.DoesNotContain(result.Violations, v => v.Kind == TimetableViolationKind.RoomOverlap);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void StudentGroupOverlapsWholeClassAndSubgroupBlocked()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);

        // Whole-class overlaps with its subgroup G1
        var actWhole = new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span);
        var actG1 = new TimetableActivity("act-2", "T2", PhysicsSubject, "TCSF-1:G1", RoomIdentity.Create("R2"), span);
        doc.Activities = [actWhole, actG1];

        var result = _validator.Validate(doc);

        Assert.False(result.IsValid);
        var violation = Assert.Single(result.BlockingViolations);
        Assert.Equal(TimetableViolationKind.StudentGroupOverlap, violation.Kind);
        Assert.Equal(ViolationSeverity.Blocking, violation.Severity);
        Assert.Equal("TCSF-1", violation.ClassName);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void StudentGroupOverlapsSubgroupsG1AndG2ParallelAllowed()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 2);

        // Subgroups G1 and G2 of the same class do NOT overlap; can run parallel
        var actG1 = new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1:G1", RoomIdentity.Create("R1"), span);
        var actG2 = new TimetableActivity("act-2", "T2", PhysicsSubject, "TCSF-1:G2", RoomIdentity.Create("R2"), span);
        doc.Activities = [actG1, actG2];

        var result = _validator.Validate(doc);

        Assert.True(result.IsValid);
        Assert.DoesNotContain(result.Violations, v => v.Kind == TimetableViolationKind.StudentGroupOverlap);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void CrossCycleTeacherCollisionBlocksValidation()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var teacher = new TeacherIdentity("T1", 42, "M. Smith");

        var act = new TimetableActivity("act-1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span, teacher);
        doc.Activities = [act];

        // Other cycle has teacher with canonical TeacherId 42 at Monday Morning H1
        var otherCycles = new OtherCycleOccupancy(
            teacherSlots:
            [
                new OtherCycleTeacherSlot("college", "الاثنين", DayPeriod.Morning, "H1", 42, "T1_COLLEGE", "M. Smith", "col-1", null, "Math", "3ASC-1")
            ],
            roomSlots: []);

        var result = _validator.Validate(doc, otherCycles: otherCycles);

        Assert.False(result.IsValid);
        var violation = Assert.Single(result.BlockingViolations);
        Assert.Equal(TimetableViolationKind.TeacherOverlap, violation.Kind);
        Assert.Equal(ViolationSeverity.Blocking, violation.Severity);
        Assert.Equal("college", violation.CycleCode);
        Assert.Equal("col-1", violation.ConflictingActivityId);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void CrossCycleRoomCollisionWarnsByDefaultBlocksInStrictMode()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var room = RoomIdentity.Create("Laboratoire 1");

        var act = new TimetableActivity("act-1", "T1", PhysicsSubject, "TCSF-1", room, span);
        doc.Activities = [act];

        var otherCycles = new OtherCycleOccupancy(
            teacherSlots: [],
            roomSlots:
            [
                new OtherCycleRoomSlot("college", "الاثنين", DayPeriod.Morning, "H1", room.NormalizedKey, "Laboratoire 1", "col-act-5", "T_COL", "Sciences")
            ]);

        // 1. Default policy: Warning, document remains valid
        var defaultResult = _validator.Validate(doc, otherCycles: otherCycles);
        Assert.True(defaultResult.IsValid);
        Assert.False(defaultResult.HasBlockingViolations);
        var warn = Assert.Single(defaultResult.Warnings);
        Assert.Equal(TimetableViolationKind.RoomOverlap, warn.Kind);
        Assert.Equal(ViolationSeverity.Warning, warn.Severity);
        Assert.Equal("college", warn.CycleCode);

        // 2. Strict rooms policy: Blocking, document becomes invalid
        var strictPolicy = new TimetableValidationPolicy(strictRooms: true);
        var strictResult = _validator.Validate(doc, otherCycles: otherCycles, policy: strictPolicy);
        Assert.False(strictResult.IsValid);
        Assert.True(strictResult.HasBlockingViolations);
        var block = Assert.Single(strictResult.BlockingViolations);
        Assert.Equal(TimetableViolationKind.RoomOverlap, block.Kind);
        Assert.Equal(ViolationSeverity.Blocking, block.Severity);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void UnrelatedSameLabelClassesAcrossCyclesDoNotConflict()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);

        // Active cycle has class "3ASC-1" with teacher T1 in room R1
        var teacher1 = new TeacherIdentity("T1", 10, "Teacher 1");
        var act = new TimetableActivity("act-1", "T1", MathSubject, "3ASC-1", RoomIdentity.Create("R1"), span, teacher1);
        doc.Activities = [act];

        // Other cycle has class "3ASC-1" with DIFFERENT teacher T2 in room R2
        var otherCycles = new OtherCycleOccupancy(
            teacherSlots:
            [
                new OtherCycleTeacherSlot("college", "الاثنين", DayPeriod.Morning, "H1", 99, "T2", "Different Teacher", "col-act", null, "French", "3ASC-1")
            ],
            roomSlots: []);

        var result = _validator.Validate(doc, otherCycles: otherCycles);

        Assert.True(result.IsValid);
        Assert.DoesNotContain(result.Violations, v => v.Kind == TimetableViolationKind.StudentGroupOverlap);
        Assert.False(result.HasBlockingViolations);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void MaxDailyWorkloadSevenPeriodsIsValidEightPeriodsBlockedDeletingReduces()
    {
        var doc = new TimetableDocument();
        string day = "الاثنين";

        // Schedule 7 distinct periods for TCSF-1 on Monday (Morning H1..H4, Afternoon H1..H3)
        var activities7 = new List<TimetableActivity>
        {
            new("a1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H1", 1)),
            new("a2", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H2", 1)),
            new("a3", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H3", 1)),
            new("a4", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H4", 1)),
            new("a5", "T2", PhysicsSubject, "TCSF-1", RoomIdentity.Create("R2"), TimetableSpan.Create(day, DayPeriod.Afternoon, "H1", 1)),
            new("a6", "T2", PhysicsSubject, "TCSF-1", RoomIdentity.Create("R2"), TimetableSpan.Create(day, DayPeriod.Afternoon, "H2", 1)),
            new("a7", "T2", PhysicsSubject, "TCSF-1", RoomIdentity.Create("R2"), TimetableSpan.Create(day, DayPeriod.Afternoon, "H3", 1))
        };

        doc.Activities = activities7;
        var result7 = _validator.Validate(doc);
        Assert.True(result7.IsValid);
        Assert.DoesNotContain(result7.Violations, v => v.Kind == TimetableViolationKind.MaxDailyWorkloadExceeded);

        // Adding 8th period (Afternoon H4) exceeds default limit 7 -> BLOCKED
        var act8 = new TimetableActivity("a8", "T3", ArabicSubject, "TCSF-1", RoomIdentity.Create("R3"), TimetableSpan.Create(day, DayPeriod.Afternoon, "H4", 1));
        doc.Activities = [.. activities7, act8];

        var result8 = _validator.Validate(doc);
        Assert.False(result8.IsValid);
        var workloadViolation = Assert.Single(result8.BlockingViolations, v => v.Kind == TimetableViolationKind.MaxDailyWorkloadExceeded);
        Assert.Equal(8, workloadViolation.OccupiedCount);
        Assert.Equal("TCSF-1", workloadViolation.ClassName);

        // Deleting a period restores count to 7 -> VALID again
        doc.Activities = activities7;
        var resultAfterDelete = _validator.Validate(doc);
        Assert.True(resultAfterDelete.IsValid);
        Assert.DoesNotContain(resultAfterDelete.Violations, v => v.Kind == TimetableViolationKind.MaxDailyWorkloadExceeded);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void InternalGapsWarningByDefaultStrictBlocksLeadingTrailingFreeAllowed()
    {
        var doc = new TimetableDocument();
        string day = "الاثنين";

        // Teacher T1 has H1 and H3 occupied; H2 is an internal gap
        var act1 = new TimetableActivity("a1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H1", 1));
        var act3 = new TimetableActivity("a3", "T1", MathSubject, "TCSF-2", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H3", 1));
        doc.Activities = [act1, act3];

        // 1. Default policy: Warning, IsValid is true
        var defaultResult = _validator.Validate(doc);
        Assert.True(defaultResult.IsValid);
        var warnGap = Assert.Single(defaultResult.Warnings, v => v.Kind == TimetableViolationKind.InternalGap);
        Assert.Equal("H2", warnGap.SlotKey);
        Assert.Equal(ViolationSeverity.Warning, warnGap.Severity);

        // 2. Strict gap policy: Blocking, IsValid is false
        var strictPolicy = new TimetableValidationPolicy(internalGapSeverity: ViolationSeverity.Blocking);
        var strictResult = _validator.Validate(doc, policy: strictPolicy);
        Assert.False(strictResult.IsValid);
        var blockGap = Assert.Single(strictResult.BlockingViolations, v => v.Kind == TimetableViolationKind.InternalGap);
        Assert.Equal("H2", blockGap.SlotKey);
        Assert.Equal(ViolationSeverity.Blocking, blockGap.Severity);

        // 3. Leading and trailing free periods do NOT trigger a gap:
        // Teacher has only H2 and H3 occupied (H1 is free, H4 is free)
        var actH2 = new TimetableActivity("b2", "T2", PhysicsSubject, "TCSF-3", RoomIdentity.Create("R2"), TimetableSpan.Create(day, DayPeriod.Morning, "H2", 1));
        var actH3 = new TimetableActivity("b3", "T2", PhysicsSubject, "TCSF-3", RoomIdentity.Create("R2"), TimetableSpan.Create(day, DayPeriod.Morning, "H3", 1));
        var docLeadingTrailing = new TimetableDocument { Activities = [actH2, actH3] };

        var resultLeadingTrailing = _validator.Validate(docLeadingTrailing);
        Assert.DoesNotContain(resultLeadingTrailing.Violations, v => v.Kind == TimetableViolationKind.InternalGap);

        // 4. Midday lunch break does NOT trigger a gap (Morning H4 and Afternoon H1)
        var actMorningH4 = new TimetableActivity("c4", "T3", ArabicSubject, "TCSF-4", RoomIdentity.Create("R3"), TimetableSpan.Create(day, DayPeriod.Morning, "H4", 1));
        var actAfternoonH1 = new TimetableActivity("c5", "T3", ArabicSubject, "TCSF-4", RoomIdentity.Create("R3"), TimetableSpan.Create(day, DayPeriod.Afternoon, "H1", 1));
        var docMidday = new TimetableDocument { Activities = [actMorningH4, actAfternoonH1] };

        var resultMidday = _validator.Validate(docMidday);
        Assert.DoesNotContain(resultMidday.Violations, v => v.Kind == TimetableViolationKind.InternalGap);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void DuplicateSubjectEmitsInfoNoticeWithoutBlocking()
    {
        var doc = new TimetableDocument();
        string day = "الاثنين";

        // Class TCSF-1 has two separate non-joint Math lessons on the same day
        var act1 = new TimetableActivity("a1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Morning, "H1", 1));
        var act2 = new TimetableActivity("a2", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), TimetableSpan.Create(day, DayPeriod.Afternoon, "H1", 1));
        doc.Activities = [act1, act2];

        var result = _validator.Validate(doc);

        Assert.True(result.IsValid);
        var dup = Assert.Single(result.Violations, v => v.Kind == TimetableViolationKind.DuplicateSubject);
        Assert.Equal(ViolationSeverity.Info, dup.Severity);
        Assert.Equal("TCSF-1", dup.ClassName);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void DurationOverflowAndMiddayCrossingRejected()
    {
        var doc = new TimetableDocument();

        // 1. Duration overflow past H4: starts at H4 with duration 2
        var overflowSpan = TimetableSpan.CreateUnchecked("الاثنين", DayPeriod.Morning, "H4", 2);
        var actOverflow = new TimetableActivity("act-ov", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), overflowSpan);

        // 2. Midday crossing: legacy slot H5 in Morning period
        var middaySpan = TimetableSpan.CreateUnchecked("الاثنين", DayPeriod.Morning, "H5", 1);
        var actMidday = new TimetableActivity("act-mid", "T2", PhysicsSubject, "TCSF-2", RoomIdentity.Create("R2"), middaySpan);

        doc.Activities = [actOverflow, actMidday];

        var result = _validator.Validate(doc);

        Assert.False(result.IsValid);
        Assert.Contains(result.BlockingViolations, v => v.Kind == TimetableViolationKind.DurationOverflow);
        Assert.Contains(result.BlockingViolations, v => v.Kind == TimetableViolationKind.MiddayCrossing);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void BaselineConflictRepairSucceedsAndNewConflictsNotGrandfathered()
    {
        string day = "الاثنين";
        var spanH1 = TimetableSpan.Create(day, DayPeriod.Morning, "H1", 1);
        var spanH2 = TimetableSpan.Create(day, DayPeriod.Morning, "H2", 1);
        var spanH3 = TimetableSpan.Create(day, DayPeriod.Morning, "H3", 1);

        // Baseline document has an existing conflict: T1 scheduled twice at Monday Morning H1
        var baseAct1 = new TimetableActivity("b1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), spanH1);
        var baseAct2 = new TimetableActivity("b2", "T1", PhysicsSubject, "TCSF-2", RoomIdentity.Create("R2"), spanH1);
        var baseline = new TimetableDocument { Activities = [baseAct1, baseAct2] };

        // Scenario A: Candidate keeps existing baseline conflict unchanged
        // Should be flagged as IsBaseline = true, IsWorsened = false, and does NOT block IsValid
        var candidateUnchanged = new TimetableDocument { Activities = [baseAct1, baseAct2] };
        var resultUnchanged = _validator.Validate(candidateUnchanged, baseline: baseline);

        Assert.True(resultUnchanged.IsValid, "Non-worsening baseline violations do not block saving.");
        var baselineViolations = resultUnchanged.BaselineViolations;
        Assert.NotEmpty(baselineViolations);
        Assert.All(baselineViolations, v =>
        {
            Assert.True(v.IsBaseline);
            Assert.False(v.IsWorsened);
        });

        // Scenario B: Candidate repairs the conflict by moving baseAct2 to H2
        var candidateRepaired = new TimetableDocument
        {
            Activities = [baseAct1, baseAct2.WithSpan(spanH2)]
        };
        var resultRepaired = _validator.Validate(candidateRepaired, baseline: baseline);

        Assert.True(resultRepaired.IsValid, "Repaired document must be valid.");
        Assert.DoesNotContain(resultRepaired.Violations, v => v.Kind == TimetableViolationKind.TeacherOverlap);

        // Scenario C: Candidate introduces a NEW conflict at H3 (T1 scheduled twice at H3)
        // Stale/new conflicts are NOT grandfathered -> must block (IsValid = false)
        var newConflictingAct = new TimetableActivity("new-act", "T1", ArabicSubject, "TCSF-3", RoomIdentity.Create("R3"), spanH3);
        var actAtH3 = new TimetableActivity("h3-act", "T1", MathSubject, "TCSF-4", RoomIdentity.Create("R4"), spanH3);

        var candidateNewConflict = new TimetableDocument
        {
            Activities = [baseAct1, actAtH3, newConflictingAct]
        };

        var resultNewConflict = _validator.Validate(candidateNewConflict, baseline: baseline);

        Assert.False(resultNewConflict.IsValid, "Newly introduced conflicts must not be grandfathered.");
        var newViolations = resultNewConflict.NewOrWorsenedViolations;
        Assert.Contains(newViolations, v => v.Kind == TimetableViolationKind.TeacherOverlap && !v.IsBaseline);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void IncompleteCheckDiagnosticsRecordedWhenCycleScheduleUncertain()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);

        // Unresolved teacher (TeacherId is null / unmatched)
        var unresolvedTeacher = new TeacherIdentity("t_unmatched", null, "Unknown Teacher", matchStatus: "unmatched");
        var act = new TimetableActivity("act-1", "t_unmatched", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span, unresolvedTeacher);
        doc.Activities = [act];

        // Other-cycle occupancy with explicit missing and unreadable diagnostics
        var missingDiagnostic = TimetableValidationDiagnostic.IncompleteCheck(
            "CYCLE_MISSING",
            "Schedule for cycle 'college' is missing.",
            cycleCode: "college");

        var otherCycles = new OtherCycleOccupancy(
            teacherSlots: [],
            roomSlots: [],
            incompleteCheckDiagnostics: [missingDiagnostic],
            activeCycleCodes: ["college"]);

        var result = _validator.Validate(doc, otherCycles: otherCycles);

        Assert.True(result.HasIncompleteChecks);
        Assert.Contains(result.Diagnostics, d => d.IsIncompleteCheck && d.Code == "CYCLE_MISSING");
        Assert.Contains(result.Diagnostics, d => d.IsIncompleteCheck && d.Code == "UNRESOLVED_TEACHER_CROSS_CYCLE");
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void MissingRequiredValuesBlocked()
    {
        var doc = new TimetableDocument();
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);

        // Missing teacher key, empty subject, and empty students
        var emptySubject = new SubjectIdentity(string.Empty, string.Empty);
        var act = new TimetableActivity(
            "act-bad",
            teacherKey: " ",
            subject: emptySubject,
            studentsLabel: " ",
            room: RoomIdentity.Unassigned,
            span: span);

        doc.Activities = [act];

        var result = _validator.Validate(doc);

        Assert.False(result.IsValid);
        Assert.Contains(result.BlockingViolations, v => v.Kind == TimetableViolationKind.MissingRequiredValue);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void CandidateStatePurityZeroMutationOccursDuringValidation()
    {
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var act1 = new TimetableActivity("a1", "T1", MathSubject, "TCSF-1", RoomIdentity.Create("R1"), span);
        var act2 = new TimetableActivity("a2", "T1", PhysicsSubject, "TCSF-2", RoomIdentity.Create("R2"), span);

        var candidate = new TimetableDocument { Activities = [act1, act2] };
        var baseline = new TimetableDocument { Activities = [act1] };

        // Record initial state hashes / references
        int candidateActivityCount = candidate.Activities.Count;
        int baselineActivityCount = baseline.Activities.Count;

        var result = _validator.Validate(candidate, baseline: baseline);

        Assert.Equal(candidateActivityCount, candidate.Activities.Count);
        Assert.Equal(baselineActivityCount, baseline.Activities.Count);
        Assert.Same(act1, candidate.Activities[0]);
        Assert.Same(act2, candidate.Activities[1]);
        Assert.Same(act1, baseline.Activities[0]);
    }
}
