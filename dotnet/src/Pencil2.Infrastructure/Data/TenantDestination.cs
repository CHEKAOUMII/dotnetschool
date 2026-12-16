using Npgsql;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// Immutable, non-swappable routing destination for one school tenant operation:
/// the tenant identity, its physical database on a cluster, the access generation
/// and registry revision observed when the routing decision was made, the credential
/// version the data source was built with, and the verified data source itself.
/// Ownership of <see cref="DataSource"/> depends on <see cref="IsSharedSource"/>:
/// router-issued destinations share one source per route fingerprint, owned and
/// disposed by the router when the fingerprint changes, and callers must not
/// dispose it; destinations built manually by older call paths remain
/// caller-owned (disposing twice stays harmless). <see cref="ToString"/> never
/// includes connection-string or credential material from the data source. A
/// destination snapshot is single-operation: when the router later observes a
/// superseded route for the same tenant (rotated credential, moved destination
/// or raised access generation) it fences the old route and initiates disposal
/// of its <see cref="DataSource"/>, so callers must not cache a destination
/// across operations.
/// </summary>
public sealed record TenantDestination
{
    public TenantDestination(
        Guid TenantId,
        string ClusterId,
        string DatabaseName,
        long AccessGeneration,
        long Revision,
        long CredentialVersion,
        NpgsqlDataSource DataSource)
    {
        this.TenantId = TenantId != Guid.Empty
            ? TenantId
            : throw new ArgumentException("Tenant id must not be empty.", nameof(TenantId));
        this.ClusterId = !string.IsNullOrWhiteSpace(ClusterId)
            ? ClusterId
            : throw new ArgumentException("Cluster id must not be blank.", nameof(ClusterId));
        this.DatabaseName = !string.IsNullOrWhiteSpace(DatabaseName)
            ? DatabaseName
            : throw new ArgumentException("Database name must not be blank.", nameof(DatabaseName));
        this.AccessGeneration = AccessGeneration >= 0
            ? AccessGeneration
            : throw new ArgumentOutOfRangeException(
                nameof(AccessGeneration), AccessGeneration, "Access generation must not be negative.");
        this.Revision = Revision >= 0
            ? Revision
            : throw new ArgumentOutOfRangeException(
                nameof(Revision), Revision, "Registry revision must not be negative.");
        this.CredentialVersion = CredentialVersion >= 0
            ? CredentialVersion
            : throw new ArgumentOutOfRangeException(
                nameof(CredentialVersion), CredentialVersion, "Credential version must not be negative.");
        this.DataSource = DataSource ?? throw new ArgumentNullException(nameof(DataSource));
    }

    public Guid TenantId { get; init; }
    public string? TenantKind { get; init; }

    /// <summary>
    /// The official school code recorded in the central registry
    /// (<c>registry.tenants.school_code_normalized</c>) when this destination was
    /// resolved, or <c>null</c> when the registry carries none (synthetic tenants,
    /// manually built destinations). This is the only code tenant-mode checks may
    /// trust; the editable school-identity row inside the tenant database is
    /// user-controlled data and never overrides it.
    /// </summary>
    public string? RegisteredSchoolCode { get; init; }

    /// <summary>The registry login code used by authenticated school requests.</summary>
    public string? RoutingLoginCode { get; init; }

    public string ClusterId { get; init; }

    public string DatabaseName { get; init; }

    public long AccessGeneration { get; init; }

    public long Revision { get; init; }

    public long CredentialVersion { get; init; }

    public NpgsqlDataSource DataSource { get; init; }

    /// <summary>True when the router owns the source (shared per route fingerprint); callers must not dispose it.</summary>
    public bool IsSharedSource { get; init; }

    public void Deconstruct(
        out Guid TenantId,
        out string ClusterId,
        out string DatabaseName,
        out long AccessGeneration,
        out long Revision,
        out long CredentialVersion,
        out NpgsqlDataSource DataSource)
    {
        TenantId = this.TenantId;
        ClusterId = this.ClusterId;
        DatabaseName = this.DatabaseName;
        AccessGeneration = this.AccessGeneration;
        Revision = this.Revision;
        CredentialVersion = this.CredentialVersion;
        DataSource = this.DataSource;
    }

    /// <summary>Safe diagnostic form: routing identifiers only, never the data source's connection string.</summary>
    public override string ToString() =>
        $"TenantDestination(TenantId={TenantId}, ClusterId={ClusterId}, DatabaseName={DatabaseName}, " +
        $"AccessGeneration={AccessGeneration}, Revision={Revision}, CredentialVersion={CredentialVersion}, " +
        "DataSource=<redacted>)";
}
