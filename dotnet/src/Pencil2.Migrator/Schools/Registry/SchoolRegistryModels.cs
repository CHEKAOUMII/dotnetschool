namespace Pencil2.Migrator.Schools.Registry;

/// <summary>
/// Tenant kind stored in <c>registry.tenants.tenant_kind</c>. The stored text
/// is the enum member name; production tenants must additionally carry a
/// verified official school code (RegistrySchema check constraint).
/// </summary>
public enum SchoolTenantKind
{
    Production = 0,
    Trial = 1,
    Training = 2,
    Demo = 3,
}

/// <summary>
/// Ordered provisioning steps of multi-school spec §3.2. The numeric value is
/// the execution order: a step may only begin after every earlier step has a
/// succeeded attempt. <see cref="Reserve"/> and <see cref="Activate"/> are
/// recorded by this component itself; the middle steps are executed by the
/// integrator (database creation, schema application, identity stamping,
/// reference seeding, first Directeur) and reported through
/// <see cref="SchoolRegistry.BeginStepAsync"/> / Complete / Fail.
/// </summary>
public enum SchoolProvisioningStep
{
    Reserve = 1,
    CreateDatabase = 2,
    ApplySchema = 3,
    StampIdentity = 4,
    SeedReferenceData = 5,
    FirstDirecteur = 6,
    Verify = 7,
    Activate = 8,
}

/// <summary>
/// How the first-Directeur credentials were handed to the school delegate
/// (spec D05: in person, or through a separate secure channel). The secret
/// itself is never stored by this component; only the fact of delivery.
/// </summary>
public enum SchoolDeliveryChannel
{
    InPerson = 0,
    SeparateSecureChannel = 1,
}

/// <summary>Ordered step catalogue shared by the registry service and the integrator.</summary>
public static class SchoolProvisioningSteps
{
    /// <summary>All provisioning steps in execution order.</summary>
    public static IReadOnlyList<SchoolProvisioningStep> Ordered { get; } =
    [
        SchoolProvisioningStep.Reserve,
        SchoolProvisioningStep.CreateDatabase,
        SchoolProvisioningStep.ApplySchema,
        SchoolProvisioningStep.StampIdentity,
        SchoolProvisioningStep.SeedReferenceData,
        SchoolProvisioningStep.FirstDirecteur,
        SchoolProvisioningStep.Verify,
        SchoolProvisioningStep.Activate,
    ];

    /// <summary>
    /// Steps that must each have a succeeded attempt before activation is
    /// possible. <see cref="SchoolProvisioningStep.Reserve"/> is recorded by
    /// the reservation itself and <see cref="SchoolProvisioningStep.Activate"/>
    /// by the activation, so neither is listed here.
    /// </summary>
    public static IReadOnlyList<SchoolProvisioningStep> RequiredForActivation { get; } =
    [
        SchoolProvisioningStep.CreateDatabase,
        SchoolProvisioningStep.ApplySchema,
        SchoolProvisioningStep.StampIdentity,
        SchoolProvisioningStep.SeedReferenceData,
        SchoolProvisioningStep.FirstDirecteur,
        SchoolProvisioningStep.Verify,
    ];
}

