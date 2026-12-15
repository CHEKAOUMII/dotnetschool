using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Data;
using Pencil2.Application.Staff;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Server.Reliability;
using Xunit;
using static Pencil2.Server.Tests.CorrespondenceReplayPostgreSqlTests;

namespace Pencil2.Server.Tests;

public sealed class OfficeReplayPostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task SerializableArchiveClaimCannotSpinWhenConcurrentReceiptIsOutsideItsSnapshot()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var other = fixture.CreateSecondHost();
        using var scope = other.Services.CreateScope();
        var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var store = scope.ServiceProvider.GetRequiredService<IOperationIdempotencyStore>();
        const string route = "roster.archive.teacher";
        const string id = "concurrent-archive";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = await unit.ExecuteImmediateAsync(async ct =>
        {
            // Freeze this transaction's snapshot before a second connection commits.
            await store.TryBeginAsync("snapshot", session.PrincipalUserId, route, "a", ct);
            await using var db = session.CreateOperationalDbContext();
            if (!await db.IdempotencyOutcomes.AnyAsync(x => x.OperationId == id, ct))
            {
                db.IdempotencyOutcomes.Add(new()
                {
                    UserId = session.PrincipalUserId, OperationId = id, RouteKey = route,
                    RequestHash = "b", IsInFlight = false, StatusCode = 200, ContentType = "application/json",
                    ResponseBodyJson = "true", RecordedAtUtc = "2026-12-12T00:00:00.0000000+00:00",
                });
                await db.SaveChangesAsync(ct);
            }

            return await store.TryBeginAsync(id, session.PrincipalUserId, route, "b", ct);
        }, timeout.Token);
        Assert.True(result.Status is IdempotencyLookupStatus.InFlight or IdempotencyLookupStatus.Hit);
        var replay = await store.TryBeginAsync(id, session.PrincipalUserId, route, "b");
        Assert.Equal(IdempotencyLookupStatus.Hit, replay.Status);
    }

    [PostgreSql19Fact]
    public async Task BothArchiveActionsReplayTheOriginalTimestamp()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        string year = session.CurrentSchoolYear;
        var client = await LoginAsync(http, year);
        await using var db = session.CreateDbContext();
        var student = await db.Students.AsNoTracking().SingleAsync(x => x.Code == Pencil2ServerTestFactory.CollegialStudent2Code);
        var teacher = await client.AddTeacherAsync(new Teacher { SchoolYear = year, FullName = "Synthetic archive" }, "teacher");
        var teacherRow = await db.Teachers.AsNoTracking().SingleAsync(x => x.Id == teacher.Id);
        Task<RosterArchiveResult> ArchiveStudent() => client.ArchiveStudentAsync(
            new(student.Id, year, CycleCodes.Collegial, student.UpdatedAt), FailedSaveOperationId);
        Task<RosterArchiveResult> ArchiveTeacher() => client.ArchiveTeacherAsync(
            new(teacher.Id, year, CycleCodes.Collegial, teacherRow.UpdatedAt), FailedSaveOperationId);
        await RejectOutcomeAsync(session, "roster.archive.student", ArchiveStudent);
        await RejectOutcomeAsync(session, "roster.archive.teacher", ArchiveTeacher);
        var students = db.Students.IgnoreQueryFilters().AsNoTracking().Where(x => x.Id == student.Id);
        var teachers = db.Teachers.IgnoreQueryFilters().AsNoTracking().Where(x => x.Id == teacher.Id);
        Assert.Null((await students.SingleAsync()).ArchivedAt);
        Assert.Null((await teachers.SingleAsync()).ArchivedAt);
        var a = await ArchiveStudent();
        var b = await ArchiveTeacher();
        Assert.Equal(RosterArchiveStatus.Archived, a.Status);
        Assert.Equal(RosterArchiveStatus.Archived, b.Status);
        Assert.Equal(a, await ArchiveStudent());
        Assert.Equal(b, await ArchiveTeacher());
        Assert.NotNull((await students.SingleAsync()).ArchivedAt);
        Assert.NotNull((await teachers.SingleAsync()).ArchivedAt);
    }

    [PostgreSql19Fact]
    public async Task AnnualDeletionCannotRemoveALaterReplacement()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        string year = session.CurrentSchoolYear;
        var client = await LoginAsync(http, year);
        var date = Pencil2ServerTestFactory.GetValidAbsenceDate();
        var row = new Absence
        {
            SchoolYear = year, CycleCode = CycleCodes.Collegial, StudentCode = Pencil2ServerTestFactory.CollegialStudent1Code,
            AbsenceType = AbsenceType.Unjustified, AbsenceDate = date, Hours = 2,
            Month = date.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
        };
        await using var db = session.CreateDbContext();
        var rows = db.Absences.AsNoTracking().Where(x => x.StudentCode == row.StudentCode);
        Task<AnnualAbsenceMutationResponse> Save() => client.SaveAnnualAbsenceAsync(row, FailedSaveOperationId);
        await RejectOutcomeAsync(session, "absences.annual.save", Save);
        Assert.False(await rows.AnyAsync());
        Assert.Equal(await Save(), await Save());
        var saved = await rows.SingleAsync();
        Assert.Equal(2, saved.Hours);
        Task<AnnualAbsenceMutationResponse> Delete() => client.DeleteAnnualAbsenceAsync(saved.Id, year, FailedSaveOperationId);
        await RejectOutcomeAsync(session, "absences.annual.delete", Delete);
        Assert.Equal(saved.Id, (await rows.SingleAsync()).Id);
        Assert.Equal(await Delete(), await Delete());
        Assert.False(await rows.AnyAsync());
        await client.SaveAnnualAbsenceAsync(row, "replacement");
        Task<AnnualAbsenceMutationResponse> Clear() => client.DeleteAnnualAbsencesByYearAsync(year, FailedSaveOperationId);
        await RejectOutcomeAsync(session, "absences.annual.delete-year", Clear);
        Assert.Equal(2, (await rows.SingleAsync()).Hours);
        var cleared = await Clear();
        Assert.False(await rows.AnyAsync());
        row.Hours = 3;
        await client.SaveAnnualAbsenceAsync(row, "newer");
        Assert.Equal(cleared, await Clear());
        Assert.Equal(3, (await rows.SingleAsync()).Hours);
    }

    [PostgreSql19Fact]
    public async Task StaffAttendanceChangesAndTheirReceiptsRollBackTogether()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        string year = session.CurrentSchoolYear;
        var client = await LoginAsync(http, year);
        const string name = "Synthetic attendance";
        var teacher = await client.AddTeacherAsync(new Teacher { SchoolYear = year, FullName = name }, "attendance-teacher");
        var request = new StaffAttendanceSaveRequest(null, teacher.Id, name, "Math", AttendanceType.Absence,
            AbsencePeriod.Morning, Pencil2ServerTestFactory.GetValidAbsenceDate(), null, null, null, null, null, true);
        await using var db = session.CreateDbContext();
        var rows = db.StaffAttendanceRecords.AsNoTracking().Where(x => x.TeacherId == teacher.Id);
        Task<StaffAttendanceSaveOutcome> Save() => client.SaveStaffAttendanceAsync(request, FailedSaveOperationId);
        await RejectOutcomeAsync(session, "staff.attendance.save", Save);
        Assert.False(await rows.AnyAsync());
        Assert.Equal(1, (await Save()).Saved);
        Assert.Equal(1, (await Save()).Saved);
        int id = (await rows.SingleAsync()).Id;
        Task<bool> Update() => client.UpdateStaffAttendanceAsync(request with { Id = id, Notes = "Changed" }, FailedSaveOperationId);
        await RejectOutcomeAsync(session, "staff.attendance.update", Update);
        Assert.NotEqual("Changed", (await rows.SingleAsync()).Notes);
        Assert.True(await Update());
        Assert.True(await Update());
        Task<bool> Delete() => client.DeleteStaffAttendanceAsync(id, FailedSaveOperationId);
        await RejectOutcomeAsync(session, "staff.attendance.delete", Delete);
        Assert.Equal("Changed", (await rows.SingleAsync()).Notes);
        Assert.True(await Delete());
        Assert.True(await Delete());
        Assert.False(await rows.AnyAsync());
    }

    private static async Task<Pencil2HttpPilotClient> LoginAsync(HttpClient http, string year)
    {
        var client = new Pencil2HttpPilotClient(http);
        await client.LoginAsync(new(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, year);
        return client;
    }
}
