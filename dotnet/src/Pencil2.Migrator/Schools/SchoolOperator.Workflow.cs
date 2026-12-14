using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Migrator.Schools.Database;
using Pencil2.Migrator.Schools.Director;
using Pencil2.Migrator.Schools.Registry;
using Pencil2.Migrator.Schools.Setup;

namespace Pencil2.Migrator.Schools;

internal sealed partial class SchoolOperator
{
    private SchoolSetupPlan Plan => new(school.TenantId, school.DatabaseName, Target, school.Name,
        environment.Storage, Runtime, school.SchoolCode, school.Year, school.Kind, school.Code);

    private SchoolDirectorProvisioner Director => new(SchoolConnections.Factory(Target),
        new PasswordHasher(), TimeProvider.System, new SyntheticSchoolDirectorDeliveryChannel());

    private async Task<string> RunLockedAsync(string action, NpgsqlConnection gate,
        Action<SchoolProvisioningStep>? checkpoint, CancellationToken ct)
    {
        var registry = new SchoolRegistry(environment.Registry);
        byte[] digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(school));
        if (action == "provision")
        {
            await registry.ReserveAsync(new SchoolReserveRequest
            {
                OperationId = school.OperationId, TenantId = school.TenantId, LoginCode = school.Code,
                ManifestDigest = digest,
                TenantKind = Enum.Parse<SchoolTenantKind>(school.Kind), SchoolCode = school.SchoolCode,
                DisplayName = school.Name, ClusterId = Cluster, DatabaseName = school.DatabaseName,
                CredentialRef = school.CredentialRef, Actor = school.Actor, Reason = school.Reason,
            }, ct).ConfigureAwait(false);
        }
        if (action is "provision" or "resume")
        {
            await using var binding = gate.CreateCommand();
            binding.CommandText = """
                SELECT manifest_digest = $1 FROM registry.provisioning_operations
                WHERE operation_id = $2 AND tenant_id = $3 AND action = 'Reserve' AND status = 'Succeeded'
                """;
            binding.Parameters.AddWithValue(digest);
            binding.Parameters.AddWithValue(school.OperationId);
            binding.Parameters.AddWithValue(school.TenantId);
            if (await binding.ExecuteScalarAsync(ct).ConfigureAwait(false) is not true)
            {
                throw new InvalidOperationException("Original manifest required for resume.");
            }
            if (action == "provision") { checkpoint?.Invoke(SchoolProvisioningStep.Reserve); }
        }

