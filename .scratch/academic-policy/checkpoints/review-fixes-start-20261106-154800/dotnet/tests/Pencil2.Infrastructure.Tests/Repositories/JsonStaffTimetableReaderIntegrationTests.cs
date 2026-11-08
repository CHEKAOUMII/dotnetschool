using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
using TeacherIdentity = Pencil2.Application.Timetable.TeacherIdentity;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Repositories;

public sealed class JsonStaffTimetableReaderIntegrationTests : IAsyncLifetime, IDisposable
{
    private const string Year = "2025/2026";
    private const string Cycle = "QUALIFIANT";

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private TestContextFactory _factory = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(_connection)
            .Options;

        await using var db = new Pencil2DbContext(options);
        await db.Database.EnsureCreatedAsync();

        _factory = new TestContextFactory(_connection);
    }

    public async Task DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    public void Dispose()
    {
        _connection.Dispose();
    }

    private sealed class TestContextFactory(SqliteConnection connection) : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(connection)
                .Options;
            return new Pencil2DbContext(options);
        }
    }

    private static string SampleV3Json() => """
    {
      "version": 3,
      "teachers": [
        {
          "key": "tafwij:ALAMI",
          "name": "tafwij:ALAMI",
          "displayName": "محمد العلمي",
          "sourceName": "ALAMI",
          "sourceDisplayName": "محمد العلمي",
          "teacherId": 12,
          "teacherName": "محمد العلمي",
          "matchStatus": "cin",
          "candidateTeacherIds": [12]
        }
      ],
      "teacherMetaByKey": {
        "tafwij:ALAMI": {
          "key": "tafwij:ALAMI",
          "name": "tafwij:ALAMI",
          "displayName": "محمد العلمي",
          "sourceName": "ALAMI",
          "sourceDisplayName": "محمد العلمي",
          "teacherId": 12,
          "teacherName": "محمد العلمي",
          "matchStatus": "cin",
          "candidateTeacherIds": [12]
        }
      },
      "timetables": {
        "tafwij:ALAMI": {
          "الاثنين": {
            "morning": {
              "H1": { "subject": "الرياضيات", "students": "TCSF-1:G1", "room": "Salle 1", "subjectCode": "MATH" },
              "H2": { "subject": "الرياضيات", "students": "TCSF-1:G1", "room": "Salle 1", "subjectCode": "MATH" }
            },
            "afternoon": {
              "H1": { "subject": "الفيزياء & الكيمياء", "students": "TCSF-2", "room": "Lab <1>", "subjectCode": "PC" }
            }
          },
          "الثلاثاء": {
            "morning": {
              "H3": { "subject": "الرياضيات", "students": "1BAC-SM", "room": "Salle 2", "subjectCode": "MATH" }
            }
          }
        }
      }
    }
    """;

    [Fact]
    public async Task ReaderYieldsIdenticalLessonsFromSerializedV4OutputAsOriginalV3()
    {
        string v3Json = SampleV3Json();

        // 1. Seed v3 row
        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            db.TimetableData.Add(new TimetableDataRow
            {
                SchoolYear = Year,
                CycleCode = Cycle,
                DataJson = v3Json,
                UpdatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var reader = new JsonStaffTimetableReader(_factory);

        // 2. Read lessons from v3
        IReadOnlyList<StaffLesson> lessonsV3 = await reader.GetTeacherLessonsAsync(
            12, "محمد العلمي", Year, Cycle);

        Assert.Equal(4, lessonsV3.Count);

        // 3. Decode v3 to typed TimetableDocument and encode to v4
        TimetableDocument doc = TimetableDocumentCodec.Decode(v3Json);
        string v4Json = TimetableDocumentCodec.Encode(doc);

        // 4. Update row with v4 JSON
        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            TimetableDataRow row = await db.TimetableData.SingleAsync(t => t.SchoolYear == Year && t.CycleCode == Cycle);
            row.DataJson = v4Json;
            await db.SaveChangesAsync();
        }

        // 5. Read lessons from v4
        IReadOnlyList<StaffLesson> lessonsV4 = await reader.GetTeacherLessonsAsync(
            12, "محمد العلمي", Year, Cycle);

        // 6. Assert identical results
        Assert.Equal(lessonsV3.Count, lessonsV4.Count);

        for (int i = 0; i < lessonsV3.Count; i++)
        {
            StaffLesson l3 = lessonsV3[i];
            StaffLesson l4 = lessonsV4[i];

            Assert.Equal(l3.Day, l4.Day);
            Assert.Equal(l3.Period, l4.Period);
            Assert.Equal(l3.SlotKey, l4.SlotKey);
            Assert.Equal(l3.SlotOrder, l4.SlotOrder);
            Assert.Equal(l3.Section, l4.Section);
            Assert.Equal(l3.Subject, l4.Subject);
            Assert.Equal(l3.TeacherKey, l4.TeacherKey);
            Assert.Equal(l3.CycleCode, l4.CycleCode);
        }
    }

    [Fact]
    public async Task ReaderResolvesTeacherByNameEvenIfTeacherIdIsNull()
    {
        string jsonWithNullId = """
        {
          "version": 3,
          "teachers": [
            {
              "key": "tafwij:BENNANI",
              "displayName": "فاطمة بناني",
              "teacherId": null,
              "matchStatus": "name"
            }
          ],
          "teacherMetaByKey": {
            "tafwij:BENNANI": {
              "key": "tafwij:BENNANI",
              "displayName": "فاطمة بناني",
              "teacherId": null,
              "matchStatus": "name"
            }
          },
          "timetables": {
            "tafwij:BENNANI": {
              "الأربعاء": {
                "morning": {
                  "H1": { "subject": "اللغة الفرنسية", "students": "2BAC", "room": "S4" }
                }
              }
            }
          }
        }
        """;

        // Convert to v4
        string v4Json = TimetableDocumentCodec.Encode(TimetableDocumentCodec.Decode(jsonWithNullId));

        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            db.TimetableData.Add(new TimetableDataRow
            {
                SchoolYear = Year,
                CycleCode = Cycle,
                DataJson = v4Json,
                UpdatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var reader = new JsonStaffTimetableReader(_factory);
        IReadOnlyList<StaffLesson> lessons = await reader.GetTeacherLessonsAsync(
            null, "فاطمة بناني", Year, Cycle);

        StaffLesson lesson = Assert.Single(lessons);
        Assert.Equal(DayOfWeek.Wednesday, lesson.Day);
        Assert.Equal("H1", lesson.SlotKey);
        Assert.Equal("اللغة الفرنسية", lesson.Subject);
        Assert.Equal("2BAC", lesson.Section);
        Assert.Equal("tafwij:BENNANI", lesson.TeacherKey);
    }

    [Fact]
    public async Task ReaderReadsTypedOnlyDocumentWithoutTimetablesObject()
    {
        var teacher = new TeacherIdentity("teacher:15", 15, "أحمد السالمي", "أحمد السالمي", matchStatus: "cin");
        var activity = new TimetableActivity(
            "act-1",
            "teacher:15",
            new SubjectIdentity("MATH", "رياضيات"),
            "raw-source-tcs1",
            RoomIdentity.Create("قاعة 1"),
            TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1),
            teacher,
            [new StudentGroupReference("TCSF-1", "G1", "raw-source-tcs1")]);

        var doc = new TimetableDocument
        {
            Teachers = [new TimetableTeacherMeta { Key = "teacher:15", TeacherId = 15, DisplayName = "أحمد السالمي", TeacherName = "أحمد السالمي" }],
            Activities = [activity],
        };

        string fullJson = TimetableDocumentCodec.Encode(doc);
        // Strip legacy timetables projection to ensure it is typed-only
        using var jsonDoc = System.Text.Json.JsonDocument.Parse(fullJson);
        var dict = jsonDoc.RootElement.EnumerateObject()
            .Where(p => !string.Equals(p.Name, "timetables", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(p => p.Name, p => p.Value.Clone());
        string typedOnlyJson = System.Text.Json.JsonSerializer.Serialize(dict);

        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            db.TimetableData.Add(new TimetableDataRow
            {
                SchoolYear = Year,
                CycleCode = Cycle,
                DataJson = typedOnlyJson,
                UpdatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var reader = new JsonStaffTimetableReader(_factory);

        bool hasData = await reader.HasTimetableDataAsync(Year, Cycle);
        Assert.True(hasData);

        IReadOnlyList<StaffLesson> lessons = await reader.GetTeacherLessonsAsync(
            15, "أحمد السالمي", Year, Cycle);

        StaffLesson lesson = Assert.Single(lessons);
        Assert.Equal(DayOfWeek.Monday, lesson.Day);
        Assert.Equal(DayPeriod.Morning, lesson.Period);
        Assert.Equal("H1", lesson.SlotKey);
        Assert.Equal(1, lesson.SlotOrder);
        Assert.Equal("TCSF-1:G1", lesson.Section);
        Assert.Equal("رياضيات", lesson.Subject);
        Assert.Equal("teacher:15", lesson.TeacherKey);
    }

    [Fact]
    public async Task ReaderThrowsOnCorruptTypedActivitiesWithoutSilentlyFallingBackToLegacy()
    {
        // Document has "activities" array with corrupt/invalid element schema
        string corruptTypedJson = """
        {
          "version": 4,
          "teachers": [
            { "key": "teacher:1", "teacherId": 1, "displayName": "أستاذ" }
          ],
          "activities": [
            "invalid-activity-object-string-not-json-object"
          ],
          "timetables": {
            "teacher:1": {
              "الاثنين": {
                "morning": {
                  "H1": { "subject": "MATH", "students": "TCSF-1" }
                }
              }
            }
          }
        }
        """;

        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            db.TimetableData.Add(new TimetableDataRow
            {
                SchoolYear = Year,
                CycleCode = Cycle,
                DataJson = corruptTypedJson,
                UpdatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var reader = new JsonStaffTimetableReader(_factory);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reader.GetTeacherLessonsAsync(1, "أستاذ", Year, Cycle));
    }

    [Fact]
    public async Task ReaderDisambiguatesDuplicateTeachersWithDistinctIdsAndRefusesMerge()
    {
        var teacherA = new TeacherIdentity("tafwij:DUPLICATE_A", 101, "محمد الإدريسي", "محمد الإدريسي", matchStatus: "name");
        var teacherB = new TeacherIdentity("tafwij:DUPLICATE_B", 102, "محمد الإدريسي", "محمد الإدريسي", matchStatus: "name");

        var actA = new TimetableActivity(
            "act-101",
            "tafwij:DUPLICATE_A",
            new SubjectIdentity("AR", "العربية"),
            "1BAC-1",
            RoomIdentity.Unassigned,
            TimetableSpan.Create("الثلاثاء", DayPeriod.Morning, "H1", 1),
            teacherA,
            [new StudentGroupReference("1BAC-1", null, "1BAC-1")]);

        var actB = new TimetableActivity(
            "act-102",
            "tafwij:DUPLICATE_B",
            new SubjectIdentity("FR", "الفرنسية"),
            "1BAC-2",
            RoomIdentity.Unassigned,
            TimetableSpan.Create("الثلاثاء", DayPeriod.Morning, "H2", 1),
            teacherB,
            [new StudentGroupReference("1BAC-2", null, "1BAC-2")]);

        var doc = new TimetableDocument
        {
            Teachers =
            [
                new TimetableTeacherMeta { Key = "tafwij:DUPLICATE_A", TeacherId = 101, DisplayName = "محمد الإدريسي", TeacherName = "محمد الإدريسي" },
                new TimetableTeacherMeta { Key = "tafwij:DUPLICATE_B", TeacherId = 102, DisplayName = "محمد الإدريسي", TeacherName = "محمد الإدريسي" }
            ],
            Activities = [actA, actB],
        };

        string json = TimetableDocumentCodec.Encode(doc);

        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            db.TimetableData.Add(new TimetableDataRow
            {
                SchoolYear = Year,
                CycleCode = Cycle,
                DataJson = json,
                UpdatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var reader = new JsonStaffTimetableReader(_factory);

        // When queried with null ID and ambiguous name "محمد الإدريسي", it refuses to merge and returns empty
        IReadOnlyList<StaffLesson> ambiguous = await reader.GetTeacherLessonsAsync(
            null, "محمد الإدريسي", Year, Cycle);
        Assert.Empty(ambiguous);

        // When queried with specific TeacherId 101, resolves precisely teacher 101's lesson
        IReadOnlyList<StaffLesson> teacher101Lessons = await reader.GetTeacherLessonsAsync(
            101, "محمد الإدريسي", Year, Cycle);
        StaffLesson lesson101 = Assert.Single(teacher101Lessons);
        Assert.Equal("tafwij:DUPLICATE_A", lesson101.TeacherKey);
        Assert.Equal("العربية", lesson101.Subject);

        // When queried with specific TeacherId 102, resolves precisely teacher 102's lesson
        IReadOnlyList<StaffLesson> teacher102Lessons = await reader.GetTeacherLessonsAsync(
            102, "محمد الإدريسي", Year, Cycle);
        StaffLesson lesson102 = Assert.Single(teacher102Lessons);
        Assert.Equal("tafwij:DUPLICATE_B", lesson102.TeacherKey);
        Assert.Equal("الفرنسية", lesson102.Subject);
    }

    [Fact]
    public async Task ReaderRetainsSimultaneousActivitiesInSameSlot()
    {
        var teacher = new TeacherIdentity("teacher:20", 20, "أستاذ تجريبي", "أستاذ تجريبي", matchStatus: "cin");

        var act1 = new TimetableActivity(
            "act-sim-1",
            "teacher:20",
            new SubjectIdentity("PC", "فيزياء"),
            "TCSF-1:G1",
            RoomIdentity.Create("مختبر 1"),
            TimetableSpan.Create("الجمعة", DayPeriod.Morning, "H1", 1),
            teacher,
            [new StudentGroupReference("TCSF-1", "G1", "TCSF-1:G1")]);

        var act2 = new TimetableActivity(
            "act-sim-2",
            "teacher:20",
            new SubjectIdentity("SVT", "علوم الحياة والارض"),
            "TCSF-1:G2",
            RoomIdentity.Create("مختبر 2"),
            TimetableSpan.Create("الجمعة", DayPeriod.Morning, "H1", 1),
            teacher,
            [new StudentGroupReference("TCSF-1", "G2", "TCSF-1:G2")]);

        var doc = new TimetableDocument
        {
            Teachers = [new TimetableTeacherMeta { Key = "teacher:20", TeacherId = 20, DisplayName = "أستاذ تجريبي", TeacherName = "أستاذ تجريبي" }],
            Activities = [act1, act2],
        };

        string json = TimetableDocumentCodec.Encode(doc);

        await using (Pencil2DbContext db = _factory.CreateDbContext())
        {
            db.TimetableData.Add(new TimetableDataRow
            {
                SchoolYear = Year,
                CycleCode = Cycle,
                DataJson = json,
                UpdatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        var reader = new JsonStaffTimetableReader(_factory);

        IReadOnlyList<StaffLesson> lessons = await reader.GetTeacherLessonsAsync(
            20, "أستاذ تجريبي", Year, Cycle);

        Assert.Equal(2, lessons.Count);
        Assert.All(lessons, l =>
        {
            Assert.Equal(DayOfWeek.Friday, l.Day);
            Assert.Equal(DayPeriod.Morning, l.Period);
            Assert.Equal("H1", l.SlotKey);
            Assert.Equal(1, l.SlotOrder);
            Assert.Equal("teacher:20", l.TeacherKey);
        });

        Assert.Contains(lessons, l => l.Section == "TCSF-1:G1" && l.Subject == "فيزياء");
        Assert.Contains(lessons, l => l.Section == "TCSF-1:G2" && l.Subject == "علوم الحياة والارض");
    }
}
