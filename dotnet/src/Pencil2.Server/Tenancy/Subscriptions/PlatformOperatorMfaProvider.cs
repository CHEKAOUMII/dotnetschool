// Wave-10 per-operator MFA provider contract + SYNTHETIC local
// implementation (feature 15 completion, seam only): a proof is verified
// for exactly one platform-operator identity, a factor can be revoked for
// that operator alone (effective immediately, generation bumped), and a
// successful verification mints a secret-free assertion
// {OperatorId, VerifiedAtUtc, FactorGeneration} that the dual-control
// service can require to be current and fresh before a SECOND operator
// approves. Enrollment here is the synthetic seam only: real enrollment
// (identity proofing, secret distribution/rotation, recovery,
// break-glass), the production provider choice (authenticator TOTP vs
// IdP vs WebAuthn/hardware keys) and the durable operator credential
// store are explicit human/D08 decisions that this file does NOT make.
// The synthetic implementation is in-memory, lab/test-only, is
// registered NOWHERE, and takes its (synthetic) secrets from the caller
// at enrollment time — no secret is written in code, returned, audited
// or logged. Absence/disablement of a provider fails closed at the
// binding layer (PlatformAdminMfaBindingExtensions): without a live
// provider no fresh assertion can be minted and dual-control approvals
// through a provider-composed service are denied.
namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>
/// Secret-free proof that one specific operator freshly verified their
/// MFA factor. Carries no code, token or secret; <see cref="FactorGeneration"/>
/// ties it to the enrollment generation current at verification time, so
/// revoking/re-enrolling the factor invalidates earlier assertions.
/// </summary>
public sealed record PlatformOperatorMfaAssertion(
    Guid OperatorId,
    DateTimeOffset VerifiedAtUtc,
    long FactorGeneration);

/// <summary>Stable audit action names for provider events (wave-10, secret-free).</summary>
public static class PlatformOperatorMfaAuditActions
{
    public const string StepUpVerified = "platform.mfa.stepup_verified";
    public const string StepUpDenied = "platform.mfa.stepup_denied";
    public const string FactorRevoked = "platform.mfa.factor_revoked";
    public const string FactorEnrolled = "platform.mfa.factor_enrolled";
}

/// <summary>
/// Per-operator MFA provider contract. Every method is bound to the one
/// operator identity it is given: a proof minted for operator A must
/// never verify for operator B, and revoking A's factor must never
/// affect B. The proof shape is the synthetic implementation's TOTP
/// code; a production implementation would accept its own proof shape
/// (IdP/WebAuthn assertion) behind this same per-operator contract —
/// that choice is a human decision, not made here.
/// </summary>
public interface IPlatformOperatorMfaProvider
{
    /// <summary>True only when the coordinator enabled this provider.</summary>
    bool Enabled { get; }

    /// <summary>
    /// Verifies a fresh factor proof for <paramref name="operatorId"/>
    /// alone and, on success only, mints a secret-free assertion.
    /// A proof already spent (replay), outside the verifier window,
    /// presented for a different operator, or presented after that
    /// operator's factor was revoked is rejected.
    /// </summary>
    bool TryVerifyOperatorFactor(Guid operatorId, string? totpCode, out PlatformOperatorMfaAssertion? assertion);

    /// <summary>
    /// Enrollment seam. The shipped implementation is synthetic-only
    /// (registers caller-supplied synthetic material and clears any
    /// revocation with a new generation); production enrollment policy
    /// is an open human decision.
    /// </summary>
    bool TryEnrollOperator(PlatformOperatorCredentialMaterial material);

    /// <summary>Immediately revokes one operator's factor (and its live MFA session).</summary>
    void RevokeOperatorFactor(Guid operatorId);

    /// <summary>True when this operator's factor is currently revoked.</summary>
    bool IsOperatorFactorRevoked(Guid operatorId);

