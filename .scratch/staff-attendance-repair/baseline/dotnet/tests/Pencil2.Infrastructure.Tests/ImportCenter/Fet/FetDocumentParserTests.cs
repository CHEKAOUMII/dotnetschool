using System.Xml.Linq;
using Pencil2.Infrastructure.ImportCenter.Readers;
using Pencil2.Infrastructure.ImportCenter.Readers.Fet;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter.Fet;

public sealed class FetDocumentParserTests
{
    private static readonly string[] ExpectedSubgroups = ["TCSF-1:G1", "TCSF-1:G2"];
    private static readonly string[] ExpectedSplitParts = ["TCSF-1:A", "TCSF-1:B", "TCSF-1:C"];
    private static readonly string[] ExpectedActivityStudents = ["TCSF-1:G1", "TCSF-1:G2"];

    [Fact]
    public async Task FetFileReadsItsListsAndExpandsActiveActivities()
    {
        FetProject project = await ParseFixtureAsync("fet-mini.fet");

        Assert.Equal("7.10.1", project.Version);
        Assert.Equal("Mornings_Afternoons", project.Mode);
        Assert.Equal(12, project.Days.Count);
        Assert.Equal(4, project.Hours.Count);
        Assert.Contains("أستاذ ألف", project.Teachers);
        Assert.Contains("0014", project.Subjects);

        FetYear year = Assert.Single(project.Years, yearRecord => yearRecord.Name == "TCSF");
        FetGroup group = Assert.Single(year.Groups, groupRecord => groupRecord.Name == "TCSF-1");
        Assert.Equal(ExpectedSubgroups, group.Subgroups);

        Assert.DoesNotContain(project.Activities, activityRecord => activityRecord.Id == "104");
        FetActivity splitActivity = Assert.Single(project.Activities, activityRecord => activityRecord.Id == "102");
        Assert.Equal("700", splitActivity.ActivityGroupId);
        FetActivity[] splitParts = project.Activities
            .Where(activityRecord => activityRecord.ActivityGroupId == "700")
            .ToArray();
        Assert.Equal(3, splitParts.Length);
        Assert.Equal(
            ExpectedSplitParts,
            splitParts.SelectMany(activityRecord => activityRecord.Students).Order(StringComparer.Ordinal));
        FetActivity multiStudentActivity = Assert.Single(
            project.Activities,
            activityRecord => activityRecord.Id == "101");
        Assert.Equal(ExpectedActivityStudents, multiStudentActivity.Students);
        Assert.Equal(6, project.Placements.Count);
        Assert.Equal(9, project.Slots.Count);

        Assert.Equal(
            4,
            project.Slots.Count(slot =>
                slot.ActivityId == "101" &&
                (slot.Teacher == "أستاذ ألف" || slot.Teacher == "أستاذ باء")));
        Assert.Contains(project.Slots, slot =>
            slot.ActivityId == "105" && slot.Teacher == "أستاذ جيم" && slot.Room is null);
        Assert.Contains(project.Slots, slot =>
            slot.ActivityId == "101" &&
            slot.Teacher == "أستاذ ألف" &&
            slot.Day == DayOfWeek.Monday &&
            slot.Period == FetDayPeriod.Morning &&
            slot.SlotKey == "H1");
        Assert.Contains(project.Slots, slot =>
            slot.ActivityId == "101" &&
            slot.Room == "قاعة 1" &&
            slot.Students.SequenceEqual(ExpectedActivityStudents));
        Assert.Contains(project.Slots, slot =>
            slot.ActivityId == "101" &&
            slot.Teacher == "أستاذ ألف" &&
            slot.SlotKey == "H2");
    }

    [Fact]
    public async Task TeachersTimetableProducesTheSameExpandedSlotsAsTheFetProject()
    {
        FetProject project = await ParseFixtureAsync("fet-mini.fet");
        FetProject timetable = await ParseFixtureAsync("fet-mini_teachers.xml");

        Assert.Equal("teachers_xml", timetable.Format);
        Assert.Equal(
            CanonicalSlots(project),
            CanonicalSlots(timetable));
    }

