using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.Data;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;

namespace Pencil2.Application.SettingsMin;

public static class LevelAgePolicyValidator
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    public static IReadOnlyDictionary<string, LevelAgePolicy> ParseAndValidate(string json)
    {
        Dictionary<string, LevelAgePolicy> policies;
        try
        {
            policies = JsonSerializer.Deserialize<Dictionary<string, LevelAgePolicy>>(json, JsonOptions)
                ?? throw new JsonException("The policies object is null.");
        }
        catch (JsonException)
        {
            throw new ApplicationValidationException("إعدادات الأعمار غير صالحة.", "LEVEL_AGE_POLICY_INVALID_JSON");
        }

        if (policies.Count == 0)
        {
            throw new ApplicationValidationException("يجب تحديد سياسة عمر واحدة على الأقل.", "LEVEL_AGE_POLICY_EMPTY");
        }

        foreach ((string cycle, LevelAgePolicy policy) in policies)
        {
            if (!CycleCodes.IsKnown(cycle) || policy is null)
            {
                throw Invalid($"السلك غير صالح: {cycle}");
            }

            Validate(policy);
        }

        return policies;
    }

    public static void Validate(LevelAgePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.ExpectedAgesByLevel is null
            || policy.ExpectedAgesByLevel.Count == 0
            || policy.ExpectedAgesByLevel.Any(pair =>
                !LevelAgePolicy.DefaultExpectedAges.ContainsKey(pair.Key)
                || pair.Value is < 5 or > 25))
        {
            throw Invalid("يجب أن تتضمن السياسة مستويات معيارية معروفة وأعماراً بين 5 و25.");
        }

        if (policy.CompulsorySchoolingMaxAge is < 14 or > 18
            || policy.RiskGapYears < 1
            || policy.CriticalGapYears <= policy.RiskGapYears
            || policy.RepetitionRiskCount < 1
            || policy.RepetitionCriticalCount <= policy.RepetitionRiskCount
            || policy.CurrentLevelCriticalRepetitions < 2)
        {
            throw Invalid("عتبات سياسة العمر أو التكرار غير صالحة.");
        }
    }

    private static ApplicationValidationException Invalid(string message) =>
        new(message, "LEVEL_AGE_POLICY_INVALID");
}

public sealed class LevelAgePolicyService
{
    private readonly SettingsMinService _settings;
    private readonly IActorProvider _actor;
    private readonly IUnitOfWork? _unitOfWork;

    public LevelAgePolicyService(
        SettingsMinService settings, IActorProvider actor, IUnitOfWork? unitOfWork = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(actor);
        _settings = settings;
        _actor = actor;
        _unitOfWork = unitOfWork;
    }

    [ReadOnlyOperation]
    public async Task<LevelAgePolicy> GetForCycleAsync(
        string cycleCode, CancellationToken ct = default)
    {
        string? raw = await _settings.GetAsync(AllowedSettingsKeys.LevelAgePolicies, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return LevelAgePolicy.Default;
        }

        IReadOnlyDictionary<string, LevelAgePolicy> policies = LevelAgePolicyValidator.ParseAndValidate(raw);
        return policies.TryGetValue(cycleCode, out LevelAgePolicy? policy) ? policy : LevelAgePolicy.Default;
    }

    public async Task SaveForCycleAsync(
        string cycleCode, LevelAgePolicy policy, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.SchoolSettingsWrite);
        LevelAgePolicyValidator.Validate(policy);
        if (!CycleCodes.IsKnown(cycleCode))
        {
            throw new ApplicationValidationException("السلك غير صالح.", "LEVEL_AGE_POLICY_INVALID");
        }

        Task SaveInTransactionAsync(CancellationToken token) =>
            SavePolicyAsync(cycleCode, policy, token);
        await (_unitOfWork is null
            ? SaveInTransactionAsync(ct)
            : _unitOfWork.ExecuteAsync(SaveInTransactionAsync, ct)).ConfigureAwait(false);
    }

    public Task ResetForCycleAsync(string cycleCode, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.SchoolSettingsWrite);
        return SaveForCycleAsync(cycleCode, LevelAgePolicy.Default, ct);
    }

    private async Task SavePolicyAsync(string cycleCode, LevelAgePolicy policy, CancellationToken ct)
    {
        Dictionary<string, LevelAgePolicy> policies = await ReadWritablePoliciesAsync(ct).ConfigureAwait(false);
        policies[cycleCode] = policy;
        await _settings.SetAsync(
            AllowedSettingsKeys.LevelAgePolicies,
            JsonSerializer.Serialize(policies, LevelAgePolicyValidator.JsonOptions),
            ct).ConfigureAwait(false);
    }

    private async Task<Dictionary<string, LevelAgePolicy>> ReadWritablePoliciesAsync(CancellationToken ct)
    {
        string? raw = await _settings.GetAsync(AllowedSettingsKeys.LevelAgePolicies, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new Dictionary<string, LevelAgePolicy>(StringComparer.Ordinal);
        }

        return new Dictionary<string, LevelAgePolicy>(
            LevelAgePolicyValidator.ParseAndValidate(raw), StringComparer.Ordinal);
    }
}
