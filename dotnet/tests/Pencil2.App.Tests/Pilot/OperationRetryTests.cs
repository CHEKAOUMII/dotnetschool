using System.Net.Http;
using Pencil2.App.Services;
using Xunit;

namespace Pencil2.App.Tests.Pilot;

public sealed class OperationRetryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutomaticRetryStopsWhenSessionIsResetOrPayloadChanges(bool reset)
    {
        var runner = new PilotIdempotentOperationRunner(retryDelay: TimeSpan.Zero);
        const string route = "synthetic.save";
        int[] payload = [1];
        int calls = 0;
        string? original = null;
        await Assert.ThrowsAsync<HttpRequestException>(() => runner.ExecuteAsync<int[], bool>(
            route, "cycle", "year", payload, (id, _) =>
            {
                original = id;
                calls++;
                if (reset)
                {
                    runner.ResetSession();
                }
                else
                {
                    payload[0] = 2;
                }

                throw new HttpRequestException("Synthetic response loss");
            }));

        Assert.Equal(1, calls);
        Assert.Equal(reset ? null : original, runner.PeekPendingOperationId(route));
        payload[0] = 1;
        string retry = await runner.ExecuteAsync(route, "cycle", "year", payload, (id, _) => Task.FromResult(id));
        Assert.Equal(!reset, retry == original);
    }
}
