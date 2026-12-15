using Pencil2.Infrastructure.Data;

namespace Pencil2.Migrator.Schools.Setup;

/// <summary>
/// Orchestrates steps 3, 4, 5 and 7 of school provisioning (spec §3.2) on
/// top of the existing migrator engine. Step ownership stays split:
/// steps 1-2 (registry reservation, database creation, grants) and step 6
/// (first directeur) belong to other components; step 8 (activation) is the
/// registry component's. This orchestrator only sequences the steps it owns
/// and stops at the first failure, so a resumed run re-enters at the failed
/// step — every step is idempotent and re-checks live state before writing.
///
/// Construction is deliberately light: the schema applicator defaults to the
/// existing <c>PostgresSchemaApplicator</c> wrapper, the grant applier is
/// injected by the grants component (null means "grants handled outside;
/// step 4 reports that explicitly"), and the clock defaults to the system
/// clock (tests inject a fixed one).
/// </summary>
public sealed class SchoolSetupService
{
    private readonly ISchoolSchemaApplicator _schemaApplicator;
    private readonly ISchoolGrantApplier? _grantApplier;

    /// <summary>Creates the orchestrator; every argument is optional.</summary>
    /// <param name="schemaApplicator">Step-3 engine; defaults to <see cref="PostgresSchoolSchemaApplicator"/>.</param>
    /// <param name="grantApplier">Step-4 grants hook owned by the grants component; null when grants ran in steps 1-2.</param>
    /// <param name="clock">Clock for year resolution and timestamped rows; defaults to <see cref="TimeProvider.System"/>.</param>
    public SchoolSetupService(
        ISchoolSchemaApplicator? schemaApplicator = null,
        ISchoolGrantApplier? grantApplier = null,
        TimeProvider? clock = null)
    {
        _schemaApplicator = schemaApplicator ?? new PostgresSchoolSchemaApplicator();
        _grantApplier = grantApplier;
        Clock = clock ?? TimeProvider.System;
    }

    /// <summary>Clock used for school-year resolution and provisioning timestamps.</summary>
    public TimeProvider Clock { get; }

    /// <summary>Step 3: gate (destination + identity + history/drift dry run), then apply the schema.</summary>
    public Task<SchoolSchemaStepResult> ApplySchemaStepAsync(
        SchoolSetupPlan plan,
        CancellationToken ct = default) =>
        SchoolSchemaStep.ApplyAsync(plan, _schemaApplicator, ct);

    /// <summary>
    /// Step 4: fix the in-database tenant identity, invoke the injected
    /// grant applier when supplied, and ensure the tenant file roots.
    /// </summary>
    public Task<SchoolOwnershipStepResult> FixOwnershipStepAsync(
        SchoolSetupPlan plan,
        CancellationToken ct = default) =>
        SchoolOwnershipStep.FixAsync(plan, _grantApplier, ct);

    /// <summary>
    /// Step 5: EF reference seeding on the provisioning connection (existing
    /// lookup seeder + official rule provisioner + calendar year + document
    /// identity), followed by the config-version singleton initialization.
    /// The config row is ensured only after the EF seeding succeeds, so a
    /// refused seed never leaves operational state behind.
    /// </summary>
    public async Task<SchoolReferenceStepResult> SeedReferencesStepAsync(
        SchoolSetupPlan plan,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        List<string> planErrors = [.. plan.Validate(Clock)];
        if (planErrors.Count > 0)
        {
            return SchoolReferenceStepResult.Failed(
                schoolYear: string.Empty,
                errors: planErrors.Select(static error => $"{SchoolSetupErrorCodes.PlanInvalid}: {error}").ToList());
        }

        _ = plan.ResolveSchoolYear(Clock);
        SchoolReferenceStepResult seeded;
        await using (Pencil2DbContext db = PostgresMigrationContext.Create(plan.ProvisioningConnectionString))
        {
            seeded = await SchoolReferenceSeeder.SeedAsync(db, plan, Clock, ct).ConfigureAwait(false);
        }

        if (!seeded.Succeeded)
        {
            return seeded;
        }

        SchoolConfigStateResult config = await SchoolTenantIdentity
            .EnsureConfigStateAsync(plan.ProvisioningConnectionString, Clock, ct)
            .ConfigureAwait(false);
        if (!config.Succeeded)
        {
            return seeded with
            {
                Succeeded = false,
                Errors = [config.Detail ?? $"{SchoolSetupErrorCodes.DatabaseFailed}: Config version singleton was not initialized."],
            };
        }

        return seeded with
        {
            ConfigStateInserted = config.Inserted,
            ConfigStateVersion = config.Version,
        };
    }

    /// <summary>
    /// Step 7: independent read-only readiness checks (runtime connection,
    /// schema head, tenant identity, first directeur, calendar, references,
    /// rule set, document identity, config row, file roots, and a verified
    /// trial backup of this tenant and destination). Call only after
    /// step 6 created the first directeur; failures name the resume step.
    /// The backup check fails closed when no matching evidence is configured,
    /// so activation is impossible until a real backup of this tenant succeeds.
    /// </summary>
    public Task<SchoolReadinessReport> VerifyReadinessStepAsync(
        SchoolSetupPlan plan,
        CancellationToken ct = default) =>
        SchoolReadinessVerifier.VerifyAsync(plan, Clock, ct);

    /// <summary>
    /// Runs steps 3 → 4 → 5 in order, stopping at the first failure. Step 6
    /// (first directeur, another component) must run next; step 7 is then
    /// verified separately via <see cref="VerifyReadinessStepAsync"/> because
    /// it depends on step 6's output.
    /// </summary>
    public async Task<SchoolProvisioningReport> RunStepsThroughReferencesAsync(
        SchoolSetupPlan plan,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        SchoolSchemaStepResult schema = await ApplySchemaStepAsync(plan, ct).ConfigureAwait(false);
        if (!schema.Succeeded)
        {
            return new SchoolProvisioningReport(
                Succeeded: false,
                Schema: schema,
                Ownership: null,
                References: null,
                FailedStep: SchoolSetupStep.Schema,
                Errors: schema.Errors);
        }

        SchoolOwnershipStepResult ownership = await FixOwnershipStepAsync(plan, ct).ConfigureAwait(false);
        if (!ownership.Succeeded)
        {
            return new SchoolProvisioningReport(
                Succeeded: false,
                Schema: schema,
                Ownership: ownership,
                References: null,
                FailedStep: SchoolSetupStep.Ownership,
                Errors: ownership.Errors);
        }

        SchoolReferenceStepResult references = await SeedReferencesStepAsync(plan, ct).ConfigureAwait(false);
        if (!references.Succeeded)
        {
            return new SchoolProvisioningReport(
                Succeeded: false,
                Schema: schema,
                Ownership: ownership,
                References: references,
                FailedStep: SchoolSetupStep.References,
                Errors: references.Errors);
        }

        return new SchoolProvisioningReport(
            Succeeded: true,
            Schema: schema,
            Ownership: ownership,
            References: references,
            FailedStep: null,
            Errors: []);
    }
}
