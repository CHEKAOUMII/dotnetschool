using System.Diagnostics;
using Npgsql;
using Pencil2.Migrator.Schools.Adoption;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Rehearsal 12 component tests (multi-school spec §4.1–§4.3, wave-6):
/// <see cref="SchoolCutoverRehearsal"/> folds per-office client distribution,
/// write-stop/drain facts, per-import dispositions and a scoped
/// session-invalidation proof into the single evidence record the unchanged
/// <see cref="SchoolCutoverGate"/> judges. Pure tests use synthetic facts
/// only. The PostgreSQL test follows the established migrator pattern: it
/// returns vacuously when no test PostgreSQL is configured; when configured
/// it revokes sessions on one throwaway synthetic database, proves the other
/// throwaway database untouched, and times a real small retrieve with a
/// Stopwatch. No duration is ever fabricated, no D03 target is treated as a
/// pass/fail line, and no verdict authorizes production.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class SchoolCutoverRehearsal12Tests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private const string Owner = "operations-owner";

    [Fact]
    public void CompleteSyntheticRehearsalIsReadyAndAuthorizesNoProduction()
    {
        SchoolCutoverRehearsalReport report = SchoolCutoverRehearsal.Build(
            ReadyInput() with { MeasuredRollbackDuration = TimeSpan.FromSeconds(90) }, Now);

        Assert.True(report.IsRehearsalReady);
        Assert.True(report.GateDecision.IsReady);
        Assert.Empty(report.SessionProofBlockers);
        Assert.False(report.AuthorizesProductionCutover);
        Assert.False(report.GateDecision.AuthorizesProductionCutover);
        Assert.Equal(TimeSpan.FromSeconds(90), report.MeasuredRollbackDuration);
        Assert.Equal(report.MeasuredRollbackDuration, report.Evidence.RollbackDuration);
        Assert.Equal(2, report.Evidence.OfficeCount);
        Assert.Equal(2, report.Evidence.OfficesWithCompatibleClientPrepared);
        Assert.Equal(0, report.Evidence.OpenImportCount);
        Assert.True(report.Evidence.OpenImportsResolvedByExplicitAgreement);
    }

    [Fact]
    public void EmptyInputBlocksAtGateAndOnMissingSessionProof()
    {
        SchoolCutoverRehearsalReport report = SchoolCutoverRehearsal.Build(new SchoolCutoverRehearsalInput(), Now);

        Assert.False(report.IsRehearsalReady);
        Assert.False(report.GateDecision.IsReady);
        Assert.Contains(SchoolCutoverBlocker.WritesNotStopped, report.GateDecision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.OfficeInventoryMissing, report.GateDecision.Blockers);
        Assert.Contains(SchoolCutoverRehearsal.SessionProofMissingCode, report.SessionProofBlockers);
        Assert.False(report.AuthorizesProductionCutover);
    }

    [Fact]
    public void OneOfficeWithoutCompatibleClientBlocks()
    {
        SchoolCutoverRehearsalInput input = ReadyInput() with
        {
            Offices =
            [
                new SchoolCutoverRehearsalOffice("office-1", true),
                new SchoolCutoverRehearsalOffice("office-2", false),
                new SchoolCutoverRehearsalOffice("office-3", true),
            ],
        };

        SchoolCutoverRehearsalReport report = SchoolCutoverRehearsal.Build(input, Now);

        Assert.False(report.IsRehearsalReady);
        Assert.Equal(3, report.Evidence.OfficeCount);
        Assert.Equal(2, report.Evidence.OfficesWithCompatibleClientPrepared);
        Assert.Contains(SchoolCutoverBlocker.OfficesWithoutCompatibleClient, report.GateDecision.Blockers);
    }

    [Fact]
    public void DuplicateOrBlankSyntheticIdentifiersThrowInsteadOfBeingCounted()
    {
        SchoolCutoverRehearsalInput duplicateOffice = ReadyInput() with
        {
            Offices =
            [
                new SchoolCutoverRehearsalOffice("office-1", true),
                new SchoolCutoverRehearsalOffice("office-1", true),
            ],
        };
        SchoolCutoverRehearsalInput blankImport = ReadyInput() with
        {
            Imports = [new SchoolCutoverRehearsalImport("  ", SchoolImportDisposition.Completed)],
        };

        Assert.Throws<ArgumentException>(() => SchoolCutoverRehearsal.Build(duplicateOffice, Now));
        Assert.Throws<ArgumentException>(() => SchoolCutoverRehearsal.Build(blankImport, Now));
    }

    [Fact]
    public void UnresolvedImportBlocksAndCancelsTheAgreementDerivation()
    {
        SchoolCutoverRehearsalInput input = ReadyInput() with
        {
            Imports =
            [
                new SchoolCutoverRehearsalImport("import-1", SchoolImportDisposition.Completed),
                new SchoolCutoverRehearsalImport("import-2", SchoolImportDisposition.Unresolved),
            ],
            OpenImportsResolvedByExplicitAgreement = true,
        };

        SchoolCutoverRehearsalReport report = SchoolCutoverRehearsal.Build(input, Now);

        Assert.Equal(1, report.Evidence.OpenImportCount);
        Assert.False(report.Evidence.OpenImportsResolvedByExplicitAgreement);
        Assert.Contains(SchoolCutoverBlocker.OpenImportOperationsRemain, report.GateDecision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.ImportDispositionNotRecorded, report.GateDecision.Blockers);
    }

    [Fact]
    public void ExplicitDispositionsWithoutRecordedAgreementStillBlock()
    {
        SchoolCutoverRehearsalInput input = ReadyInput() with
        {
            OpenImportsResolvedByExplicitAgreement = false,
        };

        SchoolCutoverRehearsalReport report = SchoolCutoverRehearsal.Build(input, Now);

        Assert.Equal(0, report.Evidence.OpenImportCount);
        Assert.False(report.Evidence.OpenImportsResolvedByExplicitAgreement);
        Assert.Contains(SchoolCutoverBlocker.ImportDispositionNotRecorded, report.GateDecision.Blockers);
    }

    [Fact]
    public void MissingWriteStopDrainLastWriteOrTaskStatesBlock()
    {
        SchoolCutoverRehearsalInput input = ReadyInput() with
        {
            WritesStoppedAtUtc = null,
            InFlightRequestsDrained = false,
            LastCompletedWriteAtUtc = null,
            BackgroundTaskStatesRecorded = false,
        };

        SchoolCutoverRehearsalReport report = SchoolCutoverRehearsal.Build(input, Now);

        Assert.Contains(SchoolCutoverBlocker.WritesNotStopped, report.GateDecision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.InFlightRequestsNotDrained, report.GateDecision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.LastCompletedWriteNotRecorded, report.GateDecision.Blockers);
        Assert.Contains(SchoolCutoverBlocker.BackgroundTaskStatesNotRecorded, report.GateDecision.Blockers);
    }

    [Fact]
    public void SessionProofIsValidByGenerationRaiseOrByRevocationToZero()
    {
        Assert.Empty(SchoolCutoverRehearsal.ValidateSessionProof(ValidProofByGeneration()));
        Assert.Empty(SchoolCutoverRehearsal.ValidateSessionProof(ValidProofByRevocation()));
        Assert.True(SchoolCutoverRehearsal.BuildRollbackRequest(
            ValidProofByGeneration(), ReadyRollbackFactsBeforeWrites()).OldSessionsInvalidated);
        Assert.True(SchoolCutoverRehearsal.BuildRollbackRequest(
            ValidProofByRevocation(), ReadyRollbackFactsBeforeWrites()).OldSessionsInvalidated);
    }

    [Fact]
    public void TargetSessionsStillLiveBlockTheBeforeWritesRollback()
    {
        SchoolCutoverRehearsalSessionProof proof = ValidProofByGeneration() with { TargetLiveSessionsAfter = 2 };
        SchoolCutoverRehearsalInput input = ReadyInput() with { SessionProof = proof };

        Assert.Contains(
            SchoolCutoverRehearsal.TargetSessionsNotInvalidatedCode,
            SchoolCutoverRehearsal.ValidateSessionProof(proof));

        SchoolRollbackDecision decision = SchoolCutoverRehearsal.EvaluateRollback(
            input, ReadyRollbackFactsBeforeWrites(), Now);
        Assert.False(decision.IsRollbackAllowed);
        Assert.Contains(SchoolCutoverBlocker.OldSessionsNotInvalidated, decision.Blockers);
    }

    [Fact]
    public void DisturbedOtherSchoolBlocksRehearsalReadinessEvenWhenGatePassesAlone()
    {
        SchoolCutoverRehearsalSessionProof proof = ValidProofByGeneration() with { OtherLiveSessionsAfter = 1 };
        SchoolCutoverRehearsalInput input = ReadyInput() with { SessionProof = proof };

        SchoolCutoverRehearsalReport report = SchoolCutoverRehearsal.Build(input, Now);

        Assert.True(report.GateDecision.IsReady);
        Assert.False(report.IsRehearsalReady);
        Assert.Contains(
            SchoolCutoverRehearsal.OtherTenantSessionsDisturbedCode, report.SessionProofBlockers);
    }

    [Fact]
    public void InconsistentSessionProofIsBlockedNotRepaired()
    {
        SchoolCutoverRehearsalSessionProof sameTenant = ValidProofByGeneration() with { OtherTenantId = "synthetic-target" };
        SchoolCutoverRehearsalSessionProof generationFell = ValidProofByGeneration() with { TargetAccessGenerationAfter = 0 };
        SchoolCutoverRehearsalSessionProof sessionsGrew = ValidProofByRevocation() with { TargetLiveSessionsAfter = 4 };

        Assert.Contains(SchoolCutoverRehearsal.SessionProofInconsistentCode,
            SchoolCutoverRehearsal.ValidateSessionProof(sameTenant));
        Assert.Contains(SchoolCutoverRehearsal.SessionProofInconsistentCode,
            SchoolCutoverRehearsal.ValidateSessionProof(generationFell));
        Assert.Contains(SchoolCutoverRehearsal.SessionProofInconsistentCode,
            SchoolCutoverRehearsal.ValidateSessionProof(sessionsGrew));
    }

    [Fact]
    public void MissingSessionProofBlocksRehearsalAndBeforeWritesRollback()
    {
        SchoolCutoverRehearsalInput input = ReadyInput() with { SessionProof = null };

        SchoolCutoverRehearsalReport report = SchoolCutoverRehearsal.Build(input, Now);
        Assert.True(report.GateDecision.IsReady);
        Assert.False(report.IsRehearsalReady);
        Assert.Contains(SchoolCutoverRehearsal.SessionProofMissingCode, report.SessionProofBlockers);

        SchoolRollbackDecision decision = SchoolCutoverRehearsal.EvaluateRollback(
            input, ReadyRollbackFactsBeforeWrites(), Now);
        Assert.False(decision.IsRollbackAllowed);
        Assert.Contains(SchoolCutoverBlocker.OldSessionsNotInvalidated, decision.Blockers);
    }

    [Fact]
    public void BeforeWritesRollbackIsAllowedWithValidProofAndPreviousPair()
    {
        SchoolRollbackDecision decision = SchoolCutoverRehearsal.EvaluateRollback(
            ReadyInput(), ReadyRollbackFactsBeforeWrites(), Now);

        Assert.True(decision.IsRollbackAllowed);
        Assert.Equal(SchoolRollbackRoute.PreviousPairBeforeWrites, decision.Route);
        Assert.Empty(decision.Blockers);
    }

    [Fact]
    public void AfterWritesRollbackIsAllowedOnlyWithReconciliationAndFullRecovery()
    {
        SchoolCutoverRehearsalRollbackFacts facts = ReadyRollbackFactsAfterWrites(5, 5);

        SchoolRollbackDecision decision = SchoolCutoverRehearsal.EvaluateRollback(ReadyInput(), facts, Now);

        Assert.True(decision.IsRollbackAllowed);
        Assert.Equal(SchoolRollbackRoute.OlderPairWithReconciliation, decision.Route);
    }

    [Fact]
    public void AfterWritesRollbackWithUnrecoveredLossNeedsOwnerApproval()
    {
        SchoolCutoverRehearsalRollbackFacts facts = ReadyRollbackFactsAfterWrites(5, 3) with
        {
            DocumentedLossRecorded = true,
            LossApproverId = "someone-else",
        };

        SchoolRollbackDecision decision = SchoolCutoverRehearsal.EvaluateRollback(ReadyInput(), facts, Now);

        Assert.False(decision.IsRollbackAllowed);
        Assert.Equal(SchoolRollbackRoute.None, decision.Route);
        Assert.Contains(SchoolCutoverBlocker.LossApprovalByDecisionOwnerMissing, decision.Blockers);
    }

    [Fact]
    public void MeasuredDurationIsRecordedWithoutAnyD03ThresholdAndZeroBlocks()
    {
        // A very long measured duration inside a wide window is recorded as a
        // measurement only: the rehearsal applies no D03 pass/fail target.
        SchoolCutoverRehearsalInput longRun = ReadyInput() with
        {
            MeasuredRollbackDuration = TimeSpan.FromMinutes(500),
            LastSafeRollbackPointUtc = Now.AddDays(1),
            RollbackWindowEndsAtUtc = Now.AddDays(2),
        };
        SchoolCutoverRehearsalReport longReport = SchoolCutoverRehearsal.Build(longRun, Now);
        Assert.True(longReport.IsRehearsalReady);
        Assert.Equal(TimeSpan.FromMinutes(500), longReport.MeasuredRollbackDuration);

        // Zero is never repaired or fabricated: the gate blocks it.
        SchoolCutoverRehearsalReport zeroReport = SchoolCutoverRehearsal.Build(
            ReadyInput() with { MeasuredRollbackDuration = TimeSpan.Zero }, Now);
        Assert.Contains(SchoolCutoverBlocker.RollbackTimingNotRecorded, zeroReport.GateDecision.Blockers);
    }

    [Fact]
    public async Task MeasureHelperRequiresLoopbackAndRejectsBlankInput()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => SchoolCutoverRehearsal.MeasureSmallDatabaseRetrieveAsync(" "));
        await Assert.ThrowsAsync<ArgumentException>(() => SchoolCutoverRehearsal.MeasureSmallDatabaseRetrieveAsync(
            "Host=8.8.8.8;Database=synthetic;Username=synthetic;Password=synthetic"));
    }

    [Fact]
    public async Task RealPostgreSqlScopedInvalidationAndMeasuredRetrieve()
    {
        await using MigratorPostgresDatabase? targetDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (targetDatabase is null)
        {
            output.WriteLine("No test PostgreSQL configured; real retrieve timing not measured in this run.");
            return;
        }

        await using MigratorPostgresDatabase? otherDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        Assert.NotNull(otherDatabase);

        // Minimal synthetic session tables in throwaway databases only:
        // a generation row and session rows per database. No production
        // schema, service or route is involved.
        await SeedSyntheticSessionsAsync(targetDatabase.ConnectionString, liveSessions: 3);
        await SeedSyntheticSessionsAsync(otherDatabase.ConnectionString, liveSessions: 2);

        Stopwatch invalidationWatch = Stopwatch.StartNew();
        await InvalidateTargetSessionsAsync(targetDatabase.ConnectionString);
        invalidationWatch.Stop();
        output.WriteLine($"Scoped synthetic invalidation commit: {invalidationWatch.ElapsedMilliseconds} ms.");

        (long targetGeneration, long targetLive) = await ReadSyntheticStateAsync(targetDatabase.ConnectionString);
        (long otherGeneration, long otherLive) = await ReadSyntheticStateAsync(otherDatabase.ConnectionString);
        Assert.Equal(2L, targetGeneration);
        Assert.Equal(0L, targetLive);
        Assert.Equal(1L, otherGeneration);
        Assert.Equal(2L, otherLive);

        // Real measured small retrieve/re-route against the target database.
        TimeSpan measured = await SchoolCutoverRehearsal.MeasureSmallDatabaseRetrieveAsync(
            targetDatabase.ConnectionString);
        output.WriteLine($"Measured small synthetic retrieve: {measured.TotalMilliseconds:0} ms.");
        Assert.True(measured > TimeSpan.Zero);

        SchoolCutoverRehearsalSessionProof proof = new(
            TargetTenantId: "synthetic-target",
            OtherTenantId: "synthetic-other",
            TargetAccessGenerationBefore: 1,
            TargetAccessGenerationAfter: targetGeneration,
            TargetLiveSessionsBefore: 3,
            TargetLiveSessionsAfter: targetLive,
            OtherAccessGenerationBefore: 1,
            OtherAccessGenerationAfter: otherGeneration,
            OtherLiveSessionsBefore: 2,
            OtherLiveSessionsAfter: otherLive);

        SchoolCutoverRehearsalReport report = SchoolCutoverRehearsal.Build(
            ReadyInput() with { MeasuredRollbackDuration = measured, SessionProof = proof }, Now);

        Assert.Equal(measured, report.Evidence.RollbackDuration);
        Assert.True(report.IsRehearsalReady, string.Join(", ", report.GateDecision.Blockers));
        Assert.False(report.AuthorizesProductionCutover);
    }

    private static SchoolCutoverRehearsalInput ReadyInput() => new()
    {
        ActiveDirecteurCount = 1,
        LoginCodeAvailableToAuthorizedUsers = true,
        Offices =
        [
            new SchoolCutoverRehearsalOffice("office-1", true),
            new SchoolCutoverRehearsalOffice("office-2", true),
        ],
        Imports =
        [
            new SchoolCutoverRehearsalImport("import-1", SchoolImportDisposition.Completed),
            new SchoolCutoverRehearsalImport("import-2", SchoolImportDisposition.CancelledExplicitly),
        ],
        OpenImportsResolvedByExplicitAgreement = true,
        LegacyInstitutionIdMatchesPermanentId = true,
        PreCutoverDraftRestoreVerified = true,
        WritesStoppedAtUtc = Now.AddMinutes(-30),
        LastCompletedWriteAtUtc = Now.AddMinutes(-31),
        InFlightRequestsDrained = true,
        BackgroundTaskStatesRecorded = true,
        ComparisonFingerprintRecorded = true,
        BaselineCountsRecorded = true,
        AdoptPreviewTargetConfirmed = true,
        ComparisonDifferenceCount = 2,
        ExplainedComparisonDifferenceCount = 2,
        BackupRestoreVerified = true,
        DecisionOwnerId = Owner,
        RollbackRehearsed = true,
        MeasuredRollbackDuration = TimeSpan.FromMinutes(10),
        LastSafeRollbackPointUtc = Now.AddMinutes(20),
        RollbackWindowEndsAtUtc = Now.AddHours(2),
        SessionProof = ValidProofByGeneration(),
    };

    private static SchoolCutoverRehearsalSessionProof ValidProofByGeneration() => new(
        TargetTenantId: "synthetic-target",
        OtherTenantId: "synthetic-other",
        TargetAccessGenerationBefore: 1,
        TargetAccessGenerationAfter: 2,
        TargetLiveSessionsBefore: 3,
        TargetLiveSessionsAfter: 0,
        OtherAccessGenerationBefore: 1,
        OtherAccessGenerationAfter: 1,
        OtherLiveSessionsBefore: 2,
        OtherLiveSessionsAfter: 2);

    private static SchoolCutoverRehearsalSessionProof ValidProofByRevocation() => new(
        TargetTenantId: "synthetic-target",
        OtherTenantId: "synthetic-other",
        TargetAccessGenerationBefore: 1,
        TargetAccessGenerationAfter: 1,
        TargetLiveSessionsBefore: 3,
        TargetLiveSessionsAfter: 0,
        OtherAccessGenerationBefore: 1,
        OtherAccessGenerationAfter: 1,
        OtherLiveSessionsBefore: 2,
        OtherLiveSessionsAfter: 2);

    private static SchoolCutoverRehearsalRollbackFacts ReadyRollbackFactsBeforeWrites() => new()
    {
        WritesOpened = false,
        DestinationVerified = true,
        PreviousServerClientPairAvailable = true,
        SchemaRestoreRequired = false,
        ActiveTenantCount = 1,
        TargetsSingleDestinationLegacyPair = true,
    };

    private static SchoolCutoverRehearsalRollbackFacts ReadyRollbackFactsAfterWrites(
        int newWritesSinceCutover, int newWritesRecovered) => new()
    {
        WritesOpened = true,
        DestinationVerified = true,
        PreviousServerClientPairAvailable = true,
        SchemaRestoreRequired = false,
        AffectedWritesStopped = true,
        PostCutoverStatePreserved = true,
        PostCutoverOperationsInventoried = true,
        ReconciliationPlanRecorded = true,
        NewWritesSinceCutover = newWritesSinceCutover,
        NewWritesRecovered = newWritesRecovered,
        ActiveTenantCount = 1,
        TargetsSingleDestinationLegacyPair = true,
    };

    private static async Task SeedSyntheticSessionsAsync(string connectionString, int liveSessions)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE public.rehearsal_generation(tenant_tag text PRIMARY KEY, generation bigint NOT NULL);
            CREATE TABLE public.rehearsal_sessions(id uuid PRIMARY KEY, access_generation bigint NOT NULL, revoked boolean NOT NULL DEFAULT FALSE);
            INSERT INTO public.rehearsal_generation VALUES ('synthetic', 1);
            """;
        await command.ExecuteNonQueryAsync();
        for (int i = 0; i < liveSessions; i++)
        {
            await using NpgsqlCommand insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO public.rehearsal_sessions(id, access_generation) VALUES (@id, 1);";
            insert.Parameters.AddWithValue("id", Guid.NewGuid());
            await insert.ExecuteNonQueryAsync();
        }
    }

    private static async Task InvalidateTargetSessionsAsync(string connectionString)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
        await using (NpgsqlCommand raise = new(
            "UPDATE public.rehearsal_generation SET generation = generation + 1; UPDATE public.rehearsal_sessions SET revoked = TRUE WHERE NOT revoked;",
            connection, transaction))
        {
            await raise.ExecuteNonQueryAsync();
        }

        await transaction.CommitAsync();
    }

    private static async Task<(long Generation, long LiveSessions)> ReadSyntheticStateAsync(string connectionString)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT (SELECT generation FROM public.rehearsal_generation LIMIT 1),
                   (SELECT count(*) FROM public.rehearsal_sessions WHERE NOT revoked);
            """;
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return (reader.GetInt64(0), reader.GetInt64(1));
    }
}
