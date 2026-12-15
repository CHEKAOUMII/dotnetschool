// Wave-10 coordinator binding helpers for the per-operator MFA provider
// (feature 15): the exact, fail-closed composition points the
// coordinator wires into TenantHosting/Program.cs (see the wave-10
// agent-4 report for the precise lines). This file registers NOTHING
// and maps NOTHING by itself; it only constructs services and performs
// audited provider operations with the existing append-only platform
// audit sink. Policies deliberately NOT decided here (human/D08):
// production provider identity, durable operator credential store,
// enrollment/distribution/rotation/recovery/break-glass policy, and
// the approved assertion-freshness bound (the 5-minute default in
// PlatformDualControlService is a proposed operational parameter).
// No proof, password, TOTP secret/code or session token is ever
// written to an audit row by this file.
namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>
/// Fail-closed composition helpers binding an
/// <see cref="IPlatformOperatorMfaProvider"/> to the platform panel's
/// dual-control service. Absent or disabled provider/MFA refuses to
/// compose (no silent session-only fallback through this factory).
/// </summary>
public static class PlatformAdminMfaBindingExtensions
{
    /// <summary>
    /// Builds a provider-composed <see cref="PlatformDualControlService"/>
    /// (fresh-assertion approvals enforced). Throws when the provider is
    /// absent/disabled or the MFA service is absent/disabled — the
    /// coordinator must treat that as "feature off", never as a reason
    /// to compose the session-only constructor instead.
    /// </summary>
    public static PlatformDualControlService CreateDualControl(
        this IPlatformOperatorMfaProvider provider,
        PlatformAdminService admin,
        PlatformOperatorMfaService? mfa,
        IPlatformAdminAuditSink? auditSink,
        TimeProvider? clock,
        bool panelEnabled,
        IPlatformDualControlStore? store = null,
        PlatformDualControlOptions? options = null,
        TimeSpan? assertionMaxAge = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(admin);
        if (!provider.Enabled)
        {
            throw new InvalidOperationException(
                "Platform operator MFA provider is disabled; refusing to compose dual control without fresh per-operator MFA (fail closed).");
        }

        if (mfa is null || !mfa.Enabled)
        {
            throw new InvalidOperationException(
                "Platform operator MFA service is absent or disabled; refusing to compose dual control (fail closed).");
        }

        return new PlatformDualControlService(
            admin, mfa, store, auditSink, clock, panelEnabled, options, provider, assertionMaxAge);
    }

    /// <summary>
    /// Verifies a fresh factor proof for one operator and mints its
    /// assertion, auditing the outcome secret-free. Success is audited
    /// BEFORE the assertion is handed out: if the audit append fails,
    /// null is returned (fail closed — an unaudited step-up never
    /// reaches an approval). Failure is audited best-effort (the denial
    /// stands either way) and never records the claimed identity.
    /// </summary>
    public static async Task<PlatformOperatorMfaAssertion?> VerifyFreshAssertionAsync(
        this IPlatformOperatorMfaProvider provider,
        IPlatformAdminAuditSink? auditSink,
        Guid operatorId,
        string? totpCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);

        PlatformOperatorMfaAssertion? assertion = null;
        bool verified = operatorId != Guid.Empty
            && provider.TryVerifyOperatorFactor(operatorId, totpCode, out assertion)
            && assertion is not null;
        if (!verified)
        {
            await AuditQuietlyAsync(auditSink, new PlatformAdminAuditEvent(
                Guid.NewGuid(), Guid.Empty,
                PlatformAdminAuditActors.Unauthenticated,
                PlatformOperatorMfaAuditActions.StepUpDenied, "MFA step-up verification failed",
                PlatformAdminAuditOutcomes.Denied, "MfaVerificationFailed"), ct).ConfigureAwait(false);
            return null;
        }

        try
        {
            await AuditAsync(auditSink, new PlatformAdminAuditEvent(
                Guid.NewGuid(), Guid.Empty,
                PlatformAdminAuditActors.ForOperator(operatorId),
                PlatformOperatorMfaAuditActions.StepUpVerified, "MFA step-up verified",
                PlatformAdminAuditOutcomes.Authenticated), ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }

        return assertion;
    }

    /// <summary>
    /// Approves + executes a pending dual-control request in one audited
    /// step: verify the approver's fresh factor proof (bound to the
    /// approver alone), then call the assertion overload. A failed
    /// proof throws <see cref="PlatformDualControlDeniedException"/>
    /// with <see cref="PlatformDualControlDeniedException.AssertionVerificationFailedCode"/>
    /// and executes nothing; every other denial keeps the dual-control
    /// service's own codes (self-approval, stale, not-current, ...).
    /// This is the call the coordinator's approve endpoint should make
    /// once it accepts a factor proof alongside the session header.
    /// </summary>
    public static async Task<PlatformSubscriptionMutationResult> ApproveWithFreshFactorAsync(
        this PlatformDualControlService dualControl,
        IPlatformOperatorMfaProvider provider,
        IPlatformAdminAuditSink? auditSink,
        Guid approverOperatorId,
        string? sessionToken,
        string? totpCode,
        Guid tenantId,
        Guid operationId,
        string approvalReason,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dualControl);
        ArgumentNullException.ThrowIfNull(provider);

