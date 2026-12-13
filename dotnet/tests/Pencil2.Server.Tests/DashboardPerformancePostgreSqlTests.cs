using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Students;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests;

public sealed class DashboardPerformancePostgreSqlTests(ITestOutputHelper output) : IAsyncLifetime, IDisposable
{
    private readonly Phase2PostgreSqlAcceptanceFixture _fixture = new();
    private const string Section = Pencil2ServerTestFactory.CollegialSection;

    public Task InitializeAsync() => _fixture.InitializeAsync();
    public Task DisposeAsync() => _fixture.DisposeAsync();
    public void Dispose() => _fixture.Dispose();

    [PostgreSql19Fact]
    public async Task DashboardReflectsRosterAndTimetableChangesBetweenRequests()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(_fixture.Session);
        string year = session.CurrentSchoolYear;
        using var http = session.CreateHttpClient(null);
        var login = await new Pencil2HttpPilotClient(http).LoginAsync(new LoginRequest(
            Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        var client = new StudentReadSliceHttpClient(http)
        {
            SessionToken = login.SessionToken,
            ActiveCycleCode = CycleCodes.Collegial,
            SelectedSchoolYear = year,
        };

        var before = await client.GetDashboardSummaryAsync(year);
        bool measure = Environment.GetEnvironmentVariable("PENCIL2_DASHBOARD_PROBE") == "1";
        int students = measure ? 2000 : 4;
        int activities = measure ? 800 : 8;
        await using var db = session.CreateDbContext();
        for (int i = 0; i < students; i++)
        {
            db.Students.Add(new Student
            {
                Code = $"PROBE-{i:D4}", FullName = $"تلميذ تجريبي {i:D4}", Section = Section,
                Level = "1AC", Gender = i % 2 == 0 ? "ذكر" : "أنثى", BirthDate = new DateOnly(2012, 3, 4),
                SchoolName = "Synthetic school", SchoolYear = year, CycleCode = CycleCodes.Collegial,
            });
        }

        await db.SaveChangesAsync();
        await CheckAsync("roster", hasTimetable: false);
        var timetable = new TimetableDataRow
        {
            SchoolYear = year, CycleCode = CycleCodes.Collegial, Revision = 1,
            GenerationId = Guid.NewGuid().ToString("N"), UpdatedAt = DateTime.UtcNow,
            DataJson = TimetableDocumentCodec.Encode(new TimetableDocument
            {
                Activities = Enumerable.Range(0, activities).Select(i => new TimetableActivity(
                    $"session-{i}", $"teacher-{i % 4}", new SubjectIdentity(null, i % 2 == 0 ? "الرياضيات" : "اللغة العربية"),
                    Section, RoomIdentity.Create("A"), TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1),
                    null, [new StudentGroupReference(Section, null, Section)])).ToList(),
            }),
        };
        Assert.Equal(activities, TimetableDocumentCodec.Decode(timetable.DataJson).Activities.Count);
        db.TimetableData.Add(timetable);
        await db.SaveChangesAsync();
        await CheckAsync("timetable", hasTimetable: true);

        if (measure)
        {
            await using var host = _fixture.CreateSecondHost();
            var repository = host.Services.GetRequiredService<IStudentRepository>();
            var full = new List<double>();
            var projected = new List<double>();
            for (int i = -4; i < 16; i++)
            {
                foreach (bool legacy in new[] { i % 2 == 0, i % 2 != 0 })
                {
                    long start = Stopwatch.GetTimestamp();
                    int count = legacy
                        ? (await repository.ListByYearAsync(year, CycleCodes.Collegial)).Count
                        : (await repository.ListDashboardRowsAsync(year, CycleCodes.Collegial)).Count;
                    double duration = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    Assert.Equal(before.Total + students, count);
                    if (i >= 0)
                    {
                        (legacy ? full : projected).Add(duration);
                    }
                }
            }

            full.Sort();
            projected.Sort();
            output.WriteLine($"Median roster read: full {(full[7] + full[8]) / 2:F2} ms, projected {(projected[7] + projected[8]) / 2:F2} ms");
        }

        async Task CheckAsync(string scenario, bool hasTimetable)
        {
            var times = new List<double>();
            for (int i = measure ? -3 : 0; i < (measure ? 15 : 1); i++)
            {
                long start = Stopwatch.GetTimestamp();
                var summary = await client.GetDashboardSummaryAsync(year);
                if (i >= 0)
                {
                    times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                }

                Assert.Equal(before.Total + students, summary.Total);
                Assert.Equal(before.Males + students / 2, summary.Males);
                Assert.Equal(before.Females + students / 2, summary.Females);
                Assert.Equal(hasTimetable ? 2 : 0, summary.Ratios?.Count ?? 0);
                Assert.All(summary.Ratios ?? [], ratio => Assert.Equal(2, ratio.TeacherCount));
            }

            times.Sort();
            output.WriteLine($"Dashboard {scenario}: {times.Count} reads, median {times[times.Count / 2]:F2} ms");
        }
    }
}
