using Pencil2.App.Common.Session;
using Pencil2.App.Timetable;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class JsonTimetableQueryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClassLookupNeverFallsBackToTheSameClassLabelInAnotherCycle(bool hasActiveTimetable)
    {
        var context = new ContextProvider();
        var rows = new List<TimetableDataRow> { Row(CycleCodes.Collegial) };
        if (hasActiveTimetable)
        {
            rows.Add(Row(CycleCodes.Qualifiant));
        }
        var reader = new JsonTimetableQuery(new ReadStore(rows), context, context);

        var classes = await reader.GetLessonsAsync(TimetableViewKind.Class, "C1");
        Assert.Equal(hasActiveTimetable ? 1 : 0, classes.Count);
        var sharedTeacher = await reader.GetLessonsAsync(TimetableViewKind.Teacher, "T1");
        Assert.Equal(rows.Count, sharedTeacher.Count);
    }

    [Fact]
    public async Task ClassQueryWhenSectionIsMappedEmitsCanonicalSectionAndPreservesSourceEvidence()
    {
        var context = new ContextProvider();
        var teacher = new TeacherIdentity("tafwij:ALAMI", 12, "Mohamed Alami", "Mohamed Alami", "ALAMI", "ALAMI", "matched");
        var activity = new TimetableActivity(
            id: "act-1",
            teacherKey: "tafwij:ALAMI",
            subject: new SubjectIdentity("MATH", "Math"),
            studentsLabel: "FET_1BAC_SC:G1",
            room: RoomIdentity.Create("Salle 1"),
            span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 2),
            teacher: teacher,
            studentGroups: [new StudentGroupReference("1BAC-1", "G1", "FET_1BAC_SC:G1")]);

        var doc = new TimetableDocument
        {
            Activities = [activity],
            TeacherMetaByKey = new Dictionary<string, TimetableTeacherMeta>
            {
                ["tafwij:ALAMI"] = new() { Key = "tafwij:ALAMI", TeacherId = 12, DisplayName = "Mohamed Alami", TeacherName = "Mohamed Alami" }
            }
        };

        var row = new TimetableDataRow
        {
            SchoolYear = "2026/2027",
            CycleCode = CycleCodes.Qualifiant,
            DataJson = TimetableDocumentCodec.Encode(doc)
        };
        var reader = new JsonTimetableQuery(new ReadStore([row]), context, context);

        // 1. Query by canonical section name
        IReadOnlyList<LessonCell> lessons = await reader.GetLessonsAsync(TimetableViewKind.Class, "1BAC-1");

        Assert.Equal(2, lessons.Count);
        LessonCell cell1 = lessons[0];
        Assert.Equal("1BAC-1:G1", cell1.Section);
        Assert.Equal("1BAC-1", cell1.CanonicalClassName);
        Assert.Equal("G1", cell1.Subgroup);
        Assert.Equal("FET_1BAC_SC:G1", cell1.OriginalSourceSection);
        Assert.Equal("Mohamed Alami", cell1.TeacherKey);
        Assert.Equal("Salle 1", cell1.Room);
        Assert.Equal("H1", cell1.SlotKey);
        Assert.Equal(1, cell1.SlotOrder);

        LessonCell cell2 = lessons[1];
        Assert.Equal("H2", cell2.SlotKey);
        Assert.Equal(2, cell2.SlotOrder);

        // 2. Query by source section spelling also resolves to canonical section while preserving source evidence
        IReadOnlyList<LessonCell> fromSource = await reader.GetLessonsAsync(TimetableViewKind.Class, "FET_1BAC_SC:G1");
        Assert.Equal(2, fromSource.Count);
        Assert.Equal("1BAC-1:G1", fromSource[0].Section);
        Assert.Equal("1BAC-1", fromSource[0].CanonicalClassName);
        Assert.Equal("FET_1BAC_SC:G1", fromSource[0].OriginalSourceSection);
    }

    [Fact]
    public async Task ClassQueryWithSimultaneousSubgroupsPreservesG1AndG2DistinctWithoutFlattening()
    {
        var context = new ContextProvider();
        var teacher1 = new TeacherIdentity("tafwij:T1", 1, "Teacher One", "Teacher One");
        var teacher2 = new TeacherIdentity("tafwij:T2", 2, "Teacher Two", "Teacher Two");

        // Two simultaneous activities in Monday H1 for the same class (G1 in Physics lab, G2 in Computer lab)
        var actG1 = new TimetableActivity(
            id: "act-g1",
            teacherKey: "tafwij:T1",
            subject: new SubjectIdentity("PC", "Physics"),
            studentsLabel: "FET_1BAC:G1",
            room: RoomIdentity.Create("Lab 1"),
            span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
            teacher: teacher1,
            studentGroups: [new StudentGroupReference("1BAC-1", "G1", "FET_1BAC:G1")]);

        var actG2 = new TimetableActivity(
            id: "act-g2",
            teacherKey: "tafwij:T2",
            subject: new SubjectIdentity("INFO", "Informatics"),
            studentsLabel: "FET_1BAC:G2",
            room: RoomIdentity.Create("Lab 2"),
            span: TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
            teacher: teacher2,
            studentGroups: [new StudentGroupReference("1BAC-1", "G2", "FET_1BAC:G2")]);

        var doc = new TimetableDocument { Activities = [actG1, actG2] };
        var row = new TimetableDataRow
        {
            SchoolYear = "2026/2027",
            CycleCode = CycleCodes.Qualifiant,
            DataJson = TimetableDocumentCodec.Encode(doc)
        };
        var reader = new JsonTimetableQuery(new ReadStore([row]), context, context);

        IReadOnlyList<LessonCell> lessons = await reader.GetLessonsAsync(TimetableViewKind.Class, "1BAC-1");

        Assert.Equal(2, lessons.Count);
        LessonCell cellG1 = Assert.Single(lessons, l => l.Subgroup == "G1");
        LessonCell cellG2 = Assert.Single(lessons, l => l.Subgroup == "G2");

        Assert.Equal("1BAC-1:G1", cellG1.Section);
        Assert.Equal("1BAC-1", cellG1.CanonicalClassName);
        Assert.Equal("Physics", cellG1.Subject);
        Assert.Equal("Lab 1", cellG1.Room);

        Assert.Equal("1BAC-1:G2", cellG2.Section);
        Assert.Equal("1BAC-1", cellG2.CanonicalClassName);
        Assert.Equal("Informatics", cellG2.Subject);
        Assert.Equal("Lab 2", cellG2.Room);

        // TimetableSlots.MergeConsecutive keeps them separate because they have different sections
        var merged = TimetableSlots.MergeConsecutive(lessons);
        Assert.Equal(2, merged.Count);
    }

    [Fact]
    public async Task ClassQueryWithJointClassActivityIncludesOnlyQueriedClassAndPreservesJointSections()
    {
        var context = new ContextProvider();
        var teacher = new TeacherIdentity("tafwij:T1", 1, "Teacher One", "Teacher One");

        // Joint activity between 1BAC-1 and 1BAC-2
        var jointAct = new TimetableActivity(
            id: "joint-act",
            teacherKey: "tafwij:T1",
            subject: new SubjectIdentity("PHILO", "Philosophy"),
            studentsLabel: "FET_1BAC1 + FET_1BAC2",
            room: RoomIdentity.Create("Amphi"),
            span: TimetableSpan.Create(TimetableDays.Tuesday, DayPeriod.Morning, "H1", 2),
            teacher: teacher,
            studentGroups:
            [
                new StudentGroupReference("1BAC-1", null, "FET_1BAC1"),
                new StudentGroupReference("1BAC-2", null, "FET_1BAC2")
            ],
            sourceMetadata: ActivitySourceMetadata.FromFet("joint-source-99", "JointTag"));

        // Unrelated activity for 1BAC-2 only
        var unrelatedAct = new TimetableActivity(
            id: "unrelated-act",
            teacherKey: "tafwij:T2",
            subject: new SubjectIdentity("HIST", "History"),
            studentsLabel: "FET_1BAC2",
            room: RoomIdentity.Create("Salle 3"),
            span: TimetableSpan.Create(TimetableDays.Tuesday, DayPeriod.Morning, "H3", 1),
            studentGroups: [new StudentGroupReference("1BAC-2", null, "FET_1BAC2")]);

        var doc = new TimetableDocument { Activities = [jointAct, unrelatedAct] };
        var row = new TimetableDataRow
        {
            SchoolYear = "2026/2027",
            CycleCode = CycleCodes.Qualifiant,
            DataJson = TimetableDocumentCodec.Encode(doc)
        };
        var reader = new JsonTimetableQuery(new ReadStore([row]), context, context);

        // Query for 1BAC-1 must NOT include 1BAC-2's unrelated lesson and must only emit 1BAC-1 cells for the joint lesson
        IReadOnlyList<LessonCell> lessons = await reader.GetLessonsAsync(TimetableViewKind.Class, "1BAC-1");

        Assert.Equal(2, lessons.Count);
        Assert.All(lessons, l =>
        {
            Assert.Equal("1BAC-1", l.Section);
            Assert.Equal("1BAC-1", l.CanonicalClassName);
            Assert.Null(l.Subgroup);
            Assert.NotNull(l.JointSections);
            Assert.Equal(2, l.JointSections!.Count);
            Assert.Contains("1BAC-1", l.JointSections);
            Assert.Contains("1BAC-2", l.JointSections);
        });
    }

    [Fact]
    public async Task TeacherQueryResolvesCanonicalTeacherAliasesAndEmitsAllSimultaneousActivities()
    {
        var context = new ContextProvider();
        var teacher = new TeacherIdentity("tafwij:BENNANI_F", 5, "Fatima Bennani", "Fatima Bennani", "BENNANI_F", "BENNANI", "matched");

        var act1 = new TimetableActivity(
            id: "act-1",
            teacherKey: "tafwij:BENNANI_F",
            subject: new SubjectIdentity("FR", "Francais"),
            studentsLabel: "FET_2BAC:G1",
            room: RoomIdentity.Create("S1"),
            span: TimetableSpan.Create(TimetableDays.Wednesday, DayPeriod.Morning, "H1", 1),
            teacher: teacher,
            studentGroups: [new StudentGroupReference("2BAC-1", "G1", "FET_2BAC:G1")]);

        var doc = new TimetableDocument
        {
            Activities = [act1],
            TeacherMetaByKey = new Dictionary<string, TimetableTeacherMeta>
            {
                ["tafwij:BENNANI_F"] = new()
                {
                    Key = "tafwij:BENNANI_F",
                    TeacherId = 5,
                    DisplayName = "Fatima Bennani",
                    TeacherName = "Fatima Bennani",
                    SourceName = "BENNANI_F"
                }
            }
        };

        var row = new TimetableDataRow
        {
            SchoolYear = "2026/2027",
            CycleCode = CycleCodes.Qualifiant,
            DataJson = TimetableDocumentCodec.Encode(doc)
        };
        var reader = new JsonTimetableQuery(new ReadStore([row]), context, context);

        // 1. Query by DisplayName
        IReadOnlyList<LessonCell> byDisplayName = await reader.GetLessonsAsync(TimetableViewKind.Teacher, "Fatima Bennani");
        Assert.Single(byDisplayName);
        Assert.Equal("2BAC-1:G1", byDisplayName[0].Section);
        Assert.Equal("Fatima Bennani", byDisplayName[0].TeacherKey);

        // 2. Query by TeacherId
        IReadOnlyList<LessonCell> byId = await reader.GetLessonsAsync(TimetableViewKind.Teacher, "5");
        Assert.Single(byId);
        Assert.Equal("2BAC-1:G1", byId[0].Section);

        // 3. Query by SourceName
        IReadOnlyList<LessonCell> bySource = await reader.GetLessonsAsync(TimetableViewKind.Teacher, "BENNANI_F");
        Assert.Single(bySource);
        Assert.Equal("2BAC-1:G1", bySource[0].Section);
    }

    [Fact]
    public async Task SharedTeacherNameDoesNotMergeDifferentCanonicalPeople()
    {
        var context = new ContextProvider();
        var document = new TimetableDocument
        {
            Activities =
            [
                new TimetableActivity("first", "tafwij:T1", new SubjectIdentity("MATH", "Math"), "C1",
                    RoomIdentity.Create("R1"), TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                    teacher: new TeacherIdentity("tafwij:T1", 101, "Shared name", "Source one")),
                new TimetableActivity("second", "tafwij:T2", new SubjectIdentity("PC", "Physics"), "C2",
                    RoomIdentity.Create("R2"), TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                    teacher: new TeacherIdentity("tafwij:T2", 102, "Shared name", "Source two")),
            ],
        };
        var row = new TimetableDataRow
        {
            SchoolYear = "2026/2027", CycleCode = CycleCodes.Qualifiant,
            DataJson = TimetableDocumentCodec.Encode(document),
        };
        var reader = new JsonTimetableQuery(new ReadStore([row]), context, context);

        Assert.Empty(await reader.GetLessonsAsync(TimetableViewKind.Teacher, "Shared name"));
        Assert.Equal("Math", Assert.Single(await reader.GetLessonsAsync(TimetableViewKind.Teacher, "101")).Subject);
        Assert.Equal("Physics", Assert.Single(await reader.GetLessonsAsync(TimetableViewKind.Teacher, "tafwij:T2")).Subject);
    }

    private static TimetableDataRow Row(string cycle) => new()
    {
        SchoolYear = "2026/2027", CycleCode = cycle,
        DataJson = TimetableDocumentCodec.Encode(new TimetableDocument
        {
            Activities = [new TimetableActivity("lesson", "T1", new SubjectIdentity("MATH", "Math"), "C1",
                RoomIdentity.Create("R1"), TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1))],
        }),
    };

    private sealed class ReadStore(IReadOnlyList<TimetableDataRow> rows) : ITimetableDataStore
    {
        public Task<TimetableDataRow?> GetAsync(string schoolYear, string cycleCode, CancellationToken ct) => Task.FromResult(rows.FirstOrDefault(r => r.SchoolYear == schoolYear && r.CycleCode == cycleCode));
        public Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(string schoolYear, CancellationToken ct) => Task.FromResult<IReadOnlyList<TimetableDataRow>>(rows.Where(r => r.SchoolYear == schoolYear).ToArray());
        public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class ContextProvider : ISchoolYearProvider, ICycleProvider
    {
        public event Action<string>? ActiveYearChanged { add { } remove { } }
        Task<string?> ISchoolYearProvider.GetActiveAsync(CancellationToken ct) => Task.FromResult<string?>("2026/2027");
        Task<string?> ICycleProvider.GetActiveAsync(CancellationToken ct) => Task.FromResult<string?>(CycleCodes.Qualifiant);
        Task<IReadOnlyList<string>> ISchoolYearProvider.ListAsync(CancellationToken ct) => throw new NotSupportedException();
        Task<IReadOnlyList<(string, string, bool, string)>> ICycleProvider.ListAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task SetActiveAsync(string value, CancellationToken ct) => throw new NotSupportedException();
    }
}
