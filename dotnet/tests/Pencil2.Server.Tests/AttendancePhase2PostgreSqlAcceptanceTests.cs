using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.TestSupport;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class AttendancePhase2PostgreSqlAcceptanceTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task DifferentEditsFromTheSameRosterConflictAndAStaleDeleteCannotEraseTheWinner()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var secondHost = fixture.CreateSecondHost();
        using HttpClient officeA = session.CreateHttpClient(null);
        using HttpClient officeB = secondHost.CreateClient();
        var guardian = new Pencil2HttpPilotClient(officeA);
        var supervisor = new Pencil2HttpPilotClient(officeB);
        await SignInAsync(guardian, supervisor, session.CurrentSchoolYear);
        string year = session.CurrentSchoolYear;
        string code = Pencil2ServerTestFactory.CollegialStudent1Code;
        DateOnly date = Pencil2ServerTestFactory.GetValidAbsenceDate();
        string month = date.Month.ToString(CultureInfo.InvariantCulture);
        var row = new DailyAbsenceRowDto(code, AbsenceTypeText.Unjustified, 1, false, SlotKey: "8-9");
        var request = new SaveDailyAbsencesRequest(year, Pencil2ServerTestFactory.CollegialSection, date,
            [row], []) { ExpectedDayRows = [] };

        async Task<DailyAbsenceRowDto?> SaveAsync(Pencil2HttpPilotClient client, DailyAbsenceRowDto edit)
        {
            try
            {
                await client.SaveDailyAbsencesAsync(request with { DayRows = [edit] }, Guid.NewGuid().ToString("N"));
                return edit;
            }
            catch (Pencil2ApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict &&
                ex.ErrorCode == "ABSENCE_DAY_CONFLICT")
            {
                return null;
            }
        }

        await using Pencil2DbContext blocker = session.CreateDbContext();
        await using var transaction = await blocker.Database.BeginTransactionAsync();
        await PostgresAdvisoryLocks.AcquireAbsenceMonthLockAsync(blocker, code, year, month);
        var results = await ConcurrentOfficeWrites.ReleaseTogetherAsync<DailyAbsenceRowDto?>(blocker,
            [SaveAsync(guardian, row), SaveAsync(supervisor, row with { Hours = 2, SlotKey = "8-9,9-10" })]);
        var winner = Assert.Single(results.OfType<DailyAbsenceRowDto>());
        var updated = winner with { Justification = "confirmed by office" };
        await supervisor.SaveDailyAbsencesAsync(request with { DayRows = [updated], ExpectedDayRows = [winner] },
            Guid.NewGuid().ToString("N"));

        var staleDelete = request with { DayRows = [], DeleteStudentCodes = [code], ExpectedDayRows = [winner] };
        var conflict = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            guardian.SaveDailyAbsencesAsync(staleDelete, Guid.NewGuid().ToString("N")));
        Assert.Equal(System.Net.HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("ABSENCE_DAY_CONFLICT", conflict.ErrorCode);
        await using Pencil2DbContext verify = session.CreateDbContext();
        var day = await verify.AbsenceDays.SingleAsync(d => d.StudentCode == code && d.AbsenceDate == date);
        Assert.Equal(updated.Justification, day.Reason);
        Assert.Equal(winner.Hours, day.Hours);
        var total = await verify.Absences.SingleAsync(a => a.StudentCode == code && a.Month == month);
        Assert.Equal(winner.Hours, total.Hours);
    }

    [PostgreSql19Fact]
    public async Task StaleSessionStatusConflictsEvenWhenTheSlotHadNoRowOrStudentAbsences()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var secondHost = fixture.CreateSecondHost();
        using HttpClient officeA = session.CreateHttpClient(null);
        using HttpClient officeB = secondHost.CreateClient();
        var guardian = new Pencil2HttpPilotClient(officeA);
        var supervisor = new Pencil2HttpPilotClient(officeB);
        string year = session.CurrentSchoolYear;
        await SignInAsync(guardian, supervisor, year);
        DateOnly date = Pencil2ServerTestFactory.GetValidAbsenceDate();
        const string slot = "10-11";
        string section = Pencil2ServerTestFactory.CollegialSection;
        var request = new SaveDailyAbsencesRequest(year, section, date, [], []);
        string[] statuses = [ClassSessionStatus.NotHeld, ClassSessionStatus.NoAbsence];
        Pencil2HttpPilotClient[] offices = [guardian, supervisor];
        string[] operationIds = [Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N")];

        async Task<bool> SaveAsync(int office)
        {
            try
            {
                await offices[office].SaveDailyAbsencesAsync(
                    request with { SessionStatusChanges = [new(slot, null, statuses[office])] }, operationIds[office]);
                return true;
            }
            catch (Pencil2ApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict &&
                ex.ErrorCode == "ABSENCE_SESSION_CONFLICT")
            {
                return false;
            }
        }

        await using Pencil2DbContext blocker = session.CreateDbContext();
        await using var transaction = await blocker.Database.BeginTransactionAsync();
        await PostgresAdvisoryLocks.AcquireClassSessionStatusesLockAsync(blocker, year, CycleCodes.Collegial, section, date);
        bool[] results = await ConcurrentOfficeWrites.ReleaseTogetherAsync(blocker, [SaveAsync(0), SaveAsync(1)]);
        Assert.Single(results, saved => saved);
        int winner = results[0] ? 0 : 1;
        int loser = 1 - winner;
        Assert.True(await SaveAsync(winner));
        Assert.False(await SaveAsync(loser));

        await using Pencil2DbContext verify = session.CreateDbContext();
        var stored = await verify.ClassSessionStatuses.SingleAsync(s => s.SessionDate == date && s.Slot == slot);
        Assert.Equal(statuses[winner], stored.Status);

        // Matching proposals and explicit no-op edits may come from a stale screen.
        await offices[loser].SaveDailyAbsencesAsync(request with
        {
            SessionStatusChanges = [new(slot, null, statuses[winner])],
        }, operationIds[loser]);
        await supervisor.SaveDailyAbsencesAsync(request with
        {
            SessionStatusChanges = [new(slot, null, null)],
        }, Guid.NewGuid().ToString("N"));
        Assert.Equal(statuses[winner], await verify.ClassSessionStatuses.Where(s => s.Id == stored.Id)
            .Select(s => s.Status).SingleAsync());
    }

    [PostgreSql19Fact]
    public async Task StaleSessionDeletionRollsBackTheEntireSaveAndDifferentSlotsCanBeEditedIndependently()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var secondHost = fixture.CreateSecondHost();
        using HttpClient officeA = session.CreateHttpClient(null);
        using HttpClient officeB = secondHost.CreateClient();
        var guardian = new Pencil2HttpPilotClient(officeA);
        var supervisor = new Pencil2HttpPilotClient(officeB);
        string year = session.CurrentSchoolYear;
        await SignInAsync(guardian, supervisor, year);
        DateOnly date = Pencil2ServerTestFactory.GetValidAbsenceDate();
        string section = Pencil2ServerTestFactory.CollegialSection;
        const string first = "11-12";
        const string second = "14-15";
        const string third = "15-16";
        const string code = "STU-SESSION-STATUS";
        await using (Pencil2DbContext seed = session.CreateDbContext())
        {
            seed.Students.Add(new Student
            {
                Code = code,
                FullName = "Synthetic attendance student",
                Section = section,
                Level = "1AC",
                SchoolName = "Test School",
                SchoolYear = year,
                Status = StudentStatus.Active,
                RegistrationType = "new",
                CycleCode = CycleCodes.Collegial,
            });
            await seed.SaveChangesAsync();
        }

        var request = new SaveDailyAbsencesRequest(year, section, date, [], []);
        var editA = request with { SessionStatusChanges = [new(first, null, ClassSessionStatus.NotHeld)] };
        var editB = request with { SessionStatusChanges = [new(second, null, ClassSessionStatus.NoAbsence)] };

        await using Pencil2DbContext blocker = session.CreateDbContext();
        await using var transaction = await blocker.Database.BeginTransactionAsync();
        await PostgresAdvisoryLocks.AcquireClassSessionStatusesLockAsync(blocker, year, CycleCodes.Collegial, section, date);
        await ConcurrentOfficeWrites.ReleaseTogetherAsync(blocker,
        [
            guardian.SaveDailyAbsencesAsync(editA, Guid.NewGuid().ToString("N")),
            supervisor.SaveDailyAbsencesAsync(editB, Guid.NewGuid().ToString("N")),
        ]);
        await guardian.SaveDailyAbsencesAsync(request with
        {
            SessionStatusChanges = [new(first, ClassSessionStatus.NotHeld, ClassSessionStatus.NoAbsence)],
        }, Guid.NewGuid().ToString("N"));

        var stale = request with
        {
            DayRows = [new(code, AbsenceTypeText.Unjustified, 1, false, "16-17")],
            ExpectedDayRows = [],
            SessionStatusChanges = [
                new(third, null, ClassSessionStatus.NotHeld),
                new(first, ClassSessionStatus.NotHeld, null),
            ],
        };
        await using Pencil2DbContext verify = session.CreateDbContext();
        string month = date.Month.ToString(CultureInfo.InvariantCulture);
        var monthly = verify.Absences.Where(a => a.StudentCode == code && a.Month == month && a.SchoolYear == year);
        double hours = await monthly.SumAsync(a => a.Hours);
        string operationId = Guid.NewGuid().ToString("N");
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var conflict = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
                supervisor.SaveDailyAbsencesAsync(stale, operationId));
            Assert.Equal(System.Net.HttpStatusCode.Conflict, conflict.StatusCode);
            Assert.Equal("ABSENCE_SESSION_CONFLICT", conflict.ErrorCode);
        }

        Assert.False(await verify.AbsenceDays.AnyAsync(d => d.StudentCode == code && d.AbsenceDate == date));
        Assert.Equal(hours, await monthly.SumAsync(a => a.Hours));
        string[] slots = [first, second, third];
        var sessionStatuses = verify.ClassSessionStatuses.Where(s => s.SessionDate == date && slots.Contains(s.Slot));
        var previous = await sessionStatuses.ToDictionaryAsync(s => s.Slot, s => s.Status);
        Assert.Equal(2, previous.Count);
        Assert.Equal(ClassSessionStatus.NoAbsence, previous[first]);
        Assert.Equal(ClassSessionStatus.NoAbsence, previous[second]);

        var reviewed = stale with
        {
            SessionStatusChanges = [
                new(third, null, ClassSessionStatus.NotHeld),
                new(first, ClassSessionStatus.NoAbsence, null),
            ],
        };
        var saved = await supervisor.SaveDailyAbsencesAsync(reviewed, operationId);
        Assert.Equal(saved, await supervisor.SaveDailyAbsencesAsync(reviewed, operationId));
        // A second office can independently converge on the same deletion.
        await guardian.SaveDailyAbsencesAsync(request with
        {
            SessionStatusChanges = [new(first, ClassSessionStatus.NoAbsence, null)],
        }, Guid.NewGuid().ToString("N"));
        var updated = await sessionStatuses.ToDictionaryAsync(s => s.Slot, s => s.Status);
        Assert.Equal(2, updated.Count);
        Assert.Equal(ClassSessionStatus.NoAbsence, updated[second]);
        Assert.Equal(ClassSessionStatus.NotHeld, updated[third]);
        Assert.Equal(1, await verify.AbsenceDays.Where(d => d.StudentCode == code && d.AbsenceDate == date).SumAsync(d => d.Hours));
        Assert.Equal(hours + 1, await monthly.SumAsync(a => a.Hours));
    }

    private static async Task SignInAsync(Pencil2HttpPilotClient guardian, Pencil2HttpPilotClient supervisor, string year)
    {
        await Task.WhenAll(
            guardian.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.GuardianUserName, Pencil2ServerTestFactory.TestPassword)),
            supervisor.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword)));
        guardian.SetDestination(CycleCodes.Collegial, year);
        supervisor.SetDestination(CycleCodes.Collegial, year);
    }

    [PostgreSql19Fact]
    public async Task TwoOfficesSavingTheSameDayAndRetryingCountTheHoursOnce()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var secondHost = fixture.CreateSecondHost();
        using HttpClient officeA = session.CreateHttpClient(null);
        using HttpClient officeB = secondHost.CreateClient();
        var guardian = new Pencil2HttpPilotClient(officeA);
        var supervisor = new Pencil2HttpPilotClient(officeB);
        string year = session.CurrentSchoolYear;
        await SignInAsync(guardian, supervisor, year);

        string code = Pencil2ServerTestFactory.CollegialStudent2Code;
        DateOnly date = Pencil2ServerTestFactory.GetValidAbsenceDate();
        string month = date.Month.ToString(CultureInfo.InvariantCulture);
        var request = new SaveDailyAbsencesRequest(year, Pencil2ServerTestFactory.CollegialSection, date,
            [new DailyAbsenceRowDto(code, AbsenceTypeText.Unjustified, 1, false, SlotKey: "8-9")], [])
            { ExpectedDayRows = [] };
        string firstId = Guid.NewGuid().ToString("N");
        string secondId = Guid.NewGuid().ToString("N");

        await using Pencil2DbContext blocker = session.CreateDbContext();
        await using var transaction = await blocker.Database.BeginTransactionAsync();
        await PostgresAdvisoryLocks.AcquireAbsenceMonthLockAsync(blocker, code, year, month);
        var saved = await ConcurrentOfficeWrites.ReleaseTogetherAsync<SaveDailyAbsencesResponse>(blocker,
            [guardian.SaveDailyAbsencesAsync(request, firstId), supervisor.SaveDailyAbsencesAsync(request, secondId)]);
        Assert.Equal(firstId, saved[0].OperationId);
        Assert.Equal(secondId, saved[1].OperationId);

        var replayed = await Task.WhenAll(
            guardian.SaveDailyAbsencesAsync(request, firstId),
            supervisor.SaveDailyAbsencesAsync(request, secondId));
        Assert.Equal(saved, replayed);

        await using Pencil2DbContext verify = session.CreateDbContext();
        var day = await verify.AbsenceDays.AsNoTracking().SingleAsync(d =>
            d.StudentCode == code && d.SchoolYear == year && d.CycleCode == CycleCodes.Collegial);
        Assert.Equal(date, day.AbsenceDate);
        Assert.Equal(1, day.Hours);
        var total = await verify.Absences.AsNoTracking().SingleAsync(a =>
            a.StudentCode == code && a.SchoolYear == year && a.CycleCode == CycleCodes.Collegial);
        Assert.Equal(month, total.Month);
        Assert.Equal(1, total.Hours);
        Assert.Equal(0, total.Days);
    }
}