        PlatformOperatorMfaAssertion? assertion =
            await provider.VerifyFreshAssertionAsync(auditSink, approverOperatorId, totpCode, ct)
                .ConfigureAwait(false);
        if (assertion is null)
        {
            throw new PlatformDualControlDeniedException(
                PlatformDualControlDeniedException.AssertionVerificationFailedCode, "subscription.approve");
        }

        return await dualControl.ApproveAndExecuteAsync(
                approverOperatorId, sessionToken, assertion, tenantId, operationId, approvalReason, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Revokes ONE operator's MFA factor immediately (its live session
    /// dies and further proofs/logins fail closed; other operators are
    /// untouched) and audits the revocation secret-free. Revocation runs
    /// BEFORE the audit append: a broken sink must never keep a revoked
    /// factor alive, so an audit failure propagates with the revocation
    /// already effective (callers must treat it as "revoked, unaudited"
    /// and alarm, not retry blindly).
    /// </summary>
    public static async Task RevokeOperatorFactorAsync(
        this IPlatformOperatorMfaProvider provider,
        PlatformOperatorMfaService? mfa,
        IPlatformAdminAuditSink? auditSink,
        Guid revokingOperatorId,
        Guid revokedOperatorId,
        string reason,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (revokingOperatorId == Guid.Empty)
        {
            throw new ArgumentException("Revoking operator id must not be empty.", nameof(revokingOperatorId));
        }

        if (revokedOperatorId == Guid.Empty)
        {
            throw new ArgumentException("Revoked operator id must not be empty.", nameof(revokedOperatorId));
        }

        ValidateReason(reason);

        provider.RevokeOperatorFactor(revokedOperatorId);
        mfa?.RevokeOperatorFactor(revokedOperatorId);

        if (auditSink is not null)
        {
            string auditReason = $"platform operator factor revoked: {reason.Trim()} for {revokedOperatorId:D}";
            if (auditReason.Length > 500)
            {
                auditReason = $"platform operator factor revoked for {revokedOperatorId:D}";
            }

            await auditSink.AppendAsync(new PlatformAdminAuditEvent(
                Guid.NewGuid(), Guid.Empty,
                PlatformAdminAuditActors.ForOperator(revokingOperatorId),
                PlatformOperatorMfaAuditActions.FactorRevoked, auditReason,
                PlatformAdminAuditOutcomes.Applied), ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Synthetic-seam enrollment with a secret-free audit row (actor =
    /// enrolling operator; the material itself — password hash, TOTP
    /// secret — is never written to the audit). Production enrollment
    /// policy remains a human decision; this helper exists so labs and
    /// the coordinator's future provisioning command share one audited
    /// path. Returns the provider's enrollment verdict.
    /// </summary>
    public static async Task<bool> EnrollOperatorAsync(
        this IPlatformOperatorMfaProvider provider,
        IPlatformAdminAuditSink? auditSink,
        Guid enrollingOperatorId,
        PlatformOperatorCredentialMaterial material,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(material);

        bool enrolled = provider.TryEnrollOperator(material);
        if (enrolled)
        {
            await AuditQuietlyAsync(auditSink, new PlatformAdminAuditEvent(
                Guid.NewGuid(), Guid.Empty,
                PlatformAdminAuditActors.ForOperator(enrollingOperatorId),
                PlatformOperatorMfaAuditActions.FactorEnrolled,
                $"platform operator factor enrolled for {material.OperatorId:D}",
                PlatformAdminAuditOutcomes.Applied), ct).ConfigureAwait(false);
        }

        return enrolled;
    }

    /// <summary>
    /// Freshness predicate for a minted assertion (age within
    /// <paramref name="maxAge"/>, bound to <paramref name="operatorId"/>).
    /// Currency/revocation is the provider's judgement
    /// (<see cref="IPlatformOperatorMfaProvider.IsAssertionCurrent"/>);
    /// callers enforcing approvals should require both.
    /// </summary>
    public static bool IsFreshAssertion(
        PlatformOperatorMfaAssertion? assertion, Guid operatorId, DateTimeOffset nowUtc, TimeSpan maxAge)
    {
        if (assertion is null || operatorId == Guid.Empty || maxAge <= TimeSpan.Zero
            || assertion.OperatorId != operatorId)
        {
            return false;
        }

        TimeSpan age = nowUtc.ToUniversalTime() - assertion.VerifiedAtUtc.ToUniversalTime();
        return age >= TimeSpan.Zero && age <= maxAge;
    }

    private static void ValidateReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500 || reason.Any(char.IsControl))
        {
            throw new ArgumentException(
                "Reason must be non-empty, at most 500 characters, and contain no control characters.", nameof(reason));
        }
    }

    private static Task AuditAsync(IPlatformAdminAuditSink? sink, PlatformAdminAuditEvent auditEvent, CancellationToken ct) =>
        sink?.AppendAsync(auditEvent, ct) ?? Task.CompletedTask;

    private static async Task AuditQuietlyAsync(
        IPlatformAdminAuditSink? sink, PlatformAdminAuditEvent auditEvent, CancellationToken ct)
    {
        try
        {
            await AuditAsync(sink, auditEvent, ct).ConfigureAwait(false);
        }
        catch
        {
            // The outcome being audited (a denial, or a synthetic-seam
            // enrollment already performed) stands; a broken sink must
            // not widen access here.
        }
    }
}