    [Fact]
    public async Task TeachersTimetableReadsFieldsFromTheHourElement()
    {
        FetProject timetable = await ParseFixtureAsync("fet-mini_teachers.xml");

        FetTimetableSlot slot = Assert.Single(timetable.Slots, candidate =>
            candidate.Teacher == "أستاذ ألف" &&
            candidate.ActivityId == "101" &&
            candidate.SlotKey == "H1");
        Assert.Equal("0014", slot.Subject);
        Assert.Equal("عملي", slot.Tag);
        Assert.Equal(ExpectedActivityStudents, slot.Students);
        Assert.Equal("قاعة 1", slot.Room);
    }

    [Fact]
    public void StructuredSubgroupElementsAreReadByTheirNameChild()
    {
        const string xml = """
            <fet version="7.10.1">
              <Mode>Mornings_Afternoons</Mode>
              <Days_List><Day><Name>lundi_m</Name></Day></Days_List>
              <Hours_List><Hour><Name>one</Name></Hour></Hours_List>
              <Teachers_List><Teacher><Name>T1</Name></Teacher></Teachers_List>
              <Subjects_List><Subject><Name>Math</Name></Subject></Subjects_List>
              <Students_List>
                <Year><Name>TCSF</Name>
                  <Group><Name>TCSF-1</Name>
                    <Subgroup><Name>TCSF-1:G1</Name><Long_Name></Long_Name><Code></Code><Number_of_Students>0</Number_of_Students><Comments></Comments></Subgroup>
                  </Group>
                </Year>
              </Students_List>
              <Activities_List>
                <Activity><Id>1</Id><Teacher>T1</Teacher><Subject>Math</Subject><Students>TCSF-1</Students><Duration>1</Duration><Active>true</Active></Activity>
              </Activities_List>
              <Time_Constraints_List />
              <Space_Constraints_List />
            </fet>
            """;

        FetProject project = FetDocumentParser.Parse(XDocument.Parse(xml));

        FetGroup group = Assert.Single(Assert.Single(project.Years).Groups);
        Assert.Equal(["TCSF-1:G1"], group.Subgroups);
    }

    [Fact]
    public async Task CompanionActivitiesMergeIntoAnUnsolvedNamespacedMassarProject()
    {
        FetProject project = await ParseFixtureAsync("massar-mini.fet", "massar-mini_activities.xml");

        Assert.Equal("5.27.3-morocco", project.Version);
        Assert.Equal("Mornings_Afternoons", project.Mode);
        KeyValuePair<string, FetPlacement> placement = Assert.Single(project.Placements);
        Assert.Equal("201", placement.Key);
        Assert.Equal("Room A", placement.Value.Room);
        FetTimetableSlot slot = Assert.Single(project.Slots);
        Assert.Equal("CIN001", slot.Teacher);
        Assert.Equal(DayOfWeek.Monday, slot.Day);
        Assert.Equal(FetDayPeriod.Morning, slot.Period);
        Assert.Equal("H3", slot.SlotKey);
        Assert.Equal("2A31101110", Assert.Single(slot.Students));
        Assert.Equal("three", project.Hours[2]);
    }

