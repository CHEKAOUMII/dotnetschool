using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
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

    [Fact]
    public async Task LevelAgePoliciesRequireWriteCapabilityAndValidJson()
    {
        InMemorySettingsStore store = new();
        var viewer = new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { Roles.Teacher });
        SettingsMinService denied = new(store, new StubActorProvider(viewer));
        await Assert.ThrowsAsync<AuthorizationException>(() =>
            denied.SetAsync(AllowedSettingsKeys.LevelAgePolicies, "{}"));

        SettingsMinService service = new(store, new StubActorProvider(Admin));
        await Assert.ThrowsAsync<ApplicationValidationException>(() =>
            service.SetAsync(AllowedSettingsKeys.LevelAgePolicies, "{"));

        string valid = $$"""
            {
              "{{CycleCodes.Collegial}}": {
                "riskGapYears": 2,
                "criticalGapYears": 3,
                "repetitionRiskCount": 2,
                "repetitionCriticalCount": 3,
                "currentLevelCriticalRepetitions": 2,
                "compulsorySchoolingMaxAge": 16,
                "expectedAgesByLevel": { "1AC": 12, "2AC": 13, "3AC": 14 }
              }
            }
            """;
        await service.SetAsync(AllowedSettingsKeys.LevelAgePolicies, valid);
        LevelAgePolicyService policies = new(service, new StubActorProvider(Admin));
        Assert.Equal(13, (await policies.GetForCycleAsync(CycleCodes.Collegial)).ExpectedAgesByLevel["2AC"]);
    }

    [Fact]
    public async Task PolicySaveRejectsInvalidThresholdAndResetUsesDefault()
    {
        InMemorySettingsStore store = new();
        SettingsMinService settings = new(store, new StubActorProvider(Admin));
        LevelAgePolicyService service = new(settings, new StubActorProvider(Admin));

        await Assert.ThrowsAsync<ApplicationValidationException>(() =>
            service.SaveForCycleAsync(CycleCodes.Collegial,
                LevelAgePolicy.Default with { CriticalGapYears = 2 }));

        await service.SaveForCycleAsync(CycleCodes.Collegial,
            LevelAgePolicy.Default with { RiskGapYears = 1 });
        await service.ResetForCycleAsync(CycleCodes.Collegial);
        Assert.Equal(LevelAgePolicy.Default.RiskGapYears,
            (await service.GetForCycleAsync(CycleCodes.Collegial)).RiskGapYears);
    }
}
