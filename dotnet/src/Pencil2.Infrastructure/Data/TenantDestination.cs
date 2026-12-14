using Npgsql;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// Immutable, non-swappable routing destination for one school tenant operation:
/// the tenant identity, its physical database on a cluster, the access generation
/// and registry revision observed when the routing decision was made, the credential
/// version the data source was built with, and the verified data source itself.
/// The caller owns <see cref="DataSource"/> and disposes it; entering a scope never
/// transfers that ownership. <see cref="ToString"/> never includes connection-string
/// or credential material from the data source. A destination is single-operation:
/// when the router later observes a superseded route for the same tenant (rotated
/// credential, moved destination or raised access generation) it fences the old
/// route and initiates disposal of its <see cref="DataSource"/>, so callers must not
/// cache a destination across operations; disposing it again afterwards is harmless.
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

    public string ClusterId { get; init; }

    public string DatabaseName { get; init; }

    public long AccessGeneration { get; init; }

    public long Revision { get; init; }

    public long CredentialVersion { get; init; }

    public NpgsqlDataSource DataSource { get; init; }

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
