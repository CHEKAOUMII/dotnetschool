namespace Pencil2.Migrator.Schools.Registry;

/// <summary>Classification of a school-registry conflict.</summary>
public enum SchoolConflictKind
{
    /// <summary>The tenant identity is already registered with different routing data.</summary>
    TenantId = 0,

    /// <summary>Another tenant already owns the normalized login code.</summary>
    LoginCode = 1,

    /// <summary>Another tenant already owns the (cluster, database) destination.</summary>
    Destination = 2,

    /// <summary>Another production tenant already owns the official school code.</summary>
    SchoolCode = 3,

    /// <summary>The operation id was already used with a different payload.</summary>
    OperationPayload = 4,

    /// <summary>An expected revision no longer matches the stored revision.</summary>
    RevisionMismatch = 5,
}

/// <summary>
/// Base type for school-registry rejections. Messages are operator-level and
/// sanitized: they carry identifiers and error slugs only, never connection
/// strings, credential material or raw database detail text.
/// </summary>
public abstract class SchoolRegistryException : Exception
{
    /// <summary>Creates the exception with a sanitized slug and message.</summary>
    protected SchoolRegistryException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    /// <summary>Short lowercase error slug stored in audit rows.</summary>
    public string ErrorCode { get; }
}

/// <summary>
/// A reservation or transition collided with existing registry state: a
/// duplicate login code, tenant identity, destination or official school
/// code, a reused operation id with a different payload, or a stale revision.
/// The rejected attempt is recorded (operation row where the operation id is
/// still free, plus an audit event) before this exception is thrown.
/// </summary>
public sealed class SchoolRegistryConflictException : SchoolRegistryException
{
    /// <summary>Creates the conflict exception.</summary>
    public SchoolRegistryConflictException(
        SchoolConflictKind conflictKind,
        string errorCode,
        string message,
        Guid? existingTenantId = null)
        : base(errorCode, message)
    {
        ConflictKind = conflictKind;
        ExistingTenantId = existingTenantId;
    }

    /// <summary>Which identity collided.</summary>
    public SchoolConflictKind ConflictKind { get; }

    /// <summary>Tenant that already owns the colliding identity, when known.</summary>
    public Guid? ExistingTenantId { get; }
}

/// <summary>
/// The tenant is missing, or its current status does not allow the requested
/// transition or step (for example stepping a tenant that is no longer
/// provisioning, or completing a step attempt that is not running).
/// </summary>
public sealed class SchoolRegistryStateException : SchoolRegistryException
{
    /// <summary>Creates the state exception.</summary>
    public SchoolRegistryStateException(string errorCode, string message)
        : base(errorCode, message)
    {
    }
}

/// <summary>
/// Activation was refused because one or more preconditions are unmet. The
/// tenant stays in its provisioning status; <see cref="Blockers"/> names each
/// missing precondition (step keys and status) without any secret material.
/// </summary>
public sealed class SchoolActivationBlockedException : SchoolRegistryException
{
    /// <summary>Creates the blocked-activation exception.</summary>
    public SchoolActivationBlockedException(IReadOnlyList<string> blockers)
        : base(
            "activation-blocked",
            "Activation is blocked: " + string.Join("; ", blockers) + ".")
    {
        Blockers = blockers;
    }

    /// <summary>Human-readable, sanitized precondition failures.</summary>
    public IReadOnlyList<string> Blockers { get; }
}