/// <summary>
/// Immutable snapshot of one <c>registry.tenants</c> row. <see cref="Status"/>
/// and <see cref="TenantKind"/> are the stored texts
/// (<c>Provisioning</c>/<c>Active</c>/<c>Suspended</c>/<c>Maintenance</c>/
/// <c>AwaitingActivation</c>/<c>Archived</c> and
/// <c>Production</c>/<c>Trial</c>/<c>Training</c>/<c>Demo</c>).
/// </summary>
public sealed record SchoolTenantSnapshot(
    Guid TenantId,
    string LoginCodeNormalized,
    string TenantKind,
    string? SchoolCodeNormalized,
    string DisplayName,
    string Status,
    string ClusterId,
    string DatabaseName,
    string CredentialRef,
    long CredentialVersion,
    string? SchemaVersion,
    DateTimeOffset? VerifiedAtUtc,
    long AccessGeneration,
    long Revision,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Receipt of one mutating registry operation (reserve/activate/suspend/
/// reactivate). Replaying the same operation id with the same payload returns
/// the stored receipt with <see cref="IsReplay"/> set and performs no second
/// side effect.
/// </summary>
public sealed record SchoolOperationResult(
    Guid OperationId,
    Guid TenantId,
    string LoginCodeNormalized,
    string Action,
    string Status,
    string? ErrorCode,
    string? ResultStatus,
    bool IsReplay,
    SchoolTenantSnapshot Tenant);

/// <summary>One recorded attempt at one provisioning step.</summary>
public sealed record SchoolStepAttempt(
    Guid TenantId,
    Guid OperationId,
    SchoolProvisioningStep Step,
    int AttemptNo,
    string State,
    string? ErrorCode,
    string? ErrorDetail,
    string Actor,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc);

/// <summary>
/// Provisioning progress of one tenant: completed steps, the next step to run,
/// any running attempt, and the failed attempts an operator must address
/// before resuming. <see cref="NextStep"/> is the first ordered step without a
/// succeeded attempt, or <c>null</c> when every step has succeeded.
/// </summary>
public sealed record SchoolProvisioningState(
    SchoolTenantSnapshot Tenant,
    IReadOnlyList<SchoolStepAttempt> Attempts,
    IReadOnlyList<SchoolProvisioningStep> CompletedSteps,
    SchoolProvisioningStep? NextStep,
    SchoolStepAttempt? RunningAttempt,
    IReadOnlyList<SchoolStepAttempt> FailedAttempts);

/// <summary>
/// One destination/identity conflict found by a read-only conflict check or a
/// rejected reservation. <see cref="Kind"/> is one of <c>tenant-id</c>,
/// <c>login-code</c>, <c>destination</c>, <c>school-code</c>.
/// </summary>
public sealed record SchoolTargetConflict(
    string Kind,
    Guid? ExistingTenantId,
    string Message);

/// <summary>
/// Result of the read-only pre-reservation conflict check (spec §3.1
/// <c>school plan</c> writes nothing). A <c>true</c> <see cref="CanReserve"/>
/// is not a guarantee: the reservation advisory lock plus the unique indexes
/// remain the authority under concurrency.
/// </summary>
public sealed record SchoolConflictCheckResult(
    bool CanReserve,
    string LoginCodeNormalized,
    IReadOnlyList<SchoolTargetConflict> Conflicts);

/// <summary>
/// Reservation request. <see cref="OperationId"/> and <see cref="TenantId"/>
/// are caller-generated stable identities: retrying with the same operation
/// id and payload resumes the same reservation instead of creating a second
/// tenant. <see cref="LoginCode"/> may be any accepted spelling; it is
/// normalized exactly like <c>Pencil2.Contracts.Tenancy.LoginCode</c> before
/// storage or comparison. The login code never derives the database name.
/// </summary>
public sealed record SchoolReserveRequest
{
    internal byte[]? ManifestDigest { get; init; }
    /// <summary>Stable idempotency identity of this reservation call.</summary>
    public required Guid OperationId { get; init; }

    /// <summary>Stable tenant identity, also stamped into the school database later.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Login (routing) code in any accepted spelling.</summary>
    public required string LoginCode { get; init; }

    /// <summary>Tenant kind. Production requires a verified school code.</summary>
    public required SchoolTenantKind TenantKind { get; init; }

    /// <summary>Official school code (trimmed and upper-cased; required for Production).</summary>
    public string? SchoolCode { get; init; }

    /// <summary>When the official school code was verified (required for Production).</summary>
    public DateTimeOffset? SchoolCodeVerifiedAtUtc { get; init; }

    /// <summary>Short display name for administration and post-login confirmation.</summary>
    public required string DisplayName { get; init; }

    /// <summary>Hosting cluster identifier of the destination.</summary>
    public required string ClusterId { get; init; }

    /// <summary>Destination database name (unique together with the cluster).</summary>
    public required string DatabaseName { get; init; }

    /// <summary>Reference to the protected credential store (never the secret itself).</summary>
    public required string CredentialRef { get; init; }

    /// <summary>Operator identity recorded in the operation row and audit event.</summary>
    public required string Actor { get; init; }

    /// <summary>Stated reason recorded in the operation row and audit event.</summary>
    public required string Reason { get; init; }
}

/// <summary>
/// Read-only conflict probe. All identity fields are optional except the
/// login code; the check reports every conflict it finds without writing.
/// </summary>
public sealed record SchoolConflictProbe
{
    /// <summary>Login code in any accepted spelling.</summary>
    public required string LoginCode { get; init; }

    /// <summary>Prospective tenant identity, when already allocated.</summary>
    public Guid? TenantId { get; init; }

    /// <summary>Prospective tenant kind.</summary>
    public SchoolTenantKind TenantKind { get; init; } = SchoolTenantKind.Trial;

    /// <summary>Official school code to test for production uniqueness.</summary>
    public string? SchoolCode { get; init; }

    /// <summary>Prospective destination cluster, when known.</summary>
    public string? ClusterId { get; init; }

    /// <summary>Prospective destination database, when known.</summary>
    public string? DatabaseName { get; init; }
}

/// <summary>
/// Delivery fact required by activation (spec D05): who received the first
/// Directeur credentials, through which channel, and when. No secret is
/// accepted or stored here.
/// </summary>
/// <param name="Recipient">Verified delegate who received the credentials.</param>
/// <param name="Channel">In-person or separate secure channel delivery.</param>
/// <param name="DeliveredAtUtc">Moment of delivery (not in the future).</param>
public sealed record SchoolDeliveryConfirmation(
    string Recipient,
    SchoolDeliveryChannel Channel,
    DateTimeOffset DeliveredAtUtc);

/// <summary>
/// Conditional activation request. Activation only succeeds when every
/// required step has a succeeded attempt, no step is running, the tenant is
/// still provisioning, and the delivery confirmation is present.
/// </summary>
public sealed record SchoolActivationRequest
{
    /// <summary>Stable idempotency identity of this activation call.</summary>
    public required Guid OperationId { get; init; }

    /// <summary>Tenant to activate.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Operator identity recorded in the operation row and audit event.</summary>
    public required string Actor { get; init; }

    /// <summary>Stated reason recorded in the operation row and audit event.</summary>
    public required string Reason { get; init; }

    /// <summary>First-Directeur delivery confirmation (required).</summary>
    public required SchoolDeliveryConfirmation Delivery { get; init; }

    /// <summary>Verified schema version to stamp on activation (paired with <see cref="VerifiedAtUtc"/>).</summary>
    public string? SchemaVersion { get; init; }

    /// <summary>When the schema version was verified (paired with <see cref="SchemaVersion"/>).</summary>
    public DateTimeOffset? VerifiedAtUtc { get; init; }

    /// <summary>Optional optimistic-concurrency guard on <c>registry.tenants.revision</c>.</summary>
    public long? ExpectedRevision { get; init; }
}

/// <summary>Suspend request: only an <c>Active</c> tenant may be suspended.</summary>
public sealed record SchoolSuspendRequest
{
    /// <summary>Stable idempotency identity of this suspend call.</summary>
    public required Guid OperationId { get; init; }

    /// <summary>Tenant to suspend.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Operator identity recorded in the operation row and audit event.</summary>
    public required string Actor { get; init; }

    /// <summary>Stated reason recorded in the operation row and audit event.</summary>
    public required string Reason { get; init; }

    /// <summary>Optional optimistic-concurrency guard on <c>registry.tenants.revision</c>.</summary>
    public long? ExpectedRevision { get; init; }
}

/// <summary>Reactivate request: only a <c>Suspended</c> tenant may be reactivated.</summary>
public sealed record SchoolReactivateRequest
{
    /// <summary>Stable idempotency identity of this reactivation call.</summary>
    public required Guid OperationId { get; init; }

    /// <summary>Tenant to reactivate.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Operator identity recorded in the operation row and audit event.</summary>
    public required string Actor { get; init; }

    /// <summary>Stated reason recorded in the operation row and audit event.</summary>
    public required string Reason { get; init; }

    /// <summary>Optional optimistic-concurrency guard on <c>registry.tenants.revision</c>.</summary>
    public long? ExpectedRevision { get; init; }
}

/// <summary>
/// Resume request. Exactly one of <see cref="TenantId"/> / <see cref="LoginCode"/>
/// identifies the tenant whose provisioning may safely continue.
/// </summary>
public sealed record SchoolResumeRequest
{
    /// <summary>Stable idempotency identity of this resume call.</summary>
    public required Guid OperationId { get; init; }

    /// <summary>Tenant identity (alternative to <see cref="LoginCode"/>).</summary>
    public Guid? TenantId { get; init; }

    /// <summary>Login code in any accepted spelling (alternative to <see cref="TenantId"/>).</summary>
    public string? LoginCode { get; init; }

    /// <summary>Operator identity recorded in the operation row and audit event.</summary>
    public required string Actor { get; init; }

    /// <summary>Stated reason recorded in the operation row and audit event.</summary>
    public required string Reason { get; init; }
}

/// <summary>Begin/complete request for one provisioning step attempt.</summary>
public sealed record SchoolStepExecutionRequest
{
    /// <summary>Stable identity of this step execution attempt.</summary>
    public required Guid OperationId { get; init; }

    /// <summary>Tenant whose provisioning advances.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Step to execute.</summary>
    public required SchoolProvisioningStep Step { get; init; }

    /// <summary>Operator identity recorded on the attempt and in the audit event.</summary>
    public required string Actor { get; init; }

    /// <summary>Stated reason recorded in the audit event.</summary>
    public required string Reason { get; init; }
}

/// <summary>
/// Step failure report. <see cref="ErrorCode"/> must be a short lowercase slug
/// and <see cref="ErrorDetail"/> must already be sanitized (see
/// <see cref="SchoolRegistryErrors"/>); raw exception text, connection
/// strings and secrets must never be passed here.
/// </summary>
public sealed record SchoolStepFailureRequest
{
    /// <summary>Stable identity of the step execution attempt that failed.</summary>
    public required Guid OperationId { get; init; }

    /// <summary>Tenant whose provisioning failed at this step.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Step that failed.</summary>
    public required SchoolProvisioningStep Step { get; init; }

    /// <summary>Operator identity recorded on the attempt and in the audit event.</summary>
    public required string Actor { get; init; }

    /// <summary>Stated reason recorded in the audit event.</summary>
    public required string Reason { get; init; }

    /// <summary>Short lowercase error slug, e.g. <c>database-create-failed</c>.</summary>
    public required string ErrorCode { get; init; }

    /// <summary>Optional sanitized detail (control characters removed, at most 500 characters).</summary>
    public string? ErrorDetail { get; init; }
}
