using Pencil2.Application.Timetable;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TimetableValidatorPerformanceParityTests
{
    private readonly TimetableValidator _validator = new();

    private static SubjectIdentity MathSubject => new("MATH", "الرياضيات");
    private static SubjectIdentity PhysicsSubject => new("PHYS", "الفيزياء");
    private static SubjectIdentity FrenchSubject => new("FREN", "الفرنسية");

    private static TimetableActivity MakeActivity(
        string id,
        string teacherKey,
        int teacherId,
        SubjectIdentity subject,
        string studentsLabel,
        string roomLabel,
        TimetableSpan span)
    {
        return new TimetableActivity(
            id,
            teacherKey,
            subject,
            studentsLabel,
            RoomIdentity.Create(roomLabel),
            span,
            teacher: new TeacherIdentity(teacherKey, teacherId, teacherKey, matchStatus: "matched"));
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void OtherCycleOccupancyTeacherLookupMatchesByTeacherIdOrKeyCaseInsensitively()
    {
        var otherCycles = new OtherCycleOccupancy(
            teacherSlots:
            [
                new OtherCycleTeacherSlot("COLLEGE", "الاثنين", DayPeriod.Morning, "H1", 42, "T1_COLLEGE", "M. Smith", "col-1", null, "Math", "3ASC-1"),
                new OtherCycleTeacherSlot("COLLEGE", "الاثنين", DayPeriod.Morning, "H2", null, "T2_UNRESOLVED", "Mme. Martin", "col-2", null, "French", "3ASC-2")
            ],
            roomSlots: []);

        // 1. Match by TeacherId across day normalization ("monday" -> Arabic "الاثنين") and lower-case slotKey "h1"
        var teacher1 = new TeacherIdentity("DIFFERENT_LOCAL_KEY", 42, "M. Smith");
        var matchesById = otherCycles.FindTeacherOccupancy(teacher1, null, "monday", DayPeriod.Morning, "h1");
        var match1 = Assert.Single(matchesById);
        Assert.Equal("COLLEGE", match1.CycleCode);
        Assert.Equal("col-1", match1.ActivityId);

        // 2. Match by TeacherKey case-insensitively ("t2_unresolved" matching "T2_UNRESOLVED")
        var matchesByKey = otherCycles.FindTeacherOccupancy(null, "t2_unresolved", "الاثنين", DayPeriod.Morning, "H2");
        var match2 = Assert.Single(matchesByKey);
        Assert.Equal("col-2", match2.ActivityId);

        // 3. Different slot returns empty
        var noMatches = otherCycles.FindTeacherOccupancy(teacher1, null, "الاثنين", DayPeriod.Morning, "H3");
        Assert.Empty(noMatches);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void OtherCycleOccupancyRoomLookupMatchesNormalizedKeyAndIgnoresEmptyRoom()
    {
        var room = RoomIdentity.Create("Laboratoire 1");
        var otherCycles = new OtherCycleOccupancy(
            teacherSlots: [],
            roomSlots:
            [
                new OtherCycleRoomSlot("COLLEGE", "الاثنين", DayPeriod.Morning, "H1", room.NormalizedKey, "Laboratoire 1", "col-room-1", "T_COL", "Sciences", "3ASC-1")
            ]);

        // 1. Matches normalized room key
        var roomMatches = otherCycles.FindRoomOccupancy(room, "الاثنين", DayPeriod.Morning, "h1");
        var match = Assert.Single(roomMatches);
        Assert.Equal("col-room-1", match.ActivityId);

        // 2. Unassigned / empty room never collides
        var emptyMatches = otherCycles.FindRoomOccupancy(RoomIdentity.Unassigned, "الاثنين", DayPeriod.Morning, "H1");
        Assert.Empty(emptyMatches);

        // 3. Different room never collides
        var otherRoom = RoomIdentity.Create("Salle 42");
        var otherRoomMatches = otherCycles.FindRoomOccupancy(otherRoom, "الاثنين", DayPeriod.Morning, "H1");
        Assert.Empty(otherRoomMatches);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void BaselineCachingReturnsIdenticalViolationsAndLineageAcrossRepeatedCandidateValidations()
    {
        var baseline = new TimetableDocument();
        var spanBaseline1 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var spanBaseline2 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);

        var baseAct1 = MakeActivity("base-1", "T1", 1, MathSubject, "TCSF-1", "R1", spanBaseline1);
        var baseAct2 = MakeActivity("base-2", "T1", 1, PhysicsSubject, "TCSF-2", "R2", spanBaseline2);
        baseline.Activities = [baseAct1, baseAct2];

        var candidate = new TimetableDocument();
        var spanTue = TimetableSpan.Create("الثلاثاء", DayPeriod.Morning, "H1", 1);
        var candidateAct3 = MakeActivity("cand-3", "T2", 2, FrenchSubject, "TCSF-1", "R3", spanTue);
        candidate.Activities = [baseAct1, baseAct2, candidateAct3];

        TimetableValidationResult? previousResult = null;

        for (int i = 0; i < 10; i++)
        {
            var result = _validator.Validate(candidate, baseline: baseline);

            if (previousResult is not null)
            {
                Assert.Equal(previousResult.IsValid, result.IsValid);
                Assert.Equal(previousResult.Violations.Count, result.Violations.Count);
                Assert.Equal(
                    previousResult.Violations.Select(v => (v.Fingerprint, v.IsBaseline, v.IsWorsened)),
                    result.Violations.Select(v => (v.Fingerprint, v.IsBaseline, v.IsWorsened)));
            }

            var baselineViolation = Assert.Single(result.Violations);
            Assert.True(baselineViolation.IsBaseline);
            Assert.False(baselineViolation.IsWorsened);
            Assert.Equal(TimetableViolationKind.TeacherOverlap, baselineViolation.Kind);

            previousResult = result;
        }
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void BaselineCachingInvalidatesWhenValidationPolicyChanges()
    {
        var baseline = new TimetableDocument();
        var span1 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var span3 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H3", 1);

        var act1 = MakeActivity("act-1", "T1", 1, MathSubject, "TCSF-1", "R1", span1);
        var act2 = MakeActivity("act-2", "T1", 1, PhysicsSubject, "TCSF-1", "R1", span3);
        baseline.Activities = [act1, act2];

        var candidate = baseline.Clone();

        var defaultResult = _validator.Validate(candidate, baseline: baseline, policy: TimetableValidationPolicy.Default);
        Assert.Contains(defaultResult.Violations, v => v.Kind == TimetableViolationKind.InternalGap && v.Severity == ViolationSeverity.Warning);

        var strictPolicy = new TimetableValidationPolicy(internalGapSeverity: ViolationSeverity.Blocking);
        var strictResult = _validator.Validate(candidate, baseline: baseline, policy: strictPolicy);
        Assert.Contains(strictResult.Violations, v => v.Kind == TimetableViolationKind.InternalGap && v.Severity == ViolationSeverity.Blocking);

        var ignorePolicy = new TimetableValidationPolicy(internalGapSeverity: ViolationSeverity.Ignore);
        var ignoreResult = _validator.Validate(candidate, baseline: baseline, policy: ignorePolicy);
        Assert.DoesNotContain(ignoreResult.Violations, v => v.Kind == TimetableViolationKind.InternalGap);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void BaselineCachingInvalidatesWhenBaselineActivitiesMutated()
    {
        var baseline = new TimetableDocument();
        var span1 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var act1 = MakeActivity("act-1", "T1", 1, MathSubject, "TCSF-1", "R1", span1);
        baseline.Activities = [act1];

        var candidate = baseline.Clone();

        var initialResult = _validator.Validate(candidate, baseline: baseline);
        Assert.Empty(initialResult.Violations);

        var span2 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var act2 = MakeActivity("act-2", "T1", 1, PhysicsSubject, "TCSF-2", "R2", span2);
        baseline.Activities = [act1, act2];

        var updatedCandidate = baseline.Clone();
        var updatedResult = _validator.Validate(updatedCandidate, baseline: baseline);
        var violation = Assert.Single(updatedResult.Violations);
        Assert.True(violation.IsBaseline);
        Assert.Equal(TimetableViolationKind.TeacherOverlap, violation.Kind);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void PairwiseConflictsAllowParallelSubgroupsAndBlockWholeClassOverlap()
    {
        var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);

        var actG1 = MakeActivity("act-g1", "T1", 1, MathSubject, "TCSF-1:G1", "R1", span);
        var actG2 = MakeActivity("act-g2", "T2", 2, PhysicsSubject, "TCSF-1:G2", "R2", span);

        var docParallel = new TimetableDocument
        {
            Activities = [actG1, actG2]
        };

        var parallelResult = _validator.Validate(docParallel);
        Assert.True(parallelResult.IsValid);
        Assert.DoesNotContain(parallelResult.Violations, v => v.Kind == TimetableViolationKind.StudentGroupOverlap);

        var actWholeClass = MakeActivity("act-whole", "T3", 3, FrenchSubject, "TCSF-1", "R3", span);
        var docCollision = new TimetableDocument
        {
            Activities = [actG1, actWholeClass]
        };

        var collisionResult = _validator.Validate(docCollision);
        Assert.False(collisionResult.IsValid);
        var v = Assert.Single(collisionResult.Violations);
        Assert.Equal(TimetableViolationKind.StudentGroupOverlap, v.Kind);
        Assert.Equal(ViolationSeverity.Blocking, v.Severity);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void DailyWorkloadAccountsForMultiClassAndSubgroupCombinations()
    {
        var doc = new TimetableDocument();
        var activities = new List<TimetableActivity>();

        for (int i = 1; i <= 4; i++)
        {
            var span = TimetableSpan.Create("الاثنين", DayPeriod.Morning, $"H{i}", 1);
            activities.Add(MakeActivity($"act-m{i}", $"T{i}", i, MathSubject, "TCSF-1", $"R{i}", span));
        }

        for (int i = 1; i <= 4; i++)
        {
            var span = TimetableSpan.Create("الاثنين", DayPeriod.Afternoon, $"H{i}", 1);
            activities.Add(MakeActivity($"act-a{i}", $"TA{i}", 10 + i, PhysicsSubject, "TCSF-1:G1", $"RA{i}", span));
        }

        doc.Activities = activities;

        var result = _validator.Validate(doc);
        Assert.False(result.IsValid);
        var workloadViolation = Assert.Single(result.Violations, v => v.Kind == TimetableViolationKind.MaxDailyWorkloadExceeded);
        Assert.Equal(8, workloadViolation.OccupiedCount);
        Assert.Equal("TCSF-1", workloadViolation.ClassName);
        Assert.Equal("G1", workloadViolation.Subgroup);
    }

    [Fact]
    [Trait("Category", "Domain")]
    public void InternalGapsAndDuplicateSubjectsDetectedAccuratelyAcrossTracks()
    {
        var doc = new TimetableDocument();

        // Monday has whole-class lessons at H1 and H3; Tuesday has subgroup G1 so document-wide track is TCSF-1:G1
        var spanMon1 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1);
        var spanMon3 = TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H3", 1);
        var spanTue1 = TimetableSpan.Create("الثلاثاء", DayPeriod.Morning, "H1", 1);
        var act1 = MakeActivity("act-1", "T1", 1, MathSubject, "TCSF-1", "R1", spanMon1);
        var act2 = MakeActivity("act-2", "T1", 1, MathSubject, "TCSF-1", "R1", spanMon3);
        var act3 = MakeActivity("act-3", "T2", 2, PhysicsSubject, "TCSF-1:G1", "R2", spanTue1);

        doc.Activities = [act1, act2, act3];

        var result = _validator.Validate(doc);

        var gaps = result.Violations.Where(v => v.Kind == TimetableViolationKind.InternalGap).ToList();
        Assert.Equal(2, gaps.Count);
        Assert.Contains(gaps, g => g.TeacherKey == "T1" && g.SlotKey == "H2");
        Assert.Contains(gaps, g => g.ClassName == "TCSF-1" && g.Subgroup == "G1" && g.SlotKey == "H2");

        var dup = Assert.Single(result.Violations, v => v.Kind == TimetableViolationKind.DuplicateSubject);
        Assert.Equal("TCSF-1", dup.ClassName);
        Assert.Equal("G1", dup.Subgroup);
    }
}
