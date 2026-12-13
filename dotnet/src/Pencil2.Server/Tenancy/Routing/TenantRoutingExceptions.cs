namespace Pencil2.Server.Tenancy.Routing;

/// <summary>
/// No routing row exists for the supplied login code or tenant id. The
/// message is deliberately generic: it never echoes the supplied code.
/// </summary>
public sealed class TenantNotFoundException : Exception
{
    public const string DefaultErrorCode = "TENANT_NOT_FOUND";

    public TenantNotFoundException()
        : base("Tenant was not found.")
    {
    }

    public TenantNotFoundException(string message)
        : base(message)
    {
    }

    public TenantNotFoundException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal TenantNotFoundException(string message, Guid? tenantId, string? loginCode)
        : base(message)
    {
        TenantId = tenantId;
        LoginCode = loginCode;
    }

    /// <summary>Machine-readable error code for later HTTP mapping.</summary>
    public string ErrorCode => DefaultErrorCode;

    /// <summary>The looked-up tenant id, when resolution was by tenant id.</summary>
    public Guid? TenantId { get; }

    /// <summary>The normalized login code, when resolution was by login code.</summary>
    public string? LoginCode { get; }
}

/// <summary>
/// The tenant exists but its registry status is not exactly <c>Active</c>
/// (including <c>Suspended</c>, <c>Maintenance</c>, <c>Provisioning</c> and any
/// unknown future status). Routing fails closed; no credential is resolved.
/// </summary>
public sealed class TenantNotActiveException : Exception
{
    public const string DefaultErrorCode = "TENANT_NOT_ACTIVE";

    public TenantNotActiveException()
        : base("Tenant is not active.")
    {
    }

    public TenantNotActiveException(string message)
        : base(message)
    {
    }

    public TenantNotActiveException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal TenantNotActiveException(string message, Guid tenantId, string status)
        : base(message)
    {
        TenantId = tenantId;
        Status = status;
    }

    /// <summary>Machine-readable error code for later HTTP mapping.</summary>
    public string ErrorCode => DefaultErrorCode;

    /// <summary>The tenant whose status blocked routing.</summary>
    public Guid TenantId { get; }

    /// <summary>The registry status observed for the tenant. For operator/mapping use only; the message stays generic.</summary>
    public string Status { get; } = string.Empty;
}

/// <summary>
/// The tenant registry (the <c>registry.routing</c> view) could not be read
/// live, or returned inconsistent routing rows. There is no grace period and
/// no fallback destination: callers must not start new school work and should
/// surface this as HTTP 503.
/// </summary>
public sealed class TenantRegistryUnavailableException : Exception
{
    public const string DefaultErrorCode = "TENANT_REGISTRY_UNAVAILABLE";

    /// <summary>HTTP status this failure maps to at the HTTP boundary.</summary>
    public const int HttpStatusCode = 503;

    public TenantRegistryUnavailableException()
        : base("Tenant registry is unavailable.")
    {
    }

    public TenantRegistryUnavailableException(string message)
        : base(message)
    {
    }

    public TenantRegistryUnavailableException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Machine-readable error code for later HTTP mapping.</summary>
    public string ErrorCode => DefaultErrorCode;

    /// <summary>HTTP status this failure maps to at the HTTP boundary.</summary>
    public int StatusCode => HttpStatusCode;
}

/// <summary>
/// The trusted credential resolver could not produce a connection string for
/// the registry's credential reference/version. The message never contains
/// the credential reference or any connection-string material. Surface as 503.
/// </summary>
public sealed class TenantCredentialResolutionException : Exception
{
    public const string DefaultErrorCode = "TENANT_CREDENTIAL_UNAVAILABLE";

    /// <summary>HTTP status this failure maps to at the HTTP boundary.</summary>
    public const int HttpStatusCode = 503;

    public TenantCredentialResolutionException()
        : base("Tenant credentials are unavailable.")
    {
    }

    public TenantCredentialResolutionException(string message)
        : base(message)
    {
    }

    public TenantCredentialResolutionException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal TenantCredentialResolutionException(string message, Guid tenantId, Exception? innerException)
        : base(message, innerException)
    {
        TenantId = tenantId;
    }

    /// <summary>Machine-readable error code for later HTTP mapping.</summary>
    public string ErrorCode => DefaultErrorCode;

    /// <summary>HTTP status this failure maps to at the HTTP boundary.</summary>
    public int StatusCode => HttpStatusCode;

    /// <summary>The tenant whose credentials could not be resolved.</summary>
    public Guid TenantId { get; }
}

/// <summary>
/// The physical tenant database behind a resolved credential could not be
/// verified live: wrong <c>current_database()</c>, a missing/duplicate/wrong
/// singleton tenant identity in <c>school_identity.identity</c>, or a
/// <c>__EFMigrationsHistory</c> that is not exactly the compiled
/// <c>Pencil2.Infrastructure.PostgreSql</c> migration set. The destination is
/// quarantined (never repaired by rewriting identity) and no fallback is
/// tried. Surface as 503.
/// </summary>
public sealed class TenantDestinationVerificationException : Exception
{
    public const string DefaultErrorCode = "TENANT_DESTINATION_UNVERIFIED";

    /// <summary>HTTP status this failure maps to at the HTTP boundary.</summary>
    public const int HttpStatusCode = 503;

    public TenantDestinationVerificationException()
        : base("Tenant destination could not be verified.")
    {
    }

    public TenantDestinationVerificationException(string message)
        : base(message)
    {
    }

    public TenantDestinationVerificationException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    internal TenantDestinationVerificationException(string message, Guid tenantId, Exception? innerException = null)
        : base(message, innerException)
    {
        TenantId = tenantId;
    }

    /// <summary>Machine-readable error code for later HTTP mapping.</summary>
    public string ErrorCode => DefaultErrorCode;

    /// <summary>HTTP status this failure maps to at the HTTP boundary.</summary>
    public int StatusCode => HttpStatusCode;

    /// <summary>The tenant whose destination failed verification.</summary>
    public Guid TenantId { get; }
}
