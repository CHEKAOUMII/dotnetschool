using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Staff;
using Pencil2.Application.Timetable;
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
}
