using System.Net;
using Microsoft.EntityFrameworkCore;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Issuance;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class StudentProfileIssuanceTerminalEndpointsTests(
    Pencil2ServerTestFactory factory) : IClassFixture<Pencil2ServerTestFactory>
{
    private const string AppVersion = "0.1.0";

    [Fact]
    public async Task AuthorizedReplayConflictsAndScopeBoundariesPreserveTerminalOutcome()
    {
        HttpClient http = factory.CreateClient();
        string sessionToken = await LoginAsync(http);
        CalculationIssuanceRecord prepared = await AddPreparedAsync("endpoint-replay");
        StudentProfileFullHttpClient client = new(http);
        StudentProfileFullCallScope authorized =
            new(sessionToken, CycleCodes.Collegial, factory.CurrentSchoolYear, AppVersion);

        CalculationIssuanceRecord submitted = await client.MarkIssuanceSubmittedAsync(
            prepared.Id, "PrinterA", authorized);
        int auditCount = await AuditCountAsync(prepared.Id);
        CalculationIssuanceRecord replayed = await client.MarkIssuanceSubmittedAsync(
            prepared.Id, " PrinterA ", authorized);

        Assert.Equal(submitted.Status, replayed.Status);
        Assert.Equal(submitted.Destination, replayed.Destination);
        Assert.Equal(submitted.SubmittedAt, replayed.SubmittedAt);
        Assert.Equal(submitted.UpdatedAt, replayed.UpdatedAt);
        Assert.Equal(auditCount, await AuditCountAsync(prepared.Id));

        Pencil2ApiException payloadConflict = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.MarkIssuanceSubmittedAsync(prepared.Id, "PrinterB", authorized));
        Assert.Equal(HttpStatusCode.Conflict, payloadConflict.StatusCode);
        Assert.Equal("CALCULATION_ISSUANCE_TERMINAL_CONFLICT", payloadConflict.ErrorCode);
        Pencil2ApiException statusConflict = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.MarkIssuanceFailedAsync(prepared.Id, "Printer offline", authorized));
        Assert.Equal(HttpStatusCode.Conflict, statusConflict.StatusCode);

        CalculationIssuanceRecord recovered = Assert.IsType<CalculationIssuanceRecord>(
            await client.GetIssuanceByIdAsync(prepared.Id, authorized));
        Assert.Equal(submitted.Status, recovered.Status);
        Assert.Equal(submitted.Destination, recovered.Destination);
        Assert.Equal(submitted.SubmittedAt, recovered.SubmittedAt);

        Assert.Null(await client.GetIssuanceByIdAsync(
            prepared.Id,
            authorized with { CycleCode = CycleCodes.Qualifiant }));
        Assert.Null(await client.GetIssuanceByIdAsync(
            prepared.Id,
            authorized with { SchoolYear = factory.HistoricalSchoolYear }));

        Pencil2ApiException unauthenticated = await Assert.ThrowsAsync<Pencil2ApiException>(
            () => client.MarkIssuanceCancelledAsync(
                prepared.Id,
                authorized with { SessionToken = null }));
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
    }

    [Fact]
    public async Task ConcurrentEquivalentTerminalRequestsReturnOneStoredOutcome()
    {
        HttpClient http = factory.CreateClient();
        string sessionToken = await LoginAsync(http);
        CalculationIssuanceRecord prepared = await AddPreparedAsync("endpoint-concurrent");
        StudentProfileFullHttpClient client = new(http);
        StudentProfileFullCallScope scope =
            new(sessionToken, CycleCodes.Collegial, factory.CurrentSchoolYear, AppVersion);
        int auditCountBefore = await AuditCountAsync(prepared.Id);
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<CalculationIssuanceRecord> first = MarkAfterGateAsync(
            client, prepared.Id, scope, gate.Task);
        Task<CalculationIssuanceRecord> second = MarkAfterGateAsync(
            client, prepared.Id, scope, gate.Task);
        gate.SetResult();
        CalculationIssuanceRecord[] outcomes = await Task.WhenAll(first, second);

        Assert.All(outcomes, outcome =>
        {
            Assert.Equal(CalculationIssuanceStatus.Submitted, outcome.Status);
            Assert.Equal("PrinterA", outcome.Destination);
            Assert.Equal(outcomes[0].SubmittedAt, outcome.SubmittedAt);
            Assert.Equal(outcomes[0].UpdatedAt, outcome.UpdatedAt);
        });
        Assert.Equal(auditCountBefore + 1, await AuditCountAsync(prepared.Id));
    }

    private async Task<CalculationIssuanceRecord> AddPreparedAsync(string keySuffix)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        CalculationIssuanceRecord record = new()
        {
            IssuanceKey = $"ISS-{keySuffix}-{Guid.NewGuid():N}",
            DocumentSchoolYear = factory.CurrentSchoolYear,
            DataSchoolYear = factory.CurrentSchoolYear,
            CycleCode = CycleCodes.Collegial,
            StudentCode = Pencil2ServerTestFactory.CollegialStudent1Code,
            StudentName = "Synthetic Issuance Student",
            Status = CalculationIssuanceStatus.Prepared,
            IsBlank = true,
            GradingSnapshotJson = "{}",
            GradingSnapshotHash = string.Empty,
            ActorUserId = factory.PrincipalUserId.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
            ActorName = Pencil2ServerTestFactory.PrincipalUserName,
            PreparedAt = DateTime.UtcNow,
        };
        db.CalculationIssuances.Add(record);
        await db.SaveChangesAsync();
        return record;
    }

    private async Task<int> AuditCountAsync(int issuanceId)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        string entityId = issuanceId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return await db.AuditLog.AsNoTracking()
            .CountAsync(row =>
                row.EntityType == nameof(CalculationIssuanceRecord)
                && row.EntityId == entityId);
    }

    private static async Task<CalculationIssuanceRecord> MarkAfterGateAsync(
        StudentProfileFullHttpClient client,
        int id,
        StudentProfileFullCallScope scope,
        Task gate)
    {
        await gate;
        return await client.MarkIssuanceSubmittedAsync(id, "PrinterA", scope);
    }

    private static async Task<string> LoginAsync(
        HttpClient http,
        string userName = Pencil2ServerTestFactory.PrincipalUserName)
    {
        Pencil2HttpPilotClient loginClient = new(http);
        LoginResponse login = await loginClient.LoginAsync(
            new LoginRequest(userName, Pencil2ServerTestFactory.TestPassword));
        return login.SessionToken;
    }
}