        var state = await registry.GetProvisioningStateAsync(school.TenantId, ct).ConfigureAwait(false);
        var tenant = state.Tenant;
        if (tenant.LoginCodeNormalized != school.Code || tenant.DatabaseName != school.DatabaseName ||
            tenant.ClusterId != Cluster || tenant.TenantKind != school.Kind || tenant.CredentialRef != school.CredentialRef ||
            tenant.DisplayName != school.Name || !string.Equals(tenant.SchoolCodeNormalized, school.SchoolCode, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Manifest does not match the reservation.");
        }

        if (action == "suspend")
        {
            return (await registry.SuspendAsync(new SchoolSuspendRequest
            {
                OperationId = school.OperationId, TenantId = school.TenantId,
                Actor = school.Actor, Reason = school.Reason,
            }, ct).ConfigureAwait(false)).Tenant.Status;
        }
        if (state.CompletedSteps.Contains(SchoolProvisioningStep.CreateDatabase))
        {
            await using var admin = new NpgsqlSchoolDatabaseSqlExecutor(environment.Maintenance);
            await SchoolDatabaseProvisioner.VerifyDatabaseOwnershipAsync(admin, Resources, ct).ConfigureAwait(false);
        }
        if (action == "reissue")
        {
            if (tenant.Status is not ("Provisioning" or "Active")) { throw new InvalidOperationException(); }
            await VerifyRuntimeAsync(ct).ConfigureAwait(false);
            await Director.ReissueAsync(new SchoolDirectorReissueRequest(school.TenantId,
                school.OperationId.ToString("N"), school.Actor, school.Reason, school.Director, school.Director), ct)
                .ConfigureAwait(false);
            await DeliveryAsync(ct).ConfigureAwait(false);
            return tenant.Status;
        }
        if (action == "reactivate")
        {
            await VerifyAsync(ct).ConfigureAwait(false);
            return (await registry.ReactivateAsync(new SchoolReactivateRequest
            {
                OperationId = school.OperationId, TenantId = school.TenantId,
                Actor = school.Actor, Reason = school.Reason,
            }, ct).ConfigureAwait(false)).Tenant.Status;
        }
        if (action == "verify")
        {
            await VerifyAsync(ct).ConfigureAwait(false);
            return tenant.Status;
        }
        if (action is not ("resume" or "provision") ||
            state.Attempts.Single(a => a.Step == SchoolProvisioningStep.Reserve).OperationId != school.OperationId)
        {
            throw new InvalidOperationException("Original provisioning operation required.");
        }
        if (tenant.Status == "Active")
        {
            await VerifyRuntimeAsync(ct).ConfigureAwait(false);
            return tenant.Status;
        }
        if (tenant.Status != "Provisioning") { throw new InvalidOperationException(); }

        foreach (var step in SchoolProvisioningSteps.RequiredForActivation.Except(state.CompletedSteps))
        {
            var request = new SchoolStepExecutionRequest
            {
                OperationId = school.OperationId, TenantId = school.TenantId, Step = step,
                Actor = school.Actor, Reason = school.Reason,
            };
            await registry.BeginStepAsync(request, ct).ConfigureAwait(false);
            try
            {
                await ExecuteStepAsync(step, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var error = SchoolRegistryErrors.Sanitize(ex);
                await registry.FailStepAsync(new SchoolStepFailureRequest
                {
                    OperationId = school.OperationId, TenantId = school.TenantId, Step = step,
                    Actor = school.Actor, Reason = school.Reason, ErrorCode = error.ErrorCode, ErrorDetail = error.Detail,
                }, ct).ConfigureAwait(false);
                throw;
            }
            await registry.CompleteStepAsync(request, ct).ConfigureAwait(false);
            checkpoint?.Invoke(step);
        }

        await VerifyAsync(ct).ConfigureAwait(false);
        var delivery = await DeliveryAsync(ct).ConfigureAwait(false);
        await using var ping = new NpgsqlCommand("SELECT 1", gate);
        await ping.ExecuteScalarAsync(ct).ConfigureAwait(false);
        var activation = await registry.ActivateAsync(new SchoolActivationRequest
        {
            OperationId = Guid.NewGuid(), TenantId = school.TenantId, Actor = school.Actor,
            Reason = school.Reason, Delivery = delivery, ExpectedRevision = tenant.Revision,
            SchemaVersion = SchoolReadinessVerifier.CompiledMigrationIds.Order(StringComparer.Ordinal).Last(),
            VerifiedAtUtc = DateTimeOffset.UtcNow,
        }, ct).ConfigureAwait(false);
        checkpoint?.Invoke(SchoolProvisioningStep.Activate);
        return activation.Tenant.Status;
    }

    private async Task ExecuteStepAsync(SchoolProvisioningStep step, CancellationToken ct)
    {
        var setup = new SchoolSetupService();
        switch (step)
        {
            case SchoolProvisioningStep.CreateDatabase:
                await CreateDatabaseAsync(ct).ConfigureAwait(false);
                return;
            case SchoolProvisioningStep.ApplySchema:
                var schema = await setup.ApplySchemaStepAsync(Plan, ct).ConfigureAwait(false);
                if (!schema.Succeeded) { throw new InvalidOperationException("Schema check failed."); }
                return;
            case SchoolProvisioningStep.StampIdentity:
                var ownership = await setup.FixOwnershipStepAsync(Plan, ct).ConfigureAwait(false);
                if (!ownership.Succeeded) { throw new InvalidOperationException("Ownership check failed."); }
                await GrantAsync(ct).ConfigureAwait(false);
                return;
            case SchoolProvisioningStep.SeedReferenceData:
                var seed = await setup.SeedReferencesStepAsync(Plan, ct).ConfigureAwait(false);
                if (!seed.Succeeded) { throw new InvalidOperationException("Reference seeding failed."); }
                return;
            case SchoolProvisioningStep.FirstDirecteur:
                await Director.ProvisionAsync(new SchoolDirectorProvisionRequest(school.TenantId,
                    school.OperationId.ToString("N"), school.Actor, school.Reason, school.Director, null, null,
                    true, school.Director), ct).ConfigureAwait(false);
                return;
            case SchoolProvisioningStep.Verify:
                await VerifyAsync(ct).ConfigureAwait(false);
                return;
            default:
                throw new InvalidOperationException();
        }
    }

    private async Task VerifyAsync(CancellationToken ct)
    {
        await VerifyRuntimeAsync(ct).ConfigureAwait(false);
        var report = await new SchoolSetupService().VerifyReadinessStepAsync(Plan, ct).ConfigureAwait(false);
        if (!report.Passed)
        {
            throw new InvalidOperationException(string.Join(",", report.Checks.Where(c => !c.Passed).Select(c => c.Name)));
        }
    }

    private async Task<SchoolDeliveryConfirmation> DeliveryAsync(CancellationToken ct)
    {
        await using var db = PostgresMigrationContext.Create(Target);
        var user = await db.Users.AsNoTracking().SingleAsync(ct).ConfigureAwait(false);
        if (user.Name != school.Director || user.Disabled || !user.MustChangePassword ||
            user.TemporaryPasswordExpiresAtUtc is not DateTime expiry || expiry <= DateTime.UtcNow)
        {
            throw new InvalidOperationException("Director credential unavailable.");
        }
        string key = SchoolDirectorTemporaryPasswordPolicy.OperationIdSettingKey(user.Id);
        string? operation = await db.Settings.Where(s => s.Key == key).Select(s => s.Value).SingleAsync(ct).ConfigureAwait(false);
        string reason = SchoolDirectorProvisioner.DeliveryReasonPrefix + operation;
        string id = user.Id.ToString(CultureInfo.InvariantCulture);
        var audit = await db.AuditLog.AsNoTracking().SingleAsync(a => a.EntityId == id &&
            a.EntityType == SchoolDirectorProvisioner.DeliveryEntityType && a.Reason == reason, ct).ConfigureAwait(false);
        using var json = JsonDocument.Parse(audit.AfterJson ?? throw new InvalidOperationException());
        var proof = json.RootElement;
        if (!proof.GetProperty("Delivered").GetBoolean() || proof.GetProperty("TenantId").GetGuid() != school.TenantId ||
            proof.GetProperty("RecipientReference").GetString() != school.Director ||
            proof.GetProperty("ChannelKind").GetString() != SyntheticSchoolDirectorDeliveryChannel.SyntheticChannelKind)
        {
            throw new InvalidOperationException("No matching synthetic delivery.");
        }
        return new SchoolDeliveryConfirmation(school.Director, SchoolDeliveryChannel.SeparateSecureChannel,
            new DateTimeOffset(audit.UtcAt, TimeSpan.Zero));
    }
}
