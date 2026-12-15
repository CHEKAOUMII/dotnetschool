using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Npgsql;
using Pencil2.Contracts;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

public sealed partial class HostTests
{
    [PostgreSql19Fact]
    public Task T19SilentRegistryClosesSignalRAndCancelsBlockedQuery() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        using var http = host.GetTestClient();
        var client = await LoginSchoolAsync(http, "DEMO-A", db.IdA);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        await using var connection = OfficeRealtimePostgreSqlTests.Connect(host.GetTestServer(), client,
            CycleCodes.Collegial, Year);
        await connection.StartAsync(ct);
        var target = new OfficeWatch(OfficeScreen.StudentMovements);
        await using var stream = connection.StreamAsync<bool>("Watch", target, ct).GetAsyncEnumerator(ct);
        Assert.True(await stream.MoveNextAsync());
        Assert.False(stream.Current);

        await using var admin = new NpgsqlConnection(db.RegistryAdmin);
        await admin.OpenAsync(ct);
        await using var transaction = await admin.BeginTransactionAsync(ct);
        await using var block = new NpgsqlCommand("LOCK TABLE registry.tenants IN ACCESS EXCLUSIVE MODE",
            admin, transaction);
        await block.ExecuteNonQueryAsync(ct);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var next = stream.MoveNextAsync().AsTask();
        await using var probe = new NpgsqlCommand("""
            SELECT EXISTS (SELECT FROM pg_locks WHERE relation='registry.tenants'::regclass
                AND database=(SELECT oid FROM pg_database WHERE datname=current_database())
                AND NOT granted AND mode='AccessShareLock')
            """, admin, transaction);
        async Task WaitForBlockedReadAsync(bool expected)
        {
            using var probes = new PeriodicTimer(TimeSpan.FromMilliseconds(25));
            while ((bool)(await probe.ExecuteScalarAsync(deadline.Token))! != expected)
            {
                Assert.True(await probes.WaitForNextTickAsync(deadline.Token));
            }
        }
        await WaitForBlockedReadAsync(true);
        await Assert.ThrowsAsync<HubException>(() => next.WaitAsync(deadline.Token));
        await WaitForBlockedReadAsync(false);
        await transaction.RollbackAsync(ct);
        Assert.Equal(db.IdA, (await client.GetMeAsync()).School?.TenantId);
        await using var resumed = connection.StreamAsync<bool>("Watch", target, ct).GetAsyncEnumerator(ct);
        Assert.True(await resumed.MoveNextAsync());
        Assert.False(resumed.Current);
    });
}
