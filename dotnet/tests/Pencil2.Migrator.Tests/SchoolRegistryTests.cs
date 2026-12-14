using Pencil2.Migrator.Schools.Registry;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Batch 10 school-registry proof on a live synthetic PostgreSQL registry
/// database (one throwaway database per test through
/// <see cref="MigratorPostgresDatabase"/>): Provisioning reservation under the
/// login-code advisory lock, stable operation ids, conflict kinds, step
/// progress/attempts with sanitized failures, audit receipts, safe resume,
/// delivery-conditional activation, and suspend/reactivate transitions.
/// Synthetic data only; when no test PostgreSQL is configured the tests
/// return vacuously, matching the existing migrator test pattern.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class SchoolRegistryTests
{
    [Fact]
    public async Task MigrateAsyncCreatesProvisioningTablesAndIsRepeatable()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry registry = new SchoolRegistry(database.ConnectionString);
        await registry.MigrateAsync();
        await registry.MigrateAsync();

        Assert.Equal(2L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            """
            SELECT count(*) FROM information_schema.tables
            WHERE table_schema = 'registry' AND table_name IN ('provisioning_operations', 'provisioning_steps');
            """));
        Assert.True(await MigratorPostgresSql.ScalarAsync<bool>(
            database.ConnectionString,
            """
            SELECT EXISTS (
                SELECT 1 FROM pg_indexes
                WHERE schemaname = 'registry' AND indexname = 'ux_provisioning_steps_running');
            """));
    }

    [Fact]
    public async Task ReserveCreatesProvisioningTenantOperationStepAndAudit()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry registry = new SchoolRegistry(database.ConnectionString);
        await registry.MigrateAsync();
        SchoolReserveRequest request = ReserveRequest(" demo-reg ", databaseName: "school_reg");

        SchoolOperationResult result = await registry.ReserveAsync(request);

        Assert.False(result.IsReplay);
        Assert.Equal(request.OperationId, result.OperationId);
        Assert.Equal(request.TenantId, result.TenantId);
        Assert.Equal("DEMO-REG", result.LoginCodeNormalized);
        Assert.Equal("Reserve", result.Action);
        Assert.Equal("Succeeded", result.Status);
        Assert.Equal("Provisioning", result.ResultStatus);
        Assert.Equal("Provisioning", result.Tenant.Status);
        Assert.Equal(1L, result.Tenant.Revision);
        Assert.Equal(1L, result.Tenant.AccessGeneration);

        SchoolProvisioningState state = await registry.GetProvisioningStateAsync(request.TenantId);
        Assert.Equal([SchoolProvisioningStep.Reserve], state.CompletedSteps);
        Assert.Equal(SchoolProvisioningStep.CreateDatabase, state.NextStep);
        Assert.Null(state.RunningAttempt);
        Assert.Empty(state.FailedAttempts);

        Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM registry.audit_events WHERE action = 'Reserve' AND outcome = 'Succeeded';"));
        Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM registry.provisioning_steps WHERE step_key = 'Reserve' AND state = 'Succeeded';"));
    }

    [Fact]
    public async Task ReserveReplayWithSameOperationAndPayloadReturnsExistingReceipt()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry registry = new SchoolRegistry(database.ConnectionString);
        await registry.MigrateAsync();
        SchoolReserveRequest request = ReserveRequest("REPLAY-1", databaseName: "school_replay");

        SchoolOperationResult first = await registry.ReserveAsync(request);
        SchoolOperationResult sameOperation = await registry.ReserveAsync(request);
        Assert.True(sameOperation.IsReplay);
        Assert.Equal(first.OperationId, sameOperation.OperationId);
        Assert.Equal(first.Tenant.Revision, sameOperation.Tenant.Revision);

        // A fresh operation id with the identical tenant/routing payload is an
        // already-reserved replay, still without a second tenant row.
        SchoolReserveRequest retry = ReserveRequest(
            "replay-1", tenantId: request.TenantId, databaseName: "school_replay");
        SchoolOperationResult newOperation = await registry.ReserveAsync(retry);
        Assert.True(newOperation.IsReplay);
        Assert.Equal(retry.OperationId, newOperation.OperationId);

        Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM registry.tenants WHERE login_code_normalized = 'REPLAY-1';"));
    }

    [Fact]
    public async Task ReserveWithReusedOperationIdAndDifferentPayloadConflictsAndIsAudited()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry registry = new SchoolRegistry(database.ConnectionString);
        await registry.MigrateAsync();
        SchoolReserveRequest request = ReserveRequest("PAYLOAD-1", databaseName: "school_payload");
        await registry.ReserveAsync(request);

        SchoolReserveRequest mismatched = ReserveRequest(
            "PAYLOAD-2", operationId: request.OperationId, databaseName: "school_payload_2");
        SchoolRegistryConflictException conflict =
            await Assert.ThrowsAsync<SchoolRegistryConflictException>(() => registry.ReserveAsync(mismatched));
        Assert.Equal(SchoolConflictKind.OperationPayload, conflict.ConflictKind);
        Assert.Equal("operation-payload-conflict", conflict.ErrorCode);
        Assert.Equal(request.TenantId, conflict.ExistingTenantId);

        Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            """
            SELECT count(*) FROM registry.audit_events
            WHERE action = 'Reserve' AND outcome = 'Failed' AND error_code = 'operation-payload-conflict';
            """));
        Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM registry.tenants;"));
    }

    [Fact]
    public async Task ReserveCollidingLoginCodeSpellingsConflictAfterNormalization()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry registry = new SchoolRegistry(database.ConnectionString);
        await registry.MigrateAsync();
        SchoolReserveRequest first = ReserveRequest("demo-١٢٣", databaseName: "school_collide_a");
        await registry.ReserveAsync(first);

        SchoolReserveRequest colliding = ReserveRequest(" DEMO-123 ", databaseName: "school_collide_b");
        SchoolRegistryConflictException conflict = await Assert.ThrowsAsync<SchoolRegistryConflictException>(
            () => registry.ReserveAsync(colliding));
        Assert.Equal(SchoolConflictKind.LoginCode, conflict.ConflictKind);
        Assert.Equal(first.TenantId, conflict.ExistingTenantId);

        // The rejected attempt is recorded with its sanitized slug.
        Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            """
            SELECT count(*) FROM registry.provisioning_operations
            WHERE action = 'Reserve' AND status = 'Failed' AND error_code = 'login-code-conflict';
            """));
    }

    [Fact]
    public async Task ReserveConflictingDestinationTenantIdAndSchoolCodeAreClassified()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry registry = new SchoolRegistry(database.ConnectionString);
        await registry.MigrateAsync();
        SchoolReserveRequest production = ReserveRequest(
            "PROD-A",
            kind: SchoolTenantKind.Production,
            schoolCode: " sch-001 ",
            verified: new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero),
            databaseName: "school_prod_a");
        await registry.ReserveAsync(production);

        SchoolRegistryConflictException destination = await Assert.ThrowsAsync<SchoolRegistryConflictException>(
            () => registry.ReserveAsync(ReserveRequest("PROD-B", databaseName: "school_prod_a")));
        Assert.Equal(SchoolConflictKind.Destination, destination.ConflictKind);
        Assert.Equal(production.TenantId, destination.ExistingTenantId);

        SchoolRegistryConflictException tenantId = await Assert.ThrowsAsync<SchoolRegistryConflictException>(
            () => registry.ReserveAsync(ReserveRequest(
                "PROD-C", tenantId: production.TenantId, databaseName: "school_prod_c")));
        Assert.Equal(SchoolConflictKind.TenantId, tenantId.ConflictKind);

        SchoolRegistryConflictException schoolCode = await Assert.ThrowsAsync<SchoolRegistryConflictException>(
            () => registry.ReserveAsync(ReserveRequest(
                "PROD-D",
                kind: SchoolTenantKind.Production,
                schoolCode: "SCH-001",
                verified: new DateTimeOffset(2026, 1, 2, 8, 0, 0, TimeSpan.Zero),
                databaseName: "school_prod_d")));
        Assert.Equal(SchoolConflictKind.SchoolCode, schoolCode.ConflictKind);

        // Production without a verified official code is rejected before any
        // connection is opened.
        await Assert.ThrowsAsync<ArgumentException>(() => registry.ReserveAsync(ReserveRequest(
            "PROD-E", kind: SchoolTenantKind.Production, databaseName: "school_prod_e")));
        Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM registry.tenants;"));
    }

    [Fact]
    public async Task CheckConflictsIsReadOnlyAndReportsExistingIdentities()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry registry = new SchoolRegistry(database.ConnectionString);
        await registry.MigrateAsync();

        SchoolConflictCheckResult clean = await registry.CheckConflictsAsync(new SchoolConflictProbe
        {
            LoginCode = "plan-a",
            TenantKind = SchoolTenantKind.Trial,
            ClusterId = "cluster-synthetic",
            DatabaseName = "school_plan",
        });
        Assert.True(clean.CanReserve);
        Assert.Equal("PLAN-A", clean.LoginCodeNormalized);
        Assert.Empty(clean.Conflicts);
        Assert.Equal(0L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM registry.tenants;"));
        Assert.Equal(0L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM registry.provisioning_operations;"));
        Assert.Equal(0L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM registry.audit_events;"));

        await registry.ReserveAsync(ReserveRequest("PLAN-A", databaseName: "school_plan"));
        SchoolConflictCheckResult dirty = await registry.CheckConflictsAsync(new SchoolConflictProbe
        {
            LoginCode = "PLAN-A",
            TenantKind = SchoolTenantKind.Trial,
            ClusterId = "cluster-synthetic",
            DatabaseName = "school_plan",
        });
        Assert.False(dirty.CanReserve);
        Assert.Contains(dirty.Conflicts, c => c.Kind == "login-code");
        Assert.Contains(dirty.Conflicts, c => c.Kind == "destination");
    }

    [Fact]
    public async Task ParallelReservesForSameCodeCreateOneTenant()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry first = new SchoolRegistry(database.ConnectionString);
        SchoolRegistry second = new SchoolRegistry(database.ConnectionString);
        await first.MigrateAsync();

        async Task<object> AttemptAsync(SchoolRegistry registry, SchoolReserveRequest request)
        {
            try
            {
                return await registry.ReserveAsync(request);
            }
            catch (SchoolRegistryException ex)
            {
                return ex;
            }
        }

        object[] outcomes = await Task.WhenAll(
            AttemptAsync(first, ReserveRequest("parallel-a", databaseName: "school_par_a")),
            AttemptAsync(second, ReserveRequest("PARALLEL-A", databaseName: "school_par_b")));

        Assert.Single(outcomes, o => o is SchoolOperationResult);
        SchoolRegistryConflictException conflict =
            Assert.Single(outcomes, o => o is SchoolRegistryConflictException) as SchoolRegistryConflictException
            ?? throw new InvalidOperationException("Expected exactly one conflict outcome.");
        Assert.Equal(SchoolConflictKind.LoginCode, conflict.ConflictKind);
        Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            "SELECT count(*) FROM registry.tenants WHERE login_code_normalized = 'PARALLEL-A';"));
    }

    [Fact]
    public async Task StepsEnforceOrderAttemptsSanitizedFailureAndResume()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry registry = new SchoolRegistry(database.ConnectionString);
        await registry.MigrateAsync();
        SchoolReserveRequest reservation = ReserveRequest("steps-a", databaseName: "school_steps");
        await registry.ReserveAsync(reservation);
        Guid tenantId = reservation.TenantId;

        SchoolRegistryStateException outOfOrder = await Assert.ThrowsAsync<SchoolRegistryStateException>(
            () => registry.BeginStepAsync(StepRequest(tenantId, SchoolProvisioningStep.ApplySchema)));
        Assert.Equal("step-order", outOfOrder.ErrorCode);

        Guid beginOperation = Guid.NewGuid();
        SchoolStepAttempt running = await registry.BeginStepAsync(
            StepRequest(tenantId, SchoolProvisioningStep.CreateDatabase, beginOperation));
        Assert.Equal(1, running.AttemptNo);
        Assert.Equal("Running", running.State);

        // Replaying the begin for the same operation returns the same attempt.
        SchoolStepAttempt replay = await registry.BeginStepAsync(
            StepRequest(tenantId, SchoolProvisioningStep.CreateDatabase, beginOperation));
        Assert.Equal(running.AttemptNo, replay.AttemptNo);
        Assert.Equal("Running", replay.State);

        SchoolRegistryStateException finishedEarly = await Assert.ThrowsAsync<SchoolRegistryStateException>(
            () => registry.FailStepAsync(new SchoolStepFailureRequest
            {
                OperationId = Guid.NewGuid(),
                TenantId = tenantId,
                Step = SchoolProvisioningStep.CreateDatabase,
                Actor = "operator.synthetic",
                Reason = "synthetic registry test",
                ErrorCode = "database-create-failed",
            }));
        Assert.Equal("step-not-running", finishedEarly.ErrorCode);

        SchoolStepAttempt failed = await registry.FailStepAsync(new SchoolStepFailureRequest
        {
            OperationId = beginOperation,
            TenantId = tenantId,
            Step = SchoolProvisioningStep.CreateDatabase,
            Actor = "operator.synthetic",
            Reason = "synthetic registry test",
            ErrorCode = "database-create-failed",
            ErrorDetail = "  CREATE DATABASE failed\nwith\ttabs  ",
        });
        Assert.Equal(1, failed.AttemptNo);
        Assert.Equal("Failed", failed.State);
        Assert.Equal("database-create-failed", failed.ErrorCode);
        Assert.Equal("CREATE DATABASE failed with tabs", failed.ErrorDetail);
        Assert.NotNull(failed.FinishedAtUtc);

        SchoolProvisioningState resumed = await registry.ResumeAsync(new SchoolResumeRequest
        {
            OperationId = Guid.NewGuid(),
            LoginCode = "steps-a",
            Actor = "operator.synthetic",
            Reason = "synthetic registry test",
        });
        Assert.Equal(SchoolProvisioningStep.CreateDatabase, resumed.NextStep);
        Assert.Equal([SchoolProvisioningStep.Reserve], resumed.CompletedSteps);
        SchoolStepAttempt failedAttempt = Assert.Single(resumed.FailedAttempts);
        Assert.Equal(1, failedAttempt.AttemptNo);
        Assert.Equal("database-create-failed", failedAttempt.ErrorCode);

        Guid retryOperation = Guid.NewGuid();
        SchoolStepAttempt second = await registry.BeginStepAsync(
            StepRequest(tenantId, SchoolProvisioningStep.CreateDatabase, retryOperation));
        Assert.Equal(2, second.AttemptNo);
        SchoolStepAttempt completed = await registry.CompleteStepAsync(
            StepRequest(tenantId, SchoolProvisioningStep.CreateDatabase, retryOperation));
        Assert.Equal("Succeeded", completed.State);
        Assert.NotNull(completed.FinishedAtUtc);

        SchoolProvisioningState state = await registry.GetProvisioningStateAsync(tenantId);
        Assert.Equal(SchoolProvisioningStep.ApplySchema, state.NextStep);
        Assert.Contains(SchoolProvisioningStep.CreateDatabase, state.CompletedSteps);

        Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            """
            SELECT count(*) FROM registry.audit_events
            WHERE action = 'StepFail' AND outcome = 'Failed' AND error_code = 'database-create-failed';
            """));
    }

    [Fact]
    public async Task BeginStepWhileAnotherAttemptRunsConflicts()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry registry = new SchoolRegistry(database.ConnectionString);
        await registry.MigrateAsync();
        SchoolReserveRequest reservation = ReserveRequest("running-a", databaseName: "school_running");
        await registry.ReserveAsync(reservation);

        await registry.BeginStepAsync(StepRequest(reservation.TenantId, SchoolProvisioningStep.CreateDatabase));
        SchoolRegistryStateException conflict = await Assert.ThrowsAsync<SchoolRegistryStateException>(
            () => registry.BeginStepAsync(StepRequest(reservation.TenantId, SchoolProvisioningStep.CreateDatabase)));
        Assert.Equal("step-already-running", conflict.ErrorCode);
    }

    [Fact]
    public async Task ActivateIsBlockedUntilStepsCompleteAndDeliveryConfirmedThenSucceedsAndReplays()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry registry = new SchoolRegistry(database.ConnectionString);
        await registry.MigrateAsync();
        SchoolReserveRequest reservation = ReserveRequest("activate-a", databaseName: "school_activate");
        await registry.ReserveAsync(reservation);
        Guid tenantId = reservation.TenantId;

        SchoolActivationRequest activation = new SchoolActivationRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = tenantId,
            Actor = "operator.synthetic",
            Reason = "synthetic registry test",
            Delivery = Delivery(),
            SchemaVersion = "0008-test",
            VerifiedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
        };

        SchoolActivationBlockedException blocked = await Assert.ThrowsAsync<SchoolActivationBlockedException>(
            () => registry.ActivateAsync(activation));
        Assert.Equal("activation-blocked", blocked.ErrorCode);
        Assert.Contains(blocked.Blockers, b => b == "step-not-succeeded:CreateDatabase");
        Assert.Contains(blocked.Blockers, b => b == "step-not-succeeded:Verify");
        Assert.Equal("Provisioning", (await registry.GetTenantAsync(tenantId))!.Status);
        Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            """
            SELECT count(*) FROM registry.provisioning_operations
            WHERE action = 'Activate' AND status = 'Failed' AND error_code = 'activation-blocked';
            """));

        foreach (SchoolProvisioningStep step in SchoolProvisioningSteps.RequiredForActivation)
        {
            await CompleteStepAsync(registry, tenantId, step);
        }

        // Missing delivery confirmation is rejected before opening a connection.
        SchoolActivationRequest withoutDelivery = new SchoolActivationRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = tenantId,
            Actor = "operator.synthetic",
            Reason = "synthetic registry test",
            Delivery = null!,
        };
        await Assert.ThrowsAsync<ArgumentException>(() => registry.ActivateAsync(withoutDelivery));
        Assert.Equal("Provisioning", (await registry.GetTenantAsync(tenantId))!.Status);

        SchoolOperationResult activated = await registry.ActivateAsync(activation with { OperationId = Guid.NewGuid() });
        // The blocked attempt used its own operation id; activate for real now.
        Assert.Equal("Active", activated.Tenant.Status);
        Assert.Equal("0008-test", activated.Tenant.SchemaVersion);
        Assert.NotNull(activated.Tenant.VerifiedAtUtc);
        Assert.Equal("delegate.synthetic", await MigratorPostgresSql.ScalarAsync<string>(
            database.ConnectionString,
            """
            SELECT delivery_recipient FROM registry.provisioning_operations
            WHERE action = 'Activate' AND status = 'Succeeded';
            """));

        SchoolOperationResult replay = await registry.ActivateAsync(activation with
        {
            OperationId = activated.OperationId,
        });
        Assert.True(replay.IsReplay);
        Assert.Equal(activated.Tenant.Revision, replay.Tenant.Revision);
        Assert.Equal(1L, await MigratorPostgresSql.ScalarAsync<long>(
            database.ConnectionString,
            """
            SELECT count(*) FROM registry.provisioning_steps
            WHERE step_key = 'Activate' AND state = 'Succeeded';
            """));
    }

    [Fact]
    public async Task SuspendBumpsAccessGenerationAndReactivateKeepsIt()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry registry = new SchoolRegistry(database.ConnectionString);
        await registry.MigrateAsync();
        SchoolReserveRequest reservation = ReserveRequest("lifecycle-a", databaseName: "school_lifecycle");
        await registry.ReserveAsync(reservation);
        Guid tenantId = reservation.TenantId;
        foreach (SchoolProvisioningStep step in SchoolProvisioningSteps.RequiredForActivation)
        {
            await CompleteStepAsync(registry, tenantId, step);
        }

        await registry.ActivateAsync(new SchoolActivationRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = tenantId,
            Actor = "operator.synthetic",
            Reason = "synthetic registry test",
            Delivery = Delivery(),
        });
        SchoolTenantSnapshot active = (await registry.GetTenantAsync(tenantId))!;
        Assert.Equal("Active", active.Status);
        Assert.Equal(1L, active.AccessGeneration);

        SchoolRegistryConflictException staleSuspend = await Assert.ThrowsAsync<SchoolRegistryConflictException>(
            () => registry.SuspendAsync(new SchoolSuspendRequest
            {
                OperationId = Guid.NewGuid(),
                TenantId = tenantId,
                Actor = "operator.synthetic",
                Reason = "synthetic registry test",
                ExpectedRevision = 1,
            }));
        Assert.Equal(SchoolConflictKind.RevisionMismatch, staleSuspend.ConflictKind);

        SchoolSuspendRequest suspend = new SchoolSuspendRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = tenantId,
            Actor = "operator.synthetic",
            Reason = "synthetic registry test",
            ExpectedRevision = active.Revision,
        };
        SchoolOperationResult suspended = await registry.SuspendAsync(suspend);
        Assert.Equal("Suspended", suspended.Tenant.Status);
        Assert.Equal(2L, suspended.Tenant.AccessGeneration);
        Assert.True(suspended.Tenant.Revision > active.Revision);

        SchoolOperationResult suspendReplay = await registry.SuspendAsync(suspend);
        Assert.True(suspendReplay.IsReplay);
        Assert.Equal(2L, suspendReplay.Tenant.AccessGeneration);

        SchoolRegistryConflictException staleReactivate = await Assert.ThrowsAsync<SchoolRegistryConflictException>(
            () => registry.ReactivateAsync(new SchoolReactivateRequest
            {
                OperationId = Guid.NewGuid(),
                TenantId = tenantId,
                Actor = "operator.synthetic",
                Reason = "synthetic registry test",
                ExpectedRevision = active.Revision,
            }));
        Assert.Equal(SchoolConflictKind.RevisionMismatch, staleReactivate.ConflictKind);

        SchoolOperationResult reactivated = await registry.ReactivateAsync(new SchoolReactivateRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = tenantId,
            Actor = "operator.synthetic",
            Reason = "synthetic registry test",
            ExpectedRevision = suspended.Tenant.Revision,
        });
        Assert.Equal("Active", reactivated.Tenant.Status);
        Assert.Equal(2L, reactivated.Tenant.AccessGeneration);
    }

    [Fact]
    public async Task SuspendProvisioningAndReactivateActiveThrowState()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry registry = new SchoolRegistry(database.ConnectionString);
        await registry.MigrateAsync();
        SchoolReserveRequest reservation = ReserveRequest("state-a", databaseName: "school_state");
        await registry.ReserveAsync(reservation);

        SchoolRegistryStateException suspend = await Assert.ThrowsAsync<SchoolRegistryStateException>(
            () => registry.SuspendAsync(new SchoolSuspendRequest
            {
                OperationId = Guid.NewGuid(),
                TenantId = reservation.TenantId,
                Actor = "operator.synthetic",
                Reason = "synthetic registry test",
            }));
        Assert.Equal("invalid-status-transition", suspend.ErrorCode);

        foreach (SchoolProvisioningStep step in SchoolProvisioningSteps.RequiredForActivation)
        {
            await CompleteStepAsync(registry, reservation.TenantId, step);
        }

        await registry.ActivateAsync(new SchoolActivationRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = reservation.TenantId,
            Actor = "operator.synthetic",
            Reason = "synthetic registry test",
            Delivery = Delivery(),
        });
        SchoolRegistryStateException reactivate = await Assert.ThrowsAsync<SchoolRegistryStateException>(
            () => registry.ReactivateAsync(new SchoolReactivateRequest
            {
                OperationId = Guid.NewGuid(),
                TenantId = reservation.TenantId,
                Actor = "operator.synthetic",
                Reason = "synthetic registry test",
            }));
        Assert.Equal("invalid-status-transition", reactivate.ErrorCode);
    }

    [Fact]
    public async Task ResumeUnknownTenantAndActiveTenantAreRejected()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        SchoolRegistry registry = new SchoolRegistry(database.ConnectionString);
        await registry.MigrateAsync();

        SchoolRegistryStateException unknown = await Assert.ThrowsAsync<SchoolRegistryStateException>(
            () => registry.ResumeAsync(new SchoolResumeRequest
            {
                OperationId = Guid.NewGuid(),
                LoginCode = "missing-a",
                Actor = "operator.synthetic",
                Reason = "synthetic registry test",
            }));
        Assert.Equal("tenant-not-found", unknown.ErrorCode);

        SchoolReserveRequest reservation = ReserveRequest("resume-active", databaseName: "school_resume_state");
        await registry.ReserveAsync(reservation);
        foreach (SchoolProvisioningStep step in SchoolProvisioningSteps.RequiredForActivation)
        {
            await CompleteStepAsync(registry, reservation.TenantId, step);
        }

        await registry.ActivateAsync(new SchoolActivationRequest
        {
            OperationId = Guid.NewGuid(),
            TenantId = reservation.TenantId,
            Actor = "operator.synthetic",
            Reason = "synthetic registry test",
            Delivery = Delivery(),
        });
        SchoolRegistryStateException active = await Assert.ThrowsAsync<SchoolRegistryStateException>(
            () => registry.ResumeAsync(new SchoolResumeRequest
            {
                OperationId = Guid.NewGuid(),
                TenantId = reservation.TenantId,
                Actor = "operator.synthetic",
                Reason = "synthetic registry test",
            }));
        Assert.Equal("tenant-not-provisioning", active.ErrorCode);
    }

    private static SchoolReserveRequest ReserveRequest(
        string loginCode,
        Guid? tenantId = null,
        Guid? operationId = null,
        string? databaseName = null,
        SchoolTenantKind kind = SchoolTenantKind.Trial,
        string? schoolCode = null,
        DateTimeOffset? verified = null) => new SchoolReserveRequest
    {
        OperationId = operationId ?? Guid.NewGuid(),
        TenantId = tenantId ?? Guid.NewGuid(),
        LoginCode = loginCode,
        TenantKind = kind,
        SchoolCode = schoolCode,
        SchoolCodeVerifiedAtUtc = verified,
        DisplayName = "Synthetic School",
        ClusterId = "cluster-synthetic",
        DatabaseName = databaseName ?? "school_" + Guid.NewGuid().ToString("N"),
        CredentialRef = "vault://synthetic",
        Actor = "operator.synthetic",
        Reason = "synthetic registry test",
    };

    private static SchoolStepExecutionRequest StepRequest(
        Guid tenantId,
        SchoolProvisioningStep step,
        Guid? operationId = null) => new SchoolStepExecutionRequest
    {
        OperationId = operationId ?? Guid.NewGuid(),
        TenantId = tenantId,
        Step = step,
        Actor = "operator.synthetic",
        Reason = "synthetic registry test",
    };

    private static SchoolDeliveryConfirmation Delivery() => new SchoolDeliveryConfirmation(
        "delegate.synthetic",
        SchoolDeliveryChannel.InPerson,
        DateTimeOffset.UtcNow.AddMinutes(-1));

    private static async Task CompleteStepAsync(
        SchoolRegistry registry,
        Guid tenantId,
        SchoolProvisioningStep step)
    {
        Guid operationId = Guid.NewGuid();
        await registry.BeginStepAsync(StepRequest(tenantId, step, operationId));
        await registry.CompleteStepAsync(StepRequest(tenantId, step, operationId));
    }
}
