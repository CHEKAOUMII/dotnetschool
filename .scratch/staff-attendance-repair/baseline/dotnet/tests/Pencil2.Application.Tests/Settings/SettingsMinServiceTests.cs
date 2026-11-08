using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Tests.Auth;
using Xunit;

namespace Pencil2.Application.Tests.Settings;

public sealed class SettingsMinServiceTests
{
    private static readonly ActorContext Admin = new(1, "C", new HashSet<string> { Roles.Admin });

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public Task<string?> GetAsync(string key, CancellationToken ct = default)
        {
            Values.TryGetValue(key, out string? value);
            return Task.FromResult(value);
        }

        public Task SetAsync(string key, string value, CancellationToken ct = default)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData("30")]
    [InlineData("364")]
    [InlineData("3651")]
    [InlineData("5000")]
    [InlineData("abc")]
    [InlineData("")]
    public async Task SetRetentionOutOfRangeIsRefused(string value)
    {
        InMemorySettingsStore store = new();
        SettingsMinService service = new(store, new StubActorProvider(Admin));

        ApplicationValidationException ex = await Assert.ThrowsAsync<ApplicationValidationException>(() =>
            service.SetAsync(AllowedSettingsKeys.SystemLogsRetentionDays, value));

        Assert.Equal("SETTING_OUT_OF_RANGE", ex.Code);
    }

    [Theory]
    [InlineData("365")]
    [InlineData("730")]
    [InlineData("3650")]
    public async Task SetRetentionInRangeIsAccepted(string value)
    {
        InMemorySettingsStore store = new();
        SettingsMinService service = new(store, new StubActorProvider(Admin));

        await service.SetAsync(AllowedSettingsKeys.SystemLogsRetentionDays, value);

        Assert.Equal(value, store.Values[AllowedSettingsKeys.SystemLogsRetentionDays]);
    }
}
