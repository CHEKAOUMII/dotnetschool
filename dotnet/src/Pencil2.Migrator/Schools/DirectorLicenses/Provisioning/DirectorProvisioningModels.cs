namespace Pencil2.Migrator.Schools.DirectorLicenses.Provisioning;

/// <summary>Persisted step names of one director school-provisioning operation (unit 07).</summary>
public static class DirectorProvisioningSteps
{
    public const string ReserveIdentity = "ReserveIdentity";
    public const string EnsureTenantDatabase = "EnsureTenantDatabase";
    public const string VerifyTenantDatabaseIdentity = "VerifyTenantDatabaseIdentity";
    public const string IssueInvitation = "IssueInvitation";
    public const string Completed = "Completed";

    public static IReadOnlyList<string> All { get; } =
    [
        ReserveIdentity, EnsureTenantDatabase, VerifyTenantDatabaseIdentity, IssueInvitation,
    ];
}

/// <summary>
/// Operation/request statuses shared with the web redemption slice. These are
/// the contract spellings from contracts.md section 7: an Approved new-school
/// request becomes Provisioning (or WaitingForCredential while the trusted
/// destination credential is absent), then InvitationReady once the tenant
/// database identity is verified and the invitation is issued, and Completed
/// when the expected director redeems it.
/// </summary>
public static class DirectorProvisioningStatuses
{
    public const string Provisioning = "Provisioning";
    public const string WaitingForCredential = "WaitingForCredential";
    public const string InvitationReady = "InvitationReady";
    public const string Completed = "Completed";
}

/// <summary>Stable, secret-free error codes recorded on failed steps and returned to callers.</summary>
public static class DirectorProvisioningErrorCodes
{
    public const string InvalidRequest = "provisioning-invalid-request";
    public const string SchoolRequestNotFound = "provisioning-school-request-not-found";
    public const string SchoolRequestNotApproved = "provisioning-school-request-not-approved";
    public const string NotNewSchool = "provisioning-not-new-school";
    public const string TenantMismatch = "provisioning-tenant-mismatch";
    public const string DestinationMismatch = "provisioning-destination-mismatch";
    public const string SchoolCodeConflict = "provisioning-school-code-conflict";
    public const string CredentialMissing = "provisioning-credential-missing";
    public const string DestinationMissing = "provisioning-destination-missing";
    public const string TenantProvisionerNotConfigured = "provisioning-tenant-provisioner-not-configured";
    public const string TenantIdentityMismatch = "provisioning-tenant-identity-mismatch";
    public const string DirectorNotVerified = "provisioning-director-not-verified";
    public const string StepInProgress = "provisioning-step-in-progress";
    public const string StepFailed = "provisioning-step-failed";
    public const string InvitationAlreadyConsumed = "provisioning-invitation-already-consumed";
}

/// <summary>
/// Refusal/failure of the director provisioning workflow. The message is safe
/// to print from an operator CLI: it never carries a code, a password or a
/// connection value.
/// </summary>
public sealed class DirectorProvisioningException : Exception
{
    public DirectorProvisioningException(string errorCode, string message)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

/// <summary>
/// Trusted destination facts for one tenant database. These come from the
/// provisioner operator (environment/secret store), never from the director
/// request and never from HTTP. <see cref="CredentialRef"/> is an opaque
/// reference understood by the tenant provisioner implementation; the secret
/// it points at is resolved by that implementation, outside this workflow.
/// </summary>
public sealed record DirectorTenantProvisioningContext(
    Guid TenantId,
    Guid SchoolRequestId,
    string SchoolCode,
    string ClusterId,
    string DatabaseName,
    string CredentialRef);

/// <summary>
/// The separated trusted provisioner seam. Implementations run outside the
/// web process with a maintenance/provisioner identity (for example backed
/// by <c>SchoolDatabaseProvisioner</c> plus the school setup steps) and must
/// be idempotent/resumable: <see cref="EnsureTenantDatabaseAsync"/> may be
/// called again after an interruption and must adopt only resources proven
/// to belong to this tenant. The web server holds no DDL privilege and never
/// implements this interface.
/// </summary>
public interface IDirectorTenantDatabaseProvisioner
{
    /// <summary>Creates or resumes the tenant database, schema and grants for the context.</summary>
    Task EnsureTenantDatabaseAsync(DirectorTenantProvisioningContext context, CancellationToken ct = default);

    /// <summary>
    /// Proves the destination just ensured really is this tenant: the opened
    /// database name matches and its fixed tenant identity is the context
    /// tenant. Returns false on any mismatch (fail-closed); throws only on
    /// infrastructure errors the operator must see as a failed step.
    /// </summary>
    Task<bool> VerifyTenantDatabaseIdentityAsync(DirectorTenantProvisioningContext context, CancellationToken ct = default);
}

/// <summary>
/// One provisioning run request. Only <see cref="SchoolRequestId"/> is
/// required to poll/resume: destination facts may be supplied on any run and
/// are then persisted on the operation (later runs must match them).
/// <see cref="TenantId"/> is normally left null so the identity reserved for
/// the Approved request is resolved from the request/operation row; a
/// supplied value must match the reserved tenant. When no credential
/// reference, destination or tenant provisioner is available the run parks
/// in <c>WaitingForCredential</c> instead of issuing an invitation against
/// an unverified/default database.
/// </summary>
public sealed record DirectorSchoolProvisioningRequest
{
    public required Guid SchoolRequestId { get; init; }
    public Guid? TenantId { get; init; }
    public string? ClusterId { get; init; }
    public string? DatabaseName { get; init; }
    public string? CredentialRef { get; init; }
    public TimeSpan InvitationLifetime { get; init; } = TimeSpan.FromHours(72);

    /// <summary>
    /// Replaces an outstanding (or expired) invitation with a fresh one for
    /// the same request/operation, without re-provisioning the tenant. A
    /// consumed invitation is never replaced.
    /// </summary>
    public bool ReissueInvitation { get; init; }
}

/// <summary>
/// Secret-free outcome of one provisioning run. <see cref="PlaintextCode"/>
/// is present only on the run that newly issued the invitation, for the
/// single out-of-band delivery to the expected director; a resumed run
/// returns the invitation id with a null code because only its fingerprint
/// is stored. <see cref="ToString"/> always redacts the code.
/// </summary>
public sealed record DirectorSchoolProvisioningResult(
    Guid OperationId,
    Guid SchoolRequestId,
    Guid TenantId,
    string Status,
    string CurrentStep,
    Guid? InvitationId,
    string? PlaintextCode,
    DateTimeOffset? InvitationExpiresAtUtc,
    Guid? AssignmentId)
{
    public override string ToString() =>
        $"DirectorSchoolProvisioningResult(OperationId={OperationId:D}, SchoolRequestId={SchoolRequestId:D}, " +
        $"TenantId={TenantId:D}, Status={Status}, CurrentStep={CurrentStep}, InvitationId={InvitationId}, " +
        $"InvitationExpiresAtUtc={InvitationExpiresAtUtc:O}, AssignmentId={AssignmentId}, PlaintextCode=<redacted>)";
}