    [Fact]
    public async Task CompanionPlacementsOverrideConstraintPlacements()
    {
        const string companion = """
            <Activities_Timetable>
              <Activity><Id>101</Id><Day>lundi_s</Day><Hour>H2</Hour><Room></Room></Activity>
            </Activities_Timetable>
            """;

        XDocument projectDocument = await SafeXml.LoadAsync(FixturePath("fet-mini.fet"));

        FetProject project = FetDocumentParser.Parse(projectDocument, XDocument.Parse(companion));
        FetTimetableSlot slot = Assert.Single(project.Slots, timetableSlot =>
            timetableSlot.ActivityId == "101" &&
            timetableSlot.Teacher == "أستاذ ألف" &&
            timetableSlot.SlotKey == "H2");

        Assert.Equal(FetDayPeriod.Afternoon, slot.Period);
        Assert.Equal(DayOfWeek.Monday, slot.Day);
        Assert.DoesNotContain(project.Slots, timetableSlot =>
            timetableSlot.ActivityId == "101" &&
            timetableSlot.Teacher == "أستاذ ألف" &&
            timetableSlot.SlotKey == "H1");
    }

    [Fact]
    public async Task UnknownActivityInCompanionIsRejectedAsMismatch()
    {
        XDocument projectDocument = await SafeXml.LoadAsync(FixturePath("massar-mini.fet"));
        XDocument companionDocument = await SafeXml.LoadAsync(FixturePath("massar-mini-bad_activities.xml"));

        FetDocumentParseException error = Assert.Throws<FetDocumentParseException>(
            () => FetDocumentParser.Parse(projectDocument, companionDocument));

        Assert.Equal("FET_COMPANION_MISMATCH", error.Code);
    }

    [Fact]
    public async Task UnsolvedMassarProjectRemainsUnplacedUntilACompanionIsProvided()
    {
        FetProject project = await ParseFixtureAsync("massar-mini.fet");

        Assert.Empty(project.Placements);
        Assert.Empty(project.Slots);
        Assert.Single(project.Activities);
    }

    [Fact]
    public void DayMapRecognizesFrenchEnglishAndArabicNamesWithHamzaVariants()
    {
        string[] names =
        [
            "LUNDI_m",
            "Tuesday_s",
            "الأربعاء_m",
            "الاربعاء_s",
            "الإثنين_m",
            "الاثنين_s",
            "الأحد_m",
            "الاحد_s",
        ];

        IReadOnlyList<FetDay> days = FetDayMap.MapDays(
            "Mornings_Afternoons", names, [], hoursPerDay: 4);

        Assert.Equal(DayOfWeek.Monday, days[0].RealDay);
        Assert.Equal(FetDayPeriod.Morning, days[0].Period);
        Assert.Equal(DayOfWeek.Tuesday, days[1].RealDay);
        Assert.Equal(FetDayPeriod.Afternoon, days[1].Period);
        Assert.Equal(DayOfWeek.Wednesday, days[2].RealDay);
        Assert.Equal(DayOfWeek.Wednesday, days[3].RealDay);
        Assert.Equal(DayOfWeek.Monday, days[4].RealDay);
        Assert.Equal(DayOfWeek.Sunday, days[6].RealDay);
        Assert.Equal(DayOfWeek.Sunday, days[7].RealDay);
    }

    [Fact]
    public void DayMapUsesRealDayOrderAndAlternatingPeriodsWhenSuffixesAreAbsent()
    {
        IReadOnlyList<FetDay> days = FetDayMap.MapDays(
            "Mornings_Afternoons",
            ["Day 1", "Day 2", "Day 3", "Day 4"],
            ["الثلاثاء", "الخميس"],
            hoursPerDay: 4);

        Assert.Equal(DayOfWeek.Tuesday, days[0].RealDay);
        Assert.Equal(FetDayPeriod.Morning, days[0].Period);
        Assert.Equal(DayOfWeek.Tuesday, days[1].RealDay);
        Assert.Equal(FetDayPeriod.Afternoon, days[1].Period);
        Assert.Equal(DayOfWeek.Thursday, days[2].RealDay);
        Assert.Equal(DayOfWeek.Thursday, days[3].RealDay);
    }

