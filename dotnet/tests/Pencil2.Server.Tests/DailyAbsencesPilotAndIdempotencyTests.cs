using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class DailyAbsencesPilotAndIdempotencyTests : IClassFixture<Pencil2ServerTestFactory>
{
    private readonly Pencil2ServerTestFactory _factory;

    public DailyAbsencesPilotAndIdempotencyTests(Pencil2ServerTestFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task DailyAbsencesScreenLoadsRosterAndSavedRowsInSingleRoundTrip()
    {
        Pencil2HttpPilotClient client = await CreateAuthenticatedGuardianClientAsync();
        DateOnly absenceDate = Pencil2ServerTestFactory.GetValidAbsenceDate(nonSundayDaysBack: 0);

        DailyAbsencesScreenResponse initialScreen = await client.GetDailyAbsencesScreenAsync(
            _factory.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            absenceDate);

        Assert.Equal(_factory.CurrentSchoolYear, initialScreen.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, initialScreen.CycleCode);
        Assert.Equal(Pencil2ServerTestFactory.CollegialSection, initialScreen.Section);
        Assert.Contains(
            initialScreen.Students,
            s => s.Code == Pencil2ServerTestFactory.CollegialStudent1Code);
        Assert.Contains(
            initialScreen.Students,
            s => s.Code == Pencil2ServerTestFactory.CollegialStudent2Code);

        SaveDailyAbsencesRequest saveRequest = new(
            _factory.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            absenceDate,
            [
                new DailyAbsenceRowDto(
                    Pencil2ServerTestFactory.CollegialStudent1Code,
                    AbsenceTypeText.Unjustified,
                    Hours: 2.0,
                    IsFullDay: false,
                    SlotKey: "8-9"),
            ],
            []);

        SaveDailyAbsencesResponse saveResult = await client.SaveDailyAbsencesAsync(
            saveRequest,
            operationId: $"op-screen-save-{Guid.NewGuid():N}");

        Assert.True(saveResult.SavedCount >= 1);

        DailyAbsencesScreenResponse reloadedScreen = await client.GetDailyAbsencesScreenAsync(
            _factory.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            absenceDate);

        DailyAbsenceRowDto savedRow = Assert.Single(
            reloadedScreen.AbsenceDays,
            r => r.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code);

        Assert.Equal(AbsenceTypeText.Unjustified, savedRow.AbsenceType);
        Assert.Equal(2.0, savedRow.Hours, precision: 6);
        Assert.False(savedRow.IsFullDay);
    }

    [Fact]
    public async Task ReplayingSameOperationIdAfterLostResponseReturnsCachedResultWithSingleAuditRow()
    {
        Pencil2HttpPilotClient client = await CreateAuthenticatedGuardianClientAsync();
        DateOnly absenceDate = Pencil2ServerTestFactory.GetValidAbsenceDate(nonSundayDaysBack: 1);
        const string operationId = "op-replay-1";

        SaveDailyAbsencesRequest request = new(
            _factory.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            absenceDate,
            [
                new DailyAbsenceRowDto(
                    Pencil2ServerTestFactory.CollegialStudent1Code,
                    AbsenceTypeText.Justified,
                    Hours: 1.0,
                    IsFullDay: false,
                    SlotKey: "10-11"),
            ],
            []);

        SaveDailyAbsencesResponse first = await client.SaveDailyAbsencesAsync(
            request,
            operationId: operationId);

        SaveDailyAbsencesResponse replayed = await client.SaveDailyAbsencesAsync(
            request,
            operationId: operationId);

        Assert.Equal(first.SavedCount, replayed.SavedCount);
        Assert.Equal(operationId, first.OperationId);
        Assert.Equal(first.OperationId, replayed.OperationId);

        await using Pencil2DbContext db = _factory.CreateDbContext();

        List<AbsenceDay> domainDays = await db.AbsenceDays
            .AsNoTracking()
            .Where(d =>
                d.SchoolYear == _factory.CurrentSchoolYear &&
                d.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code &&
                d.AbsenceDate == absenceDate)
            .ToListAsync();

        AbsenceDay savedDay = Assert.Single(domainDays);
        string dayEntityId = savedDay.Id.ToString(CultureInfo.InvariantCulture);

        List<AuditLogEntry> auditRows = await db.AuditLog
            .AsNoTracking()
            .Where(a =>
                a.EntityType == nameof(AbsenceDay) &&
                a.EntityId == dayEntityId)
            .ToListAsync();

        AuditLogEntry singleAudit = Assert.Single(auditRows);
        Assert.Equal(_factory.GuardianUserId, singleAudit.ActorUserId);
    }

    [Fact]
    public async Task ReusingOperationIdWithDifferentPayloadReturns409Conflict()
    {
        Pencil2HttpPilotClient client = await CreateAuthenticatedGuardianClientAsync();
        DateOnly absenceDate = Pencil2ServerTestFactory.GetValidAbsenceDate(nonSundayDaysBack: 2);
        const string operationId = "op-replay-conflict-1";

        SaveDailyAbsencesRequest initialRequest = new(
            _factory.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            absenceDate,
            [
                new DailyAbsenceRowDto(
                    Pencil2ServerTestFactory.CollegialStudent1Code,
                    AbsenceTypeText.Unjustified,
                    Hours: 1.0,
                    IsFullDay: false,
                    SlotKey: "8-9"),
            ],
            []);

        await client.SaveDailyAbsencesAsync(initialRequest, operationId: operationId);

        SaveDailyAbsencesRequest conflictingRequest = new(
            _factory.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            absenceDate,
            [
                new DailyAbsenceRowDto(
                    Pencil2ServerTestFactory.CollegialStudent1Code,
                    AbsenceTypeText.Justified,
                    Hours: 3.0,
                    IsFullDay: false,
                    SlotKey: "9-10"),
            ],
            []);

        Pencil2ApiException conflict = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.SaveDailyAbsencesAsync(conflictingRequest, operationId: operationId));

        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("OPERATION_ID_PAYLOAD_MISMATCH", conflict.ErrorCode);
    }

    [Fact]
    public async Task AbsenceAnalyticsEndpointReturnsTotalsAndBreakdownsForActiveCycle()
    {
        Pencil2HttpPilotClient client = await CreateAuthenticatedGuardianClientAsync();
        DateOnly absenceDate = Pencil2ServerTestFactory.GetValidAbsenceDate(nonSundayDaysBack: 3);

        AbsenceAnalyticsResponse before = await client.GetAbsenceAnalyticsAsync(_factory.CurrentSchoolYear);

        SaveDailyAbsencesRequest saveRequest = new(
            _factory.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection,
            absenceDate,
            [
                new DailyAbsenceRowDto(
                    Pencil2ServerTestFactory.CollegialStudent2Code,
                    AbsenceTypeText.Unjustified,
                    Hours: 4.0,
                    IsFullDay: true),
            ],
            []);

        await client.SaveDailyAbsencesAsync(
            saveRequest,
            operationId: $"op-analytics-{Guid.NewGuid():N}");

        AbsenceAnalyticsResponse after = await client.GetAbsenceAnalyticsAsync(_factory.CurrentSchoolYear);

        Assert.True(after.TotalRecords >= 1);
        Assert.Equal(before.TotalHours + 4.0, after.TotalHours, precision: 6);
        Assert.True(after.TotalDays >= before.TotalDays + 1.0);
        Assert.NotEmpty(after.StudentHourTotals);
        Assert.Equal(after.TotalHours, after.StudentHourTotals.Sum(), precision: 6);
        AbsenceAnalyticsDetailsDto details = Assert.IsType<AbsenceAnalyticsDetailsDto>(after.Details);
        Assert.Equal(after.TotalHours, details.BySection.Sum(section => section.TotalHours), precision: 6);
        Assert.Equal(after.TotalHours, details.ByMonth.Sum(month => month.TotalHours), precision: 6);
        AbsenceAnalyticsStudentDto absentee = Assert.Single(
            details.TopAbsentees, row => row.StudentCode == Pencil2ServerTestFactory.CollegialStudent2Code);
        Assert.Equal(Pencil2ServerTestFactory.CollegialSection, absentee.Section);
        Assert.False(string.IsNullOrWhiteSpace(absentee.FullName));
        Assert.True(absentee.TotalHours >= 4.0);
    }

    [Fact]
    public async Task DailySaveRollsBackWhenRecordingTheOutcomeFailsAndCanReplayTheSameOperation()
    {
        using var faultedHost = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IOperationIdempotencyStore>(sp =>
                new FailFirstCompletion(sp.GetRequiredService<DbOperationIdempotencyStore>()))));
        using HttpClient http = faultedHost.CreateClient();
        Pencil2HttpPilotClient client = new(http);
        await client.LoginAsync(new LoginRequest(Pencil2ServerTestFactory.GuardianUserName,
            Pencil2ServerTestFactory.TestPassword));
        client.SetDestination(CycleCodes.Collegial, _factory.CurrentSchoolYear);

        DateOnly date = Pencil2ServerTestFactory.GetValidAbsenceDate(nonSundayDaysBack: 4);
        const string operationId = "op-completion-fault";
        SaveDailyAbsencesRequest request = new(_factory.CurrentSchoolYear,
            Pencil2ServerTestFactory.CollegialSection, date,
            [new(Pencil2ServerTestFactory.CollegialStudent1Code, AbsenceTypeText.Unjustified, 1, false, "8-9")],
            [], CycleCode: CycleCodes.Collegial);

        Pencil2ApiException wrongCycle = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveDailyAbsencesAsync(request with { CycleCode = CycleCodes.Qualifiant }, operationId));
        Assert.Equal("ABSENCE_SCOPE_MISMATCH", wrongCycle.ErrorCode);

        Pencil2ApiException failed = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            client.SaveDailyAbsencesAsync(request, operationId));
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);

        await using Pencil2DbContext db = _factory.CreateDbContext();
        Assert.False(await db.AbsenceDays.AnyAsync(row => row.AbsenceDate == date
            && row.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code));

        SaveDailyAbsencesResponse saved = await client.SaveDailyAbsencesAsync(request, operationId);
        Assert.Equal(saved, await client.SaveDailyAbsencesAsync(request, operationId));
        AbsenceDay day = await db.AbsenceDays.AsNoTracking().SingleAsync(row => row.AbsenceDate == date
            && row.StudentCode == Pencil2ServerTestFactory.CollegialStudent1Code);
        string entityId = day.Id.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(1, await db.AuditLog.CountAsync(row => row.EntityType == nameof(AbsenceDay)
            && row.EntityId == entityId));
    }

    private sealed class FailFirstCompletion(IOperationIdempotencyStore inner) : IOperationIdempotencyStore
    {
        private int _armed = 1;

        public Task<IdempotencyClaimResult> TryBeginAsync(string operationId, long userId, string routeKey,
            string requestHash, CancellationToken ct = default) =>
            inner.TryBeginAsync(operationId, userId, routeKey, requestHash, ct);

        public Task CompleteAsync(string operationId, long userId, string routeKey,
            StoredIdempotentOutcome outcome, CancellationToken ct = default) =>
            Interlocked.Exchange(ref _armed, 0) == 1
                ? Task.FromException(new InvalidOperationException("Simulated outcome persistence failure."))
                : inner.CompleteAsync(operationId, userId, routeKey, outcome, ct);

        public Task AbandonAsync(string operationId, long userId, string routeKey, CancellationToken ct = default) =>
            inner.AbandonAsync(operationId, userId, routeKey, ct);
    }

    private async Task<Pencil2HttpPilotClient> CreateAuthenticatedGuardianClientAsync()
    {
        Pencil2HttpPilotClient client = _factory.CreatePilotClient();
        await client.LoginAsync(
            new LoginRequest(Pencil2ServerTestFactory.GuardianUserName, Pencil2ServerTestFactory.TestPassword));
        client.ActiveCycleCode = CycleCodes.Collegial;
        return client;
    }
}
