using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Application.Tests.Settings;

public sealed class SettingsMinServiceTests
{
    private static readonly ActorContext Admin = new(1, "C", new HashSet<string> { Roles.Directeur });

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
        var specialiste = new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { Roles.Specialiste });
        SettingsMinService denied = new(store, new StubActorProvider(specialiste));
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

    [Fact]
    public async Task PersistedLevelKeyCasingIsResolvedForCanonicalEvaluation()
    {
        InMemorySettingsStore store = new();
        SettingsMinService settings = new(store, new StubActorProvider(Admin));
        LevelAgePolicyService policies = new(settings, new StubActorProvider(Admin));
        string persisted = $$"""
            {
              "{{CycleCodes.Collegial}}": {
                "riskGapYears": 2,
                "criticalGapYears": 3,
                "repetitionRiskCount": 2,
                "repetitionCriticalCount": 3,
                "currentLevelCriticalRepetitions": 2,
                "compulsorySchoolingMaxAge": 16,
                "expectedAgesByLevel": { "1ac": 12, "2Ac": 13, "3AC": 14 }
              }
            }
            """;

        await settings.SetAsync(AllowedSettingsKeys.LevelAgePolicies, persisted);
        LevelAgePolicy loaded = await policies.GetForCycleAsync(CycleCodes.Collegial);
        Assert.True(loaded.TryGetExpectedAge("1AC", out int expectedAge));
        Assert.Equal(12, expectedAge);
        StudentAgeEvaluation evaluation = StudentAgeRiskEvaluator.Evaluate(
            StudentStatus.Active,
            new DateOnly(2009, 1, 1),
            new DateOnly(2024, 12, 31),
            "1AC",
            [],
            true,
            loaded,
            "2024/2025");
        Assert.Equal(12, evaluation.ExpectedAge);
        Assert.Equal(RiskLevel.Critical, evaluation.FinalRiskLevel);
    }

    [Fact]
    public async Task TypedMixedCasePolicySaveNormalizesKeysAndStillEvaluates()
    {
        InMemorySettingsStore store = new();
        StubActorProvider actor = new(Admin);
        SettingsMinService settings = new(store, actor);
        LevelAgePolicyService policies = new(settings, actor);
        var expectedAges = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["1aC"] = 12,
            ["2ac"] = 13,
            ["3Ac"] = 14,
        };

        await policies.SaveForCycleAsync(
            CycleCodes.Collegial,
            LevelAgePolicy.Default with { ExpectedAgesByLevel = expectedAges });

        LevelAgePolicy loaded = await policies.GetForCycleAsync(CycleCodes.Collegial);
        Assert.Equal(12, loaded.ExpectedAgesByLevel["1AC"]);
        StudentAgeEvaluation evaluation = StudentAgeRiskEvaluator.Evaluate(
            StudentStatus.Active, null, new DateOnly(2024, 12, 31), "1AC",
            [], true, loaded, "2024/2025");
        Assert.Equal(12, evaluation.ExpectedAge);
        Assert.Contains("\"1AC\":12",
            store.Values[AllowedSettingsKeys.LevelAgePolicies], StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreviouslySavedConflictingAliasKeepsTheCanonicalAge()
    {
        InMemorySettingsStore store = new();
        StubActorProvider actor = new(Admin);
        SettingsMinService settings = new(store, actor);
        LevelAgePolicyService policies = new(settings, actor);
        string persisted = $$"""
            {
              "{{CycleCodes.Collegial}}": {
                "expectedAgesByLevel": { "1ac": 12, "1AC": 14 }
              }
            }
            """;
        await store.SetAsync(AllowedSettingsKeys.LevelAgePolicies, persisted);

        LevelAgePolicy loaded = await policies.GetForCycleAsync(CycleCodes.Collegial);

        Assert.Equal(14, loaded.ExpectedAgesByLevel["1AC"]);
        Assert.Single(loaded.ExpectedAgesByLevel);
    }
}
