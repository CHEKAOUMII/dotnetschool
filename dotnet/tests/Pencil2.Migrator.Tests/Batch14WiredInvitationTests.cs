using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Contracts;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql.Registry;
using Pencil2.Migrator.Schools.Director;
using Pencil2.Migrator.Schools.Invitations;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Batch 14 wired invitation tests (feature 14) against real PostgreSQL 19:
/// registry store + first-director activation over one registry database
/// and two independent school databases (DEMO-A / DEMO-B, synthetic data
/// only). Gated like the other migrator PostgreSQL tests: when
/// <c>PENCIL2_TEST_POSTGRES_CS</c> is unset the live tests return without
/// asserting; the coordinator enables them with a disposable loopback lab.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class Batch14WiredInvitationTests
{
    // UNAPPROVED contract value: the spec's proposed 24-hour invitation
    // lifetime, passed explicitly. No D-decision adopts it.
    private static readonly TimeSpan ProposedLifetime = TimeSpan.FromHours(24);

    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);
    private const string Actor = "invitation-activation";
    private const string Delegator = "delegator-ref";
    private const string Purpose = "first-director-activation";

    [Fact]
    public async Task ConcurrentReservationsHaveExactlyOneWinnerAndOnlyTheFingerprintIsStored()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        RegistryInvitationIssuance issuance = await IssueAsync(lab, lab.TenantA, "Demo A School", "issue-op-1");

        RegistryInvitationPreviewResult preview = await lab.Store.TryPreviewAsync(
            lab.TenantA, issuance.PlaintextToken, T0);
        Assert.True(preview.IsValid);
        Assert.Equal("DEMO-A", preview.Preview!.LoginCodeNormalized);
        Assert.Equal("Demo A School", preview.Preview.SchoolDisplayName);

        Task<RegistryInvitationReserveOutcome>[] attempts = Enumerable.Range(0, 16)
            .Select(index => lab.Store.TryReserveAsync(
                lab.TenantA, issuance.PlaintextToken, $"reserve-op-{index}", Actor, T0.AddMinutes(1)))
            .ToArray();
        RegistryInvitationReserveOutcome[] outcomes = await Task.WhenAll(attempts);

        Assert.Equal(1, outcomes.Count(outcome => outcome == RegistryInvitationReserveOutcome.Reserved));
        Assert.Equal(15, outcomes.Count(outcome => outcome == RegistryInvitationReserveOutcome.Rejected));

        RegistryInvitationRecord snapshot = await lab.Store.GetCurrentAsync(lab.TenantA)
            ?? throw new InvalidOperationException("Expected a current invitation.");
        Assert.Equal(RegistryInvitationStatus.Reserved, snapshot.Status);
        Assert.True(IsolatedInvitationTokenFingerprint.IsStoredFingerprint(snapshot.TokenFingerprintHex));
        Assert.NotEqual(issuance.PlaintextToken, snapshot.TokenFingerprintHex);
        Assert.DoesNotContain(issuance.PlaintextToken, issuance.ToString(), StringComparison.Ordinal);

        // Preview no longer valid once reserved; token absent from registry+audit text.
        Assert.False((await lab.Store.TryPreviewAsync(lab.TenantA, issuance.PlaintextToken, T0.AddMinutes(2))).IsValid);
        string registryText = await RegistryTextScanAsync(lab.Registry.ConnectionString);
        Assert.DoesNotContain(issuance.PlaintextToken, registryText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConcurrentActivationsCreateExactlyOneDirecteurAndLoserDoesNotChangeWinnerPassword()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        RegistryInvitationIssuance issuance = await IssueAsync(lab, lab.TenantA, "Demo A School", "issue-op-1");
        const string winnerPasswordMarker = "SyntheticWinnerPassword1!";
        const string loserPasswordMarker = "SyntheticLoserPassword2!";

        SchoolDatabaseEmptinessProof? proofA = await Lab.ProofForAsync(lab.TenantA, "DEMO-A", lab.FactoryA);
        FirstDirectorActivationRequest RequestFor(string operationId, string password) => new(
            TenantId: lab.TenantA,
            InvitationToken: issuance.PlaintextToken,
            OperationId: operationId,
            UserName: "directeur",
            FullName: "Demo Director A",
            Email: null,
            NewPassword: password,
            Actor: Actor,
            Reason: "first-directeur-invitation-activated",
            SchoolDatabaseVerifiedEmpty: true,
            EmptinessProof: proofA);

        FirstDirectorActivationService service = lab.ServiceFor(lab.FactoryA);
        FirstDirectorActivationResult[] results = await Task.WhenAll(
            service.ActivateAsync(RequestFor("activate-op-winner-candidate", winnerPasswordMarker)),
            service.ActivateAsync(RequestFor("activate-op-loser-candidate", loserPasswordMarker)));

        Assert.Equal(1, results.Count(result => result.Outcome == FirstDirectorActivationOutcome.Activated));
        Assert.Equal(1, results.Count(result => result.Outcome == FirstDirectorActivationOutcome.Rejected));

        string winningPassword = results[0].Outcome == FirstDirectorActivationOutcome.Activated
            ? winnerPasswordMarker
            : loserPasswordMarker;
        string losingPassword = results[0].Outcome == FirstDirectorActivationOutcome.Activated
            ? loserPasswordMarker
            : winnerPasswordMarker;

        List<UserAccount> users = await UsersAsync(lab.FactoryA);
        UserAccount directeur = Assert.Single(users);
        Assert.Equal("directeur", directeur.Role);
        Assert.False(directeur.MustChangePassword);
        Assert.True(lab.Hasher.Verify(winningPassword, directeur.PasswordHash));
        Assert.False(lab.Hasher.Verify(losingPassword, directeur.PasswordHash));

        Assert.Equal("Active", await TenantStatusAsync(lab, lab.TenantA));
        RegistryInvitationRecord consumed = await lab.Store.GetCurrentAsync(lab.TenantA)
            ?? throw new InvalidOperationException("Expected a current invitation.");
        Assert.Equal(RegistryInvitationStatus.Consumed, consumed.Status);
        Assert.NotNull(consumed.AccountCreationTraceId);
        Assert.Equal("AwaitingActivation", await TenantStatusAsync(lab, lab.TenantB));

        string schoolAudit = await SchoolAuditTextScanAsync(lab.FactoryA);
        Assert.DoesNotContain(winnerPasswordMarker, schoolAudit, StringComparison.Ordinal);
        Assert.DoesNotContain(loserPasswordMarker, schoolAudit, StringComparison.Ordinal);
        Assert.DoesNotContain(issuance.PlaintextToken, schoolAudit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResumeWithSameOperationAfterInterruptionBetweenSchoolEffectAndRegistryConfirm()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        RegistryInvitationIssuance issuance = await IssueAsync(lab, lab.TenantA, "Demo A School", "issue-op-1");
        int hookCalls = 0;
        var service = new FirstDirectorActivationService(
            lab.Store, lab.FactoryA, lab.Hasher, lab.Clock,
            afterSchoolEffectBeforeRegistryConfirm: _ =>
            {
                if (Interlocked.Increment(ref hookCalls) == 1)
                {
                    throw new InvalidOperationException("synthetic interruption after school effect");
                }

                return Task.CompletedTask;
            });

        FirstDirectorActivationRequest request = new(
            TenantId: lab.TenantA,
            InvitationToken: issuance.PlaintextToken,
            OperationId: "resume-op-1",
            UserName: "directeur",
            FullName: "Demo Director A",
            Email: null,
            NewPassword: "ResumeChosenPassword1!",
            Actor: Actor,
            Reason: "first-directeur-invitation-activated",
            SchoolDatabaseVerifiedEmpty: true,
            EmptinessProof: await Lab.ProofForAsync(lab.TenantA, "DEMO-A", lab.FactoryA));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ActivateAsync(request));

        // School effect committed; registry side did not: still awaiting, still reserved.
        UserAccount afterCrash = Assert.Single(await UsersAsync(lab.FactoryA));
        string hashAfterCrash = afterCrash.PasswordHash!;
        Assert.Equal("AwaitingActivation", await TenantStatusAsync(lab, lab.TenantA));
        RegistryInvitationRecord reserved = await lab.Store.GetCurrentAsync(lab.TenantA)
            ?? throw new InvalidOperationException("Expected a current invitation.");
        Assert.Equal(RegistryInvitationStatus.Reserved, reserved.Status);
        Assert.Equal("resume-op-1", reserved.ReservationOperationId);

        FirstDirectorActivationResult resumed = await service.ActivateAsync(request);
        Assert.Equal(FirstDirectorActivationOutcome.AlreadyActivatedBySameOperation, resumed.Outcome);

        UserAccount finalUser = Assert.Single(await UsersAsync(lab.FactoryA));
        Assert.Equal(hashAfterCrash, finalUser.PasswordHash);
        Assert.True(lab.Hasher.Verify("ResumeChosenPassword1!", finalUser.PasswordHash));
        Assert.Equal("Active", await TenantStatusAsync(lab, lab.TenantA));
        RegistryInvitationRecord consumed = await lab.Store.GetCurrentAsync(lab.TenantA)
            ?? throw new InvalidOperationException("Expected a current invitation.");
        Assert.Equal(RegistryInvitationStatus.Consumed, consumed.Status);
        Assert.Equal("resume-op-1", consumed.ConsumedOperationId);
    }

    [Fact]
    public async Task DifferentOperationAfterInterruptionIsRejectedAndWinnerPasswordStands()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        RegistryInvitationIssuance issuance = await IssueAsync(lab, lab.TenantA, "Demo A School", "issue-op-1");
        int hookCalls = 0;
        var service = new FirstDirectorActivationService(
            lab.Store, lab.FactoryA, lab.Hasher, lab.Clock,
            afterSchoolEffectBeforeRegistryConfirm: _ =>
            {
                if (Interlocked.Increment(ref hookCalls) == 1)
                {
                    throw new InvalidOperationException("synthetic interruption after school effect");
                }

                return Task.CompletedTask;
            });

        FirstDirectorActivationRequest winnerRequest = new(
            TenantId: lab.TenantA,
            InvitationToken: issuance.PlaintextToken,
            OperationId: "winner-op",
            UserName: "directeur",
            FullName: "Demo Director A",
            Email: null,
            NewPassword: "WinnerChosenPassword1!",
            Actor: Actor,
            Reason: "first-directeur-invitation-activated",
            SchoolDatabaseVerifiedEmpty: true,
            EmptinessProof: await Lab.ProofForAsync(lab.TenantA, "DEMO-A", lab.FactoryA));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ActivateAsync(winnerRequest));
        string winnerHash = Assert.Single(await UsersAsync(lab.FactoryA)).PasswordHash!;

        FirstDirectorActivationResult loser = await service.ActivateAsync(winnerRequest with
        {
            OperationId = "loser-op",
            NewPassword = "LoserChosenPassword2!",
        });
        Assert.Equal(FirstDirectorActivationOutcome.Rejected, loser.Outcome);

        UserAccount standing = Assert.Single(await UsersAsync(lab.FactoryA));
        Assert.Equal(winnerHash, standing.PasswordHash);
        Assert.True(lab.Hasher.Verify("WinnerChosenPassword1!", standing.PasswordHash));
        Assert.False(lab.Hasher.Verify("LoserChosenPassword2!", standing.PasswordHash));
        Assert.Equal("AwaitingActivation", await TenantStatusAsync(lab, lab.TenantA));

        FirstDirectorActivationResult resumed = await service.ActivateAsync(winnerRequest);
        Assert.Equal(FirstDirectorActivationOutcome.AlreadyActivatedBySameOperation, resumed.Outcome);
        Assert.Equal("Active", await TenantStatusAsync(lab, lab.TenantA));
    }

    [Fact]
    public async Task CrossTenantReplayHasZeroEffectsInBothSchools()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        RegistryInvitationIssuance issuanceA = await IssueAsync(lab, lab.TenantA, "Demo A School", "issue-op-1");

        Assert.False((await lab.Store.TryPreviewAsync(lab.TenantB, issuanceA.PlaintextToken, T0)).IsValid);

        FirstDirectorActivationService serviceB = lab.ServiceFor(lab.FactoryB);
        FirstDirectorActivationResult replay = await serviceB.ActivateAsync(new FirstDirectorActivationRequest(
            TenantId: lab.TenantB,
            InvitationToken: issuanceA.PlaintextToken,
            OperationId: "cross-op-1",
            UserName: "directeur",
            FullName: "Demo Director B",
            Email: null,
            NewPassword: "CrossTenantPassword1!",
            Actor: Actor,
            Reason: "first-directeur-invitation-activated",
            SchoolDatabaseVerifiedEmpty: true,
            EmptinessProof: await Lab.ProofForAsync(lab.TenantB, "DEMO-B", lab.FactoryB)));

        Assert.Equal(FirstDirectorActivationOutcome.Rejected, replay.Outcome);
        Assert.Empty(await UsersAsync(lab.FactoryB));
        Assert.Empty(await UsersAsync(lab.FactoryA));
        Assert.Equal("AwaitingActivation", await TenantStatusAsync(lab, lab.TenantB));

        // The owner's invitation is untouched and still previewable.
        Assert.True((await lab.Store.TryPreviewAsync(lab.TenantA, issuanceA.PlaintextToken, T0.AddMinutes(1))).IsValid);
        RegistryInvitationRecord currentA = await lab.Store.GetCurrentAsync(lab.TenantA)
            ?? throw new InvalidOperationException("Expected a current invitation.");
        Assert.Equal(RegistryInvitationStatus.Issued, currentA.Status);
    }

    [Fact]
    public async Task ExpiredTokenIsRejectedAndCreatesNoAccount()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        RegistryInvitationIssuance issuance = await IssueAsync(
            lab, lab.TenantA, "Demo A School", "issue-op-1", lifetime: TimeSpan.FromHours(1));
        lab.Clock.Now = T0.AddHours(2);

        Assert.False((await lab.Store.TryPreviewAsync(lab.TenantA, issuance.PlaintextToken, lab.Clock.Now)).IsValid);
        Assert.Equal(
            RegistryInvitationReserveOutcome.Rejected,
            await lab.Store.TryReserveAsync(lab.TenantA, issuance.PlaintextToken, "late-op", Actor, lab.Clock.Now));

        FirstDirectorActivationResult result = await lab.ServiceFor(lab.FactoryA).ActivateAsync(
            new FirstDirectorActivationRequest(
                TenantId: lab.TenantA,
                InvitationToken: issuance.PlaintextToken,
                OperationId: "late-op",
                UserName: "directeur",
                FullName: null,
                Email: null,
                NewPassword: "LateChosenPassword1!",
                Actor: Actor,
                Reason: "first-directeur-invitation-activated",
                SchoolDatabaseVerifiedEmpty: true,
                EmptinessProof: await Lab.ProofForAsync(lab.TenantA, "DEMO-A", lab.FactoryA)));

        Assert.Equal(FirstDirectorActivationOutcome.Rejected, result.Outcome);
        Assert.Empty(await UsersAsync(lab.FactoryA));
        Assert.Equal("AwaitingActivation", await TenantStatusAsync(lab, lab.TenantA));
    }

    [Fact]
    public async Task SupersededRevokedAndConsumedTokensAreRejected()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        RegistryInvitationIssuance first = await IssueAsync(lab, lab.TenantA, "Demo A School", "issue-op-1");
        RegistryInvitationIssuance second = await IssueAsync(
            lab, lab.TenantA, "Demo A School", "issue-op-2", T0.AddMinutes(1));

        Assert.Equal(
            RegistryInvitationStatus.Superseded,
            (await lab.Store.GetAsync(first.Invitation.InvitationId))!.Status);
        Assert.False((await lab.Store.TryPreviewAsync(lab.TenantA, first.PlaintextToken, T0.AddMinutes(2))).IsValid);
        Assert.Equal(
            RegistryInvitationReserveOutcome.Rejected,
            await lab.Store.TryReserveAsync(lab.TenantA, first.PlaintextToken, "old-op", Actor, T0.AddMinutes(2)));

        Assert.Equal(
            RegistryInvitationRevokeOutcome.Revoked,
            await lab.Store.RevokeAsync(lab.TenantA, "revoke-op-1", Actor, T0.AddMinutes(3)));
        Assert.False((await lab.Store.TryPreviewAsync(lab.TenantA, second.PlaintextToken, T0.AddMinutes(4))).IsValid);

        RegistryInvitationIssuance third = await IssueAsync(
            lab, lab.TenantA, "Demo A School", "issue-op-3", T0.AddMinutes(5));
        SchoolDatabaseEmptinessProof? proofA = await Lab.ProofForAsync(lab.TenantA, "DEMO-A", lab.FactoryA);
        FirstDirectorActivationResult activated = await lab.ServiceFor(lab.FactoryA).ActivateAsync(
            new FirstDirectorActivationRequest(
                TenantId: lab.TenantA,
                InvitationToken: third.PlaintextToken,
                OperationId: "activate-op-3",
                UserName: "directeur",
                FullName: null,
                Email: null,
                NewPassword: "ThirdChosenPassword1!",
                Actor: Actor,
                Reason: "first-directeur-invitation-activated",
                SchoolDatabaseVerifiedEmpty: true,
                EmptinessProof: proofA));
        Assert.Equal(FirstDirectorActivationOutcome.Activated, activated.Outcome);

        // Consumed token replay: preview, reserve and activate all refuse; no second account.
        Assert.False((await lab.Store.TryPreviewAsync(lab.TenantA, third.PlaintextToken, T0.AddMinutes(9))).IsValid);
        Assert.Equal(
            RegistryInvitationReserveOutcome.Rejected,
            await lab.Store.TryReserveAsync(lab.TenantA, third.PlaintextToken, "replay-op", Actor, T0.AddMinutes(9)));
        FirstDirectorActivationResult replay = await lab.ServiceFor(lab.FactoryA).ActivateAsync(
            new FirstDirectorActivationRequest(
                TenantId: lab.TenantA,
                InvitationToken: third.PlaintextToken,
                OperationId: "replay-op",
                UserName: "directeur",
                FullName: null,
                Email: null,
                NewPassword: "ReplayChosenPassword1!",
                Actor: Actor,
                Reason: "first-directeur-invitation-activated",
                SchoolDatabaseVerifiedEmpty: true));
        Assert.Equal(FirstDirectorActivationOutcome.Rejected, replay.Outcome);
        Assert.Single(await UsersAsync(lab.FactoryA));
    }

    [Fact]
    public async Task ManualProvisionerAccountConvergesWithNoSecondDirecteurAndNoPasswordReset()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        var provisioner = new SchoolDirectorProvisioner(
            lab.FactoryA, lab.Hasher, lab.Clock, new SyntheticSchoolDirectorDeliveryChannel(lab.Clock));
        SchoolDirectorProvisionResult provisioned = await provisioner.ProvisionAsync(new SchoolDirectorProvisionRequest(
            TenantId: lab.TenantA,
            OperationId: "manual-op-1",
            OperatorReference: "operator-ref",
            Reason: "first-directeur-created",
            UserName: "directeur",
            FullName: "Manual Director A",
            Email: null,
            SchoolDatabaseVerifiedEmpty: true,
            RecipientReference: "recipient-ref"));

        UserAccount manual = Assert.Single(await UsersAsync(lab.FactoryA));
        Assert.True(manual.MustChangePassword);
        string manualHash = manual.PasswordHash!;

        RegistryInvitationIssuance issuance = await IssueAsync(lab, lab.TenantA, "Demo A School", "issue-op-1");
        FirstDirectorActivationResult result = await lab.ServiceFor(lab.FactoryA).ActivateAsync(
            new FirstDirectorActivationRequest(
                TenantId: lab.TenantA,
                InvitationToken: issuance.PlaintextToken,
                OperationId: "invite-op-1",
                UserName: "directeur",
                FullName: null,
                Email: null,
                NewPassword: "InviteChosenPassword1!",
                Actor: Actor,
                Reason: "first-directeur-invitation-activated",
                SchoolDatabaseVerifiedEmpty: true));

        Assert.Equal(FirstDirectorActivationOutcome.Rejected, result.Outcome);
        UserAccount standing = Assert.Single(await UsersAsync(lab.FactoryA));
        Assert.Equal(manualHash, standing.PasswordHash);
        Assert.True(standing.MustChangePassword);
        Assert.Equal(provisioned.UserId, standing.Id);
        Assert.Equal("AwaitingActivation", await TenantStatusAsync(lab, lab.TenantA));
    }

    [Fact]
    public async Task Wave8BackendPreviewActivateAndSameOperationResume()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        RegistryInvitationIssuance issuance = await IssueAsync(lab, lab.TenantA, "Demo A School", "issue-op-1");
        Wave8InvitationActivationBackend backend = Wave8Backend(lab);

        InvitationPreviewResponse? preview = await backend.PreviewAsync(
            "DEMO-A", issuance.PlaintextToken, CancellationToken.None);
        Assert.NotNull(preview);
        Assert.Equal(lab.TenantA, preview.TenantId);
        Assert.Equal("DEMO-A", preview.LoginCode);
        Assert.Equal("Demo A School", preview.SchoolDisplayName);
        Assert.DoesNotContain(issuance.PlaintextToken, preview.ToString(), StringComparison.Ordinal);

        var request = new InvitationActivationRequest(
            issuance.PlaintextToken, "wave8-activate-op-1", "directeur",
            "Demo Director A", null, "Wave8ChosenPassword1!");
        InvitationActivationResponse? receipt = await backend.ActivateAsync(
            "DEMO-A", request, CancellationToken.None);
        Assert.NotNull(receipt);
        Assert.Equal(InvitationTenantStatuses.Active, receipt.Status);
        Assert.Equal(lab.TenantA, receipt.TenantId);
        Assert.True(receipt.UserId > 0);
        Assert.DoesNotContain(issuance.PlaintextToken, receipt.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Wave8ChosenPassword1!", receipt.ToString(), StringComparison.Ordinal);

        UserAccount created = Assert.Single(await UsersAsync(lab.FactoryA));
        Assert.Equal(receipt.UserId, created.Id);
        Assert.Equal("Active", await TenantStatusAsync(lab, lab.TenantA));

        // Same-operation resume returns the identical stable receipt, hash untouched.
        InvitationActivationResponse? resumed = await backend.ActivateAsync(
            "DEMO-A", request, CancellationToken.None);
        Assert.Equal(receipt, resumed);
        Assert.Equal(created.PasswordHash,
            Assert.Single(await UsersAsync(lab.FactoryA)).PasswordHash);

        // Consumed token no longer previews; the other tenant is untouched.
        Assert.Null(await backend.PreviewAsync("DEMO-A", issuance.PlaintextToken, CancellationToken.None));
        Assert.Empty(await UsersAsync(lab.FactoryB));
        Assert.Equal("AwaitingActivation", await TenantStatusAsync(lab, lab.TenantB));
    }

    [Fact]
    public async Task Wave8BackendConcurrentActivationsHaveOneWinnerAndUniformRejections()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        RegistryInvitationIssuance issuance = await IssueAsync(lab, lab.TenantA, "Demo A School", "issue-op-1");
        Wave8InvitationActivationBackend backend = Wave8Backend(lab);
        static string AttemptPassword(int index) => $"Wave8AttemptPassword{index}!";

        Task<InvitationActivationResponse?>[] attempts = Enumerable.Range(0, 16)
            .Select(index => backend.ActivateAsync("DEMO-A", new InvitationActivationRequest(
                issuance.PlaintextToken, $"wave8-op-{index}", "directeur", "Demo Director A", null,
                AttemptPassword(index)), CancellationToken.None))
            .ToArray();
        InvitationActivationResponse?[] results = await Task.WhenAll(attempts);

        Assert.Equal(1, results.Count(result => result is not null));
        InvitationActivationResponse winner = results.Single(result => result is not null)!;
        Assert.Equal(InvitationTenantStatuses.Active, winner.Status);

        UserAccount directeur = Assert.Single(await UsersAsync(lab.FactoryA));
        // Task.WhenAll preserves input order. The database lock can be won by any attempt.
        for (int index = 0; index < results.Length; index++)
        {
            Assert.Equal(results[index] is not null, lab.Hasher.Verify(AttemptPassword(index), directeur.PasswordHash));
        }
        Assert.Equal(winner.UserId, directeur.Id);

        // Foreign and expired presentations are uniform nulls with no effects.
        Assert.Null(await backend.PreviewAsync("DEMO-B", issuance.PlaintextToken, CancellationToken.None));
        Assert.Null(await backend.ActivateAsync("DEMO-B", new InvitationActivationRequest(
            issuance.PlaintextToken, "wave8-cross-op", "directeur", "Demo Director B", null,
            "Wave8CrossPassword1!"), CancellationToken.None));
        Assert.Empty(await UsersAsync(lab.FactoryB));

        RegistryInvitationIssuance expiredIssuance = await IssueAsync(
            lab, lab.TenantB, "Demo B School", "issue-op-expired", T0, TimeSpan.FromHours(1));
        lab.Clock.Now = T0.AddHours(2);
        Assert.Null(await backend.PreviewAsync("DEMO-B", expiredIssuance.PlaintextToken, CancellationToken.None));
        Assert.Null(await backend.ActivateAsync("DEMO-B", new InvitationActivationRequest(
            expiredIssuance.PlaintextToken, "wave8-late-op", "directeur", "Demo Director B", null,
            "Wave8LatePassword1!"), CancellationToken.None));
        Assert.Empty(await UsersAsync(lab.FactoryB));
        Assert.Equal("AwaitingActivation", await TenantStatusAsync(lab, lab.TenantB));
    }

    private static Wave8InvitationActivationBackend Wave8Backend(Lab lab) =>
        new(lab.Store, new Wave8DestinationResolver(lab), lab.Hasher, lab.Clock);

    private sealed class Wave8DestinationResolver(Lab lab) : IWave8InvitationDestinationResolver
    {
        public async Task<Wave8InvitationDestination?> ResolveAsync(
            string normalizedLoginCode, CancellationToken ct) =>
            normalizedLoginCode switch
            {
                "DEMO-A" => new Wave8InvitationDestination(
                    lab.TenantA, "DEMO-A", lab.FactoryA, true,
                    await Lab.ProofForAsync(lab.TenantA, "DEMO-A", lab.FactoryA, ct)),
                "DEMO-B" => new Wave8InvitationDestination(
                    lab.TenantB, "DEMO-B", lab.FactoryB, true,
                    await Lab.ProofForAsync(lab.TenantB, "DEMO-B", lab.FactoryB, ct)),
                _ => null,
            };
    }

    [Fact]
    public void MigrationSqlFileCarriesTheStoreSchema()
    {
        string? path = FindMigrationFile();
        Assert.False(path is null, "registry-invitations-migration.sql.txt was not found above the test output directory.");
        string sql = File.ReadAllText(path!);
        Assert.Contains("CREATE TABLE IF NOT EXISTS registry.invitations", sql, StringComparison.Ordinal);
        Assert.Contains("ck_invitations_fingerprint", sql, StringComparison.Ordinal);
        Assert.Contains("ux_invitations_one_outstanding_per_tenant", sql, StringComparison.Ordinal);
        Assert.Contains("__INVITATION_ACTIVATION_ROLE__", sql, StringComparison.Ordinal);
    }

    private static string? FindMigrationFile()
    {
        // Explicit override for isolated --artifacts-path runs outside the repo tree.
        string? overridePath = Environment.GetEnvironmentVariable("PENCIL2_INVITATIONS_MIGRATION_SQL");
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
        {
            return overridePath;
        }

        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(
                dir.FullName, "src", "Pencil2.Migrator", "Schools", "Invitations",
                "registry-invitations-migration.sql.txt");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            // From dotnet/tests/<proj>/bin/... the repo file sits under dotnet/src.
            string dotnetCandidate = Path.Combine(
                dir.FullName, "dotnet", "src", "Pencil2.Migrator", "Schools", "Invitations",
                "registry-invitations-migration.sql.txt");
            if (File.Exists(dotnetCandidate))
            {
                return dotnetCandidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static async Task<RegistryInvitationIssuance> IssueAsync(
        Lab lab, Guid tenantId, string displayName, string operationId,
        DateTimeOffset? atUtc = null, TimeSpan? lifetime = null) =>
        await lab.Store.IssueAsync(
            tenantId, displayName, Delegator, Purpose,
            lifetime ?? ProposedLifetime, atUtc ?? T0, operationId, Actor);

    private static async Task<List<UserAccount>> UsersAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        return await db.Users.AsNoTracking().ToListAsync();
    }

    private static async Task<string> TenantStatusAsync(Lab lab, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(lab.Registry.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT status FROM registry.tenants WHERE tenant_id = @tenant_id";
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string> RegistryTextScanAsync(string registryConnectionString)
    {
        await using var connection = new NpgsqlConnection(registryConnectionString);
        await connection.OpenAsync();
        var parts = new List<string>();
        await using (var invitations = connection.CreateCommand())
        {
            invitations.CommandText = """
                SELECT COALESCE(string_agg(
                    invitation_id::text || tenant_id::text || login_code_normalized || school_display_name ||
                    delegator_reference || purpose || token_fingerprint_hex || status ||
                    COALESCE(reservation_operation_id, '') || COALESCE(consumed_operation_id, '') ||
                    COALESCE(account_creation_trace_id, ''), '|'), '')
                FROM registry.invitations
                """;
            parts.Add((string)(await invitations.ExecuteScalarAsync())!);
        }

        await using (var audit = connection.CreateCommand())
        {
            audit.CommandText = """
                SELECT COALESCE(string_agg(
                    actor || action || reason || outcome || COALESCE(error_code, ''), '|'), '')
                FROM registry.audit_events
                """;
            parts.Add((string)(await audit.ExecuteScalarAsync())!);
        }

        return string.Join("\n", parts);
    }

    private static async Task<string> SchoolAuditTextScanAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        List<string> rows = await db.AuditLog.AsNoTracking()
            .Select(a => (a.Reason ?? string.Empty) + "|" + (a.AfterJson ?? string.Empty) + "|" + (a.BeforeJson ?? string.Empty))
            .ToListAsync();
        return string.Join("\n", rows);
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Lab(
        MigratorPostgresDatabase registry,
        MigratorPostgresDatabase schoolA,
        MigratorPostgresDatabase schoolB,
        RegistryInvitationStore store,
        Pencil2DbContextFactory factoryA,
        Pencil2DbContextFactory factoryB,
        MutableTimeProvider clock,
        PasswordHasher hasher) : IAsyncDisposable
    {
        public MigratorPostgresDatabase Registry { get; } = registry;

        public Guid TenantA { get; private set; }

        public Guid TenantB { get; private set; }

        public RegistryInvitationStore Store { get; } = store;

        public Pencil2DbContextFactory FactoryA { get; } = factoryA;

        public Pencil2DbContextFactory FactoryB { get; } = factoryB;

        public MutableTimeProvider Clock { get; } = clock;

        public PasswordHasher Hasher { get; } = hasher;

        public FirstDirectorActivationService ServiceFor(Pencil2DbContextFactory factory) =>
            new(Store, factory, Hasher, Clock);

        public static Task<SchoolDatabaseEmptinessProof?> ProofForAsync(
            Guid tenantId, string loginCode, Pencil2DbContextFactory factory, CancellationToken ct = default) =>
            SchoolDatabaseEmptinessVerifier.VerifyAndIssueProofAsync(
                factory, tenantId, loginCode, ct: ct);

        public static async Task<Lab?> TryCreateAsync()
        {
            MigratorPostgresDatabase? registry = await MigratorPostgresDatabase.TryCreateAsync();
            if (registry is null)
            {
                return null;
            }

            MigratorPostgresDatabase? schoolA = null;
            MigratorPostgresDatabase? schoolB = null;
            try
            {
                schoolA = await MigratorPostgresDatabase.TryCreateAsync();
                schoolB = await MigratorPostgresDatabase.TryCreateAsync();
                if (schoolA is null || schoolB is null)
                {
                    throw new InvalidOperationException("Synthetic school databases could not be created.");
                }

                await using (var connection = new NpgsqlConnection(registry.ConnectionString))
                {
                    await connection.OpenAsync();
                    await RegistrySchema.MigrateAsync(connection);
                }

                var store = new RegistryInvitationStore(registry.ConnectionString);
                await store.MigrateAsync();

                Guid tenantA = Guid.NewGuid();
                Guid tenantB = Guid.NewGuid();
                await SeedTenantAsync(registry.ConnectionString, tenantA, "DEMO-A", "Demo A School", schoolA.DatabaseName);
                await SeedTenantAsync(registry.ConnectionString, tenantB, "DEMO-B", "Demo B School", schoolB.DatabaseName);

                Pencil2DbContextFactory factoryA = await ProvisionSchoolAsync(schoolA, tenantA);
                Pencil2DbContextFactory factoryB = await ProvisionSchoolAsync(schoolB, tenantB);

                return new Lab(
                    registry, schoolA, schoolB, store, factoryA, factoryB,
                    new MutableTimeProvider(T0), new PasswordHasher())
                {
                    TenantA = tenantA,
                    TenantB = tenantB,
                };
            }
            catch
            {
                if (schoolA is not null)
                {
                    await schoolA.DisposeAsync();
                }

                if (schoolB is not null)
                {
                    await schoolB.DisposeAsync();
                }

                await registry.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await schoolB.DisposeAsync();
            await schoolA.DisposeAsync();
            await Registry.DisposeAsync();
        }

        private static async Task SeedTenantAsync(
            string registryConnectionString, Guid tenantId, string loginCode, string displayName, string databaseName)
        {
            await using var connection = new NpgsqlConnection(registryConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO registry.tenants (
                    tenant_id, login_code_normalized, tenant_kind, display_name,
                    status, cluster_id, database_name, credential_ref)
                VALUES (@tenant_id, @login_code, 'Demo', @display_name,
                    'AwaitingActivation', 'synthetic-cluster', @database_name, 'synthetic-ref')
                """;
            command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            command.Parameters.Add(new NpgsqlParameter("login_code", NpgsqlDbType.Text) { Value = loginCode });
            command.Parameters.Add(new NpgsqlParameter("display_name", NpgsqlDbType.Text) { Value = displayName });
            command.Parameters.Add(new NpgsqlParameter("database_name", NpgsqlDbType.Text) { Value = databaseName });
            await command.ExecuteNonQueryAsync();
        }

        private static async Task<Pencil2DbContextFactory> ProvisionSchoolAsync(
            MigratorPostgresDatabase database, Guid tenantId)
        {
            Pencil2DbContextFactory factory = Pencil2DbContextFactory.CreatePostgreSql(database.ConnectionString);
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
            }

            await using var connection = new NpgsqlConnection(database.ConnectionString);
            await connection.OpenAsync();
            await using var stamp = connection.CreateCommand();
            stamp.CommandText = "INSERT INTO school_identity.identity (tenant_id) VALUES (@tenant_id)";
            stamp.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            await stamp.ExecuteNonQueryAsync();
            return factory;
        }
    }
}
