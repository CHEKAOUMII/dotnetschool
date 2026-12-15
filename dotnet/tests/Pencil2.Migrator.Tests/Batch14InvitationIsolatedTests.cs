using System.Collections.Concurrent;
using System.Reflection;
using Pencil2.Migrator.Schools.Invitations;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Isolated, not activated: pure batch 14 invitation tests (spec §5.1,
/// parallel-acceptance P14-I01–I06). No database, no account creation and no
/// secret values: tokens are generated in memory and only fingerprints persist.
/// </summary>
public sealed class Batch14InvitationIsolatedTests
{
    private static readonly Guid TenantA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid TenantB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);
    private const string Delegator = "delegator-ref";
    private const string Purpose = "first-director-activation";

    [Fact]
    public void GeneratedTokenIs256BitsAndOnlyItsFingerprintIsStored()
    {
        var service = new IsolatedInvitationStateService();
        IsolatedInvitationIssuance issuance = service.Issue(
            TenantA, "DEMO-INVITE", "Demo Invite School", Delegator, Purpose, Now);
        string token = issuance.PlaintextToken;

        Assert.True(IsolatedInvitationTokenFingerprint.TryDecodeTokenText(token, out byte[]? bytes));
        Assert.Equal(32, bytes!.Length);
        Assert.Equal(43, token.Length);
        Assert.True(IsolatedInvitationTokenFingerprint.IsStoredFingerprint(issuance.Invitation.TokenFingerprintHex));
        Assert.Equal(64, issuance.Invitation.TokenFingerprintHex.Length);
        Assert.True(issuance.Invitation.MatchesCandidateToken(token));
        Assert.Equal(Now.AddHours(24), issuance.Invitation.ExpiresAtUtc);

        // No stored string property of the record may hold the plaintext token.
        foreach (PropertyInfo property in typeof(IsolatedInvitationRecord).GetProperties())
        {
            if (property.PropertyType == typeof(string)
                && property.GetValue(issuance.Invitation) is string value)
            {
                Assert.NotEqual(token, value);
            }
        }

        Assert.DoesNotContain(token, issuance.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(token, issuance.Invitation.ToString(), StringComparison.Ordinal);
        Assert.Contains("<redacted>", issuance.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void StoredFingerprintValidationRejectsPlaintextTokenStorage()
    {
        byte[] tokenBytes = IsolatedInvitationTokenFingerprint.GenerateTokenBytes();
        string tokenText = IsolatedInvitationTokenFingerprint.EncodeTokenText(tokenBytes);

        Assert.Throws<ArgumentException>(
            () => IsolatedInvitationTokenFingerprint.RequireStoredFingerprint(tokenText));
        Assert.Throws<ArgumentException>(
            () => new IsolatedInvitationRecord(
                Guid.NewGuid(), TenantA, "DEMO-INVITE", "Demo Invite School",
                Delegator, Purpose, tokenText, Now, Now.AddHours(24)));
        Assert.Throws<ArgumentException>(
            () => IsolatedInvitationTokenFingerprint.RequireStoredFingerprint("abc123"));
        Assert.Throws<ArgumentException>(
            () => IsolatedInvitationTokenFingerprint.EncodeTokenText(new byte[31]));
        Assert.False(IsolatedInvitationTokenFingerprint.IsStoredFingerprint(tokenText));
    }

    [Fact]
    public void TwoIssuancesNeverProduceTheSameTokenOrFingerprint()
    {
        var service = new IsolatedInvitationStateService();
        IsolatedInvitationIssuance first = IssueFor(service, TenantA, Now);
        IsolatedInvitationIssuance second = IssueFor(service, TenantA, Now.AddMinutes(1));

        Assert.NotEqual(first.PlaintextToken, second.PlaintextToken);
        Assert.NotEqual(first.Invitation.TokenFingerprintHex, second.Invitation.TokenFingerprintHex);
    }

    [Fact]
    public void InvitationExpiresExactlyAfter24HoursOnTheInjectedClock()
    {
        var service = new IsolatedInvitationStateService();
        IsolatedInvitationIssuance issuance = IssueFor(service, TenantA, Now);
        string token = issuance.PlaintextToken;

        Assert.True(service.TryPreview(TenantA, token, Now.AddHours(24).AddMilliseconds(-1)).IsValid);
        Assert.False(service.TryPreview(TenantA, token, Now.AddHours(24)).IsValid);
        Assert.Equal(
            IsolatedInvitationReserveOutcome.Rejected,
            service.TryReserve(TenantA, token, "op-late", Now.AddHours(24)));
        Assert.Equal(
            IsolatedInvitationStatus.Expired,
            issuance.Invitation.GetEffectiveStatusAt(Now.AddHours(24)));
    }

    [Fact]
    public void UnknownExpiredRevokedAndConsumedTokensAreUniformlyRejected()
    {
        var service = new IsolatedInvitationStateService();
        IsolatedInvitationIssuance issuance = IssueFor(service, TenantA, Now);
        string token = issuance.PlaintextToken;
        string unknownToken = IsolatedInvitationTokenFingerprint.EncodeTokenText(
            IsolatedInvitationTokenFingerprint.GenerateTokenBytes());

        IsolatedInvitationPreviewResult unknown = service.TryPreview(TenantA, unknownToken, Now);
        IsolatedInvitationPreviewResult expired = service.TryPreview(TenantA, token, Now.AddHours(25));
        Assert.Equal(IsolatedInvitationPreviewResult.Invalid, unknown);
        Assert.Equal(IsolatedInvitationPreviewResult.Invalid, expired);

        Assert.Equal(
            IsolatedInvitationRevokeOutcome.Revoked,
            service.Revoke(TenantA, Now.AddMinutes(1)));
        Assert.Equal(
            IsolatedInvitationPreviewResult.Invalid,
            service.TryPreview(TenantA, token, Now.AddMinutes(2)));

        IsolatedInvitationIssuance second = IssueFor(service, TenantA, Now.AddMinutes(3));
        Assert.Equal(
            IsolatedInvitationReserveOutcome.Reserved,
            service.TryReserve(TenantA, second.PlaintextToken, "op-consume", Now.AddMinutes(4)));
        Assert.Equal(
            IsolatedInvitationConsumeOutcome.Consumed,
            service.ConfirmAccountCreatedAndConsume(
                TenantA, second.PlaintextToken, "op-consume", "trace-1", Now.AddMinutes(5)));
        Assert.Equal(
            IsolatedInvitationPreviewResult.Invalid,
            service.TryPreview(TenantA, second.PlaintextToken, Now.AddMinutes(6)));
        Assert.Equal(
            IsolatedInvitationReserveOutcome.Rejected,
            service.TryReserve(TenantA, second.PlaintextToken, "op-again", Now.AddMinutes(7)));
    }

    [Fact]
    public void ReissueImmediatelyInvalidatesThePreviousToken()
    {
        var service = new IsolatedInvitationStateService();
        IsolatedInvitationIssuance first = IssueFor(service, TenantA, Now);
        IsolatedInvitationIssuance second = IssueFor(service, TenantA, Now.AddMinutes(1));

        Assert.Equal(
            IsolatedInvitationStatus.Superseded,
            service.GetSnapshot(first.Invitation.InvitationId)!.Status);
        Assert.False(service.TryPreview(TenantA, first.PlaintextToken, Now.AddMinutes(2)).IsValid);
        Assert.Equal(
            IsolatedInvitationReserveOutcome.Rejected,
            service.TryReserve(TenantA, first.PlaintextToken, "op-old", Now.AddMinutes(2)));
        Assert.True(service.TryPreview(TenantA, second.PlaintextToken, Now.AddMinutes(2)).IsValid);
    }

    [Fact]
    public void PreviewShowsOnlyTheTargetSchoolAndReservesNothing()
    {
        var service = new IsolatedInvitationStateService();
        IsolatedInvitationIssuance issuance = IssueFor(service, TenantA, Now);

        IsolatedInvitationPreviewResult result = service.TryPreview(
            TenantA, issuance.PlaintextToken, Now.AddMinutes(1));

        Assert.True(result.IsValid);
        Assert.Equal("DEMO-INVITE", result.Preview!.SchoolCode);
        Assert.Equal("Demo Invite School", result.Preview.SchoolDisplayName);
        Assert.Equal(TenantA, result.Preview.TenantId);

        IsolatedInvitationRecord snapshot = service.GetCurrentSnapshot(TenantA)!;
        Assert.Equal(IsolatedInvitationStatus.Issued, snapshot.Status);
        Assert.Null(snapshot.ReservationOperationId);
        Assert.Null(snapshot.ConsumedOperationId);
    }

    [Fact]
    public void TokenIssuedForAnotherSchoolIsRejectedWithoutTouchingTheOwner()
    {
        var service = new IsolatedInvitationStateService();
        IsolatedInvitationIssuance issuance = IssueFor(service, TenantA, Now);

        Assert.False(service.TryPreview(TenantB, issuance.PlaintextToken, Now.AddMinutes(1)).IsValid);
        Assert.Equal(
            IsolatedInvitationReserveOutcome.Rejected,
            service.TryReserve(TenantB, issuance.PlaintextToken, "op-b", Now.AddMinutes(1)));
        Assert.Equal(
            IsolatedInvitationStatus.Issued,
            service.GetCurrentSnapshot(TenantA)!.Status);
        Assert.True(service.TryPreview(TenantA, issuance.PlaintextToken, Now.AddMinutes(2)).IsValid);
    }

    [Fact]
    public void ConcurrentReservationsWithDifferentOperationsHaveExactlyOneWinner()
    {
        var service = new IsolatedInvitationStateService();
        IsolatedInvitationIssuance issuance = IssueFor(service, TenantA, Now);
        var outcomes = new ConcurrentBag<IsolatedInvitationReserveOutcome>();

        Parallel.For(0, 32, index =>
        {
            outcomes.Add(service.TryReserve(
                TenantA, issuance.PlaintextToken, $"op-{index}", Now.AddMinutes(1)));
        });

        Assert.Equal(1, outcomes.Count(outcome => outcome == IsolatedInvitationReserveOutcome.Reserved));
        Assert.Equal(31, outcomes.Count(outcome => outcome == IsolatedInvitationReserveOutcome.Rejected));
        Assert.Equal(
            IsolatedInvitationStatus.Reserved,
            service.GetCurrentSnapshot(TenantA)!.Status);
    }

    [Fact]
    public void ResumeWithSameOperationAfterInterruptionCreatesNoSecondAccount()
    {
        var service = new IsolatedInvitationStateService();
        IsolatedInvitationIssuance issuance = IssueFor(service, TenantA, Now);
        int simulatedAccountsCreated = 0;
        string simulatedTrace = "trace-created-once";

        IsolatedInvitationReserveOutcome first = service.TryReserve(
            TenantA, issuance.PlaintextToken, "op-resume", Now.AddMinutes(1));
        if (first == IsolatedInvitationReserveOutcome.Reserved)
        {
            simulatedAccountsCreated++;
        }

        // Simulated interruption: the same operation resumes and must not recount.
        IsolatedInvitationReserveOutcome resumed = service.TryReserve(
            TenantA, issuance.PlaintextToken, "op-resume", Now.AddMinutes(2));
        Assert.Equal(IsolatedInvitationReserveOutcome.AlreadyReservedBySameOperation, resumed);
        Assert.Equal(1, simulatedAccountsCreated);

        Assert.Equal(
            IsolatedInvitationConsumeOutcome.Consumed,
            service.ConfirmAccountCreatedAndConsume(
                TenantA, issuance.PlaintextToken, "op-resume", simulatedTrace, Now.AddMinutes(3)));
        Assert.Equal(
            IsolatedInvitationConsumeOutcome.AlreadyConsumedBySameOperation,
            service.ConfirmAccountCreatedAndConsume(
                TenantA, issuance.PlaintextToken, "op-resume", simulatedTrace, Now.AddMinutes(4)));
        Assert.Equal(1, simulatedAccountsCreated);
    }

    [Fact]
    public void DifferentOperationAfterInterruptionIsRejectedAndReservationStands()
    {
        var service = new IsolatedInvitationStateService();
        IsolatedInvitationIssuance issuance = IssueFor(service, TenantA, Now);

        Assert.Equal(
            IsolatedInvitationReserveOutcome.Reserved,
            service.TryReserve(TenantA, issuance.PlaintextToken, "op-first", Now.AddMinutes(1)));
        Assert.Equal(
            IsolatedInvitationReserveOutcome.Rejected,
            service.TryReserve(TenantA, issuance.PlaintextToken, "op-other", Now.AddMinutes(2)));

        IsolatedInvitationRecord snapshot = service.GetCurrentSnapshot(TenantA)!;
        Assert.Equal("op-first", snapshot.ReservationOperationId);
        Assert.Equal(Now.AddMinutes(1), snapshot.ReservedAtUtc);
        Assert.Equal(
            IsolatedInvitationConsumeOutcome.Consumed,
            service.ConfirmAccountCreatedAndConsume(
                TenantA, issuance.PlaintextToken, "op-first", "trace-first", Now.AddMinutes(3)));
    }

    [Fact]
    public void ConsumeRequiresTheReservingOperationAndTheAccountTrace()
    {
        var service = new IsolatedInvitationStateService();
        IsolatedInvitationIssuance issuance = IssueFor(service, TenantA, Now);
        service.TryReserve(TenantA, issuance.PlaintextToken, "op-reserve", Now.AddMinutes(1));

        Assert.Equal(
            IsolatedInvitationConsumeOutcome.Rejected,
            service.ConfirmAccountCreatedAndConsume(
                TenantA, issuance.PlaintextToken, "op-other", "trace-1", Now.AddMinutes(2)));
        Assert.Equal(
            IsolatedInvitationStatus.Reserved,
            service.GetCurrentSnapshot(TenantA)!.Status);
        Assert.Equal(
            IsolatedInvitationConsumeOutcome.Consumed,
            service.ConfirmAccountCreatedAndConsume(
                TenantA, issuance.PlaintextToken, "op-reserve", "trace-1", Now.AddMinutes(3)));

        // The recorded trace is proof: a later confirmation with another trace is rejected.
        Assert.Equal(
            IsolatedInvitationConsumeOutcome.Rejected,
            service.ConfirmAccountCreatedAndConsume(
                TenantA, issuance.PlaintextToken, "op-reserve", "trace-other", Now.AddMinutes(4)));
    }

    [Fact]
    public void RevokingAReservedInvitationBlocksTheSchoolUntilResolutionIsRecorded()
    {
        var service = new IsolatedInvitationStateService();
        IsolatedInvitationIssuance issuance = IssueFor(service, TenantA, Now);
        service.TryReserve(TenantA, issuance.PlaintextToken, "op-pending", Now.AddMinutes(1));

        Assert.Equal(
            IsolatedInvitationRevokeOutcome.RevokedWhileReservedRequiresResolution,
            service.Revoke(TenantA, Now.AddMinutes(2)));
        Assert.True(service.IsSchoolBlockedByUnresolvedConflict(TenantA));
        Assert.Equal(
            IsolatedInvitationConsumeOutcome.Rejected,
            service.ConfirmAccountCreatedAndConsume(
                TenantA, issuance.PlaintextToken, "op-pending", "trace-1", Now.AddMinutes(3)));

        Assert.True(service.ResolveRevocationConflict(TenantA, "delegation-decision-ref", Now.AddMinutes(4)));
        Assert.False(service.IsSchoolBlockedByUnresolvedConflict(TenantA));

        // Resolution never revives the revoked token; a fresh invitation is required.
        Assert.Equal(
            IsolatedInvitationReserveOutcome.Rejected,
            service.TryReserve(TenantA, issuance.PlaintextToken, "op-pending", Now.AddMinutes(5)));
        IsolatedInvitationIssuance fresh = IssueFor(service, TenantA, Now.AddMinutes(6));
        Assert.True(service.TryPreview(TenantA, fresh.PlaintextToken, Now.AddMinutes(7)).IsValid);
    }

    private static IsolatedInvitationIssuance IssueFor(
        IsolatedInvitationStateService service, Guid tenantId, DateTimeOffset nowUtc) =>
        service.Issue(
            tenantId, "DEMO-INVITE", "Demo Invite School", Delegator, Purpose, nowUtc);
}
