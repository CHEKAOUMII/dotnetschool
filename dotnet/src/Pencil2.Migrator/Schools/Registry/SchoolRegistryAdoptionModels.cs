namespace Pencil2.Migrator.Schools.Registry;

/// <summary>
/// Activation request for an already-existing, adopted school database:
/// requires a succeeded <see cref="SchoolProvisioningStep.Verify"/> step and
/// proof that the pre-existing active directeur, runtime grants, verified
/// backup, and draft/permanent identity match — without creating, modifying,
/// or delivering a new directeur account.
/// </summary>
public sealed record SchoolAdoptedActivationRequest
{
    /// <summary>Stable idempotency identity of this activation call.</summary>
    public required Guid OperationId { get; init; }

    /// <summary>Adopted tenant to activate.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Operator identity recorded in the operation row and audit event.</summary>
    public required string Actor { get; init; }

    /// <summary>Stated reason recorded in the operation row and audit event.</summary>
    public required string Reason { get; init; }

    /// <summary>Verified compiled schema head stamped on activation.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Moment the adoption readiness verification completed.</summary>
    public required DateTimeOffset VerifiedAtUtc { get; init; }

    /// <summary>Confirmed that a pre-existing active directeur with a password credential exists.</summary>
    public required bool ExistingDirecteurVerified { get; init; }

    /// <summary>Number of active directeur accounts verified inside the school database.</summary>
    public required int ActiveDirecteurCount { get; init; }

    /// <summary>Confirmed that runtime role separation and PostgreSQL grants verified.</summary>
    public required bool GrantsVerified { get; init; }

    /// <summary>Confirmed that backup evidence for this tenant, database, and schema head verified.</summary>
    public required bool BackupVerified { get; init; }

    /// <summary>Confirmed that permanent TenantId and legacy drafts InstitutionId match (when used).</summary>
    public required bool DraftIdentityVerified { get; init; }

    /// <summary>Optional optimistic-concurrency guard on <c>registry.tenants.revision</c>.</summary>
    public long? ExpectedRevision { get; init; }
}

/// <summary>
/// Request to disable the registry destination during a pre-write rollback
/// (before general writes have opened), raising <c>access_generation</c> and
/// blocking routing without deleting the tenant row, identity stamp, or user accounts.
/// </summary>
public sealed record SchoolPreWriteRollbackRequest
{
    /// <summary>Stable idempotency identity of this rollback call.</summary>
    public required Guid OperationId { get; init; }

    /// <summary>Adopted tenant whose registry destination must be disabled.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>Operator identity recorded in the operation row and audit event.</summary>
    public required string Actor { get; init; }

    /// <summary>Stated reason recorded in the operation row and audit event.</summary>
    public required string Reason { get; init; }

    /// <summary>Must be false; once general writes opened, pre-write rollback is refused.</summary>
    public required bool WritesOpened { get; init; }
    public required Guid AdoptionOperationId { get; init; }
    public required string ClusterId { get; init; }
    public required string DatabaseName { get; init; }

    /// <summary>Optional optimistic-concurrency guard on <c>registry.tenants.revision</c>.</summary>
    public long? ExpectedRevision { get; init; }
}

/// <summary>Outcome of disabling a registry destination for pre-write rollback.</summary>
public sealed record SchoolPreWriteRollbackResult(
    Guid OperationId,
    Guid TenantId,
    bool RegistryDestinationFound,
    bool RoutingActive,
    string? Status,
    long? AccessGeneration,
    bool IsReplay,
    SchoolTenantSnapshot? Tenant);

/// <summary>
/// Request to rotate the tenant credential reference and increment
/// <c>credential_version</c> (raising <c>access_generation</c>). Never carries
/// any secret value — only the protected store reference.
/// </summary>
public sealed record SchoolRotateCredentialRequest
{
    /// <summary>Stable idempotency identity of this credential-rotation call.</summary>
    public required Guid OperationId { get; init; }

    /// <summary>Tenant whose credential reference/version is rotated.</summary>
    public required Guid TenantId { get; init; }

    /// <summary>New secret-free credential reference (vault/env reference).</summary>
    public required string NewCredentialRef { get; init; }

    /// <summary>Operator identity recorded in the audit event.</summary>
    public required string Actor { get; init; }

    /// <summary>Stated reason recorded in the audit event.</summary>
    public required string Reason { get; init; }

    /// <summary>Optional optimistic-concurrency guard on <c>registry.tenants.revision</c>.</summary>
    public long? ExpectedRevision { get; init; }

    /// <summary>Optional optimistic-concurrency guard on <c>registry.tenants.credential_version</c>.</summary>
    public long? ExpectedCredentialVersion { get; init; }
}

/// <summary>Outcome of rotating a tenant credential reference and version.</summary>
public sealed record SchoolRotateCredentialResult(
    Guid OperationId,
    Guid TenantId,
    string NewCredentialRef,
    long CredentialVersion,
    long AccessGeneration,
    bool IsReplay,
    SchoolTenantSnapshot Tenant);
