using Microsoft.Extensions.DependencyInjection;
using Pencil2.Server.Persistence;
using Pencil2.Server.Reliability;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class OperationOutcomePostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task CompletionRequiresMatchingReservationAndCannotReplaceCommittedOutcome()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        await using var firstHost = fixture.CreateSecondHost();
        await using var secondHost = fixture.CreateSecondHost();
        var first = firstHost.Services.GetRequiredService<DbOperationIdempotencyStore>();
        var second = secondHost.Services.GetRequiredService<DbOperationIdempotencyStore>();
        string operationId = Guid.NewGuid().ToString("N");
        const string routeKey = "synthetic.outcome";
        long userId = session.PrincipalUserId;
        var original = new StoredIdempotentOutcome(operationId, userId, routeKey, "original-hash", 200,
            "application/json", """{"id":42}""", DateTimeOffset.UtcNow);
        var replacement = original with { RequestHash = "different-hash", ResponseBodyJson = """{"id":99}""" };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => second.CompleteAsync(operationId, userId, routeKey, original));
        Assert.Equal(IdempotencyLookupStatus.NotFound,
            (await first.TryBeginAsync(operationId, userId, routeKey, original.RequestHash)).Status);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => second.CompleteAsync(operationId, userId, routeKey, replacement));
        Assert.Equal(IdempotencyLookupStatus.InFlight,
            (await second.TryBeginAsync(operationId, userId, routeKey, original.RequestHash)).Status);

        await first.CompleteAsync(operationId, userId, routeKey, original);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => second.CompleteAsync(operationId, userId, routeKey, replacement));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => second.CompleteAsync(operationId, userId, routeKey, replacement with { RequestHash = original.RequestHash }));
        await second.AbandonAsync(operationId, userId, routeKey);
        var replay = await second.TryBeginAsync(operationId, userId, routeKey, original.RequestHash);
        Assert.Equal(IdempotencyLookupStatus.Hit, replay.Status);
        Assert.Equal(original, replay.Outcome);
        Assert.Equal(IdempotencyLookupStatus.PayloadMismatch,
            (await second.TryBeginAsync(operationId, userId, routeKey, replacement.RequestHash)).Status);
    }
}