    [Fact]
    public async Task FullDayModeUsesAbsoluteHourKeysAndSplitsTheDayIntoPeriods()
    {
        FetProject project = await ParseFixtureAsync("fet-full-day-mini.fet");

        Assert.Equal(8, project.Hours.Count);
        Assert.Contains(project.Slots, slot =>
            slot.ActivityId == "301" &&
            slot.Period == FetDayPeriod.Afternoon &&
            slot.SlotKey == "H5");
        Assert.Contains(project.Slots, slot =>
            slot.ActivityId == "302" &&
            slot.Period == FetDayPeriod.Afternoon &&
            slot.SlotKey == "H8");
    }

    [Fact]
    public void DurationCannotCrossTheHalfDayBoundary()
    {
        FetDocumentParseException error = Assert.Throws<FetDocumentParseException>(
            () => FetDocumentParser.Parse(XDocument.Parse(FullDayXml(startHour: "H4", duration: 2))));

        Assert.Equal("FET_HOUR_OUT_OF_RANGE", error.Code);
    }

    [Fact]
    public void UnknownDaysAndUnsupportedHourLayoutsHaveSpecificErrors()
    {
        FetDocumentParseException unknownDay = Assert.Throws<FetDocumentParseException>(
            () => FetDayMap.MapDays("Mornings_Afternoons", ["Funday_m"], [], hoursPerDay: 4));
        Assert.Equal("FET_DAY_UNKNOWN", unknownDay.Code);

        FetDocumentParseException unsupported = Assert.Throws<FetDocumentParseException>(
            () => FetDayMap.MapDays("Standard", ["Monday"], ["Monday"], hoursPerDay: 6));
        Assert.Equal("FET_UNSUPPORTED_MODE", unsupported.Code);
    }

    private static async Task<FetProject> ParseFixtureAsync(string fileName, string? companionName = null)
    {
        XDocument project = await SafeXml.LoadAsync(FixturePath(fileName));
        XDocument? companion = companionName is null
            ? null
            : await SafeXml.LoadAsync(FixturePath(companionName));
        return FetDocumentParser.Parse(project, companion);
    }

    private static string FixturePath(string fileName) =>
        Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..",
            "..",
            "..",
            "ImportCenter",
            "Fixtures",
            fileName));

    private static string[] CanonicalSlots(FetProject project) =>
        project.Slots
            .Select(slot => string.Join(
                "|",
                slot.Teacher,
                slot.ActivityId,
                slot.Day,
                slot.Period,
                slot.SlotKey,
                slot.Subject,
                slot.Tag,
                string.Join("+", slot.Students),
                slot.Room))
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string FullDayXml(string startHour, int duration) =>
        $$"""
        <fet version="test">
          <Mode>Standard</Mode>
          <Days_List><Day><Name>Monday</Name></Day></Days_List>
          <Hours_List>
            <Hour><Name>H1</Name></Hour><Hour><Name>H2</Name></Hour>
            <Hour><Name>H3</Name></Hour><Hour><Name>H4</Name></Hour>
            <Hour><Name>H5</Name></Hour><Hour><Name>H6</Name></Hour>
            <Hour><Name>H7</Name></Hour><Hour><Name>H8</Name></Hour>
          </Hours_List>
          <Teachers_List><Teacher><Name>Teacher</Name></Teacher></Teachers_List>
          <Subjects_List><Subject><Name>Math</Name></Subject></Subjects_List>
          <Students_List />
          <Activities_List>
            <Activity><Id>1</Id><Teacher>Teacher</Teacher><Subject>Math</Subject>
              <Students>Class-1</Students><Duration>{{duration}}</Duration></Activity>
          </Activities_List>
          <Time_Constraints_List>
            <ConstraintActivityPreferredStartingTime>
              <Weight_Percentage>100</Weight_Percentage><Activity_Id>1</Activity_Id>
              <Preferred_Day>Monday</Preferred_Day><Preferred_Hour>{{startHour}}</Preferred_Hour>
            </ConstraintActivityPreferredStartingTime>
          </Time_Constraints_List>
        </fet>
        """;
}