    /// <summary>
    /// True when <paramref name="assertion"/> is still current: provider
    /// enabled, operator known and not revoked, and the assertion's
    /// factor generation is still the enrollment generation. Freshness
    /// (age) is judged by the caller against its own proposed bound.
    /// </summary>
    bool IsAssertionCurrent(PlatformOperatorMfaAssertion? assertion);
}

/// <summary>
/// SYNTHETIC local provider for labs/tests only — never a production
/// secret store and registered nowhere by default. Delegates all
/// cryptographic verification to the existing wave-8/9
/// <see cref="PlatformOperatorMfaService"/> (PBKDF2 password login,
/// RFC 6238 TOTP ±1 step, one shared monotonic accepted-step replay
/// state per operator, per-operator attempt window), so a code spent
/// on login cannot be spent again as a factor proof and vice versa.
/// Enrollment material is supplied by the caller (tests inject
/// synthetic secrets; nothing is hardcoded, logged or audited here).
/// </summary>
public sealed class SyntheticPlatformOperatorMfaProvider : IPlatformOperatorMfaProvider
{
    private readonly InMemoryPlatformOperatorCredentialStore _store;
    private readonly PlatformOperatorMfaService _mfa;
    private readonly TimeProvider _clock;

    /// <summary>Creates the provider together with its wrapped MFA service.</summary>
    public SyntheticPlatformOperatorMfaProvider(
        InMemoryPlatformOperatorCredentialStore store,
        TimeProvider? clock,
        PlatformOperatorMfaOptions? options)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _clock = clock ?? TimeProvider.System;
        _mfa = new PlatformOperatorMfaService(store, _clock, options ?? new PlatformOperatorMfaOptions());
    }

    /// <summary>Wraps an MFA service the coordinator already composed (e.g. for the panel).</summary>
    public SyntheticPlatformOperatorMfaProvider(
        InMemoryPlatformOperatorCredentialStore store,
        PlatformOperatorMfaService mfa,
        TimeProvider? clock)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(mfa);
        _store = store;
        _mfa = mfa;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The wrapped per-operator MFA service (real login/session path).</summary>
    public PlatformOperatorMfaService MfaService => _mfa;

    public bool Enabled => _mfa.Enabled;

    public bool TryVerifyOperatorFactor(Guid operatorId, string? totpCode, out PlatformOperatorMfaAssertion? assertion)
    {
        assertion = null;
        if (operatorId == Guid.Empty || !_mfa.TryVerifyTotpFactor(operatorId, totpCode, out long generation))
        {
            return false;
        }

        assertion = new PlatformOperatorMfaAssertion(operatorId, _clock.GetUtcNow(), generation);
        return true;
    }

    public bool TryEnrollOperator(PlatformOperatorCredentialMaterial material)
    {
        ArgumentNullException.ThrowIfNull(material);
        if (material.OperatorId == Guid.Empty
            || string.IsNullOrWhiteSpace(material.Username) || material.Username.Length > 128
            || material.Username.Trim() != material.Username)
        {
            return false;
        }

        // Synthetic seam: register the caller-supplied material for this
        // operator alone and clear any revocation under a new generation
        // (older assertions stop being current). Material well-formedness
        // is still enforced fail-closed at verification time.
        _store.Add(material);
        _mfa.ClearOperatorFactorRevocation(material.OperatorId);
        return true;
    }

    public void RevokeOperatorFactor(Guid operatorId) => _mfa.RevokeOperatorFactor(operatorId);

    public bool IsOperatorFactorRevoked(Guid operatorId) => _mfa.IsOperatorFactorRevoked(operatorId);

    public bool IsAssertionCurrent(PlatformOperatorMfaAssertion? assertion) =>
        Enabled
        && assertion is not null
        && assertion.OperatorId != Guid.Empty
        && assertion.FactorGeneration > 0
        && !_mfa.IsOperatorFactorRevoked(assertion.OperatorId)
        && _mfa.GetOperatorFactorGeneration(assertion.OperatorId) == assertion.FactorGeneration;
}
