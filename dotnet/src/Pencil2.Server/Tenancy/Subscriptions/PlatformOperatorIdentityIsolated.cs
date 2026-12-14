// Isolated batch-15 component: platform-operator identity, kept structurally
// separate from the four school roles (ADR-0004). Pure authorization concept
// only — not wired to TenantRouter, sessions, middleware, or any endpoint,
// and it grants no school session and no platform endpoint by itself.
namespace Pencil2.Server.Tenancy.Subscriptions;

/// <summary>The four fixed school roles of ADR-0004.</summary>
public enum SchoolRole
{
    Directeur,
    Censeur,
    Surveillant,
    Specialiste,
}

/// <summary>
/// Mapping between <see cref="SchoolRole"/> and its stored key. Only the
/// four stored keys are accepted; platform identities and legacy role names
/// are never school roles.
/// </summary>
public static class SchoolRoleKeysIsolated
{
    public static string ToStoredKey(SchoolRole role) => role switch
    {
        SchoolRole.Directeur => "directeur",
        SchoolRole.Censeur => "censeur",
        SchoolRole.Surveillant => "surveillant",
        SchoolRole.Specialiste => "specialiste",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown school role."),
    };

    public static bool TryParseStoredKey(string? storedKey, out SchoolRole role)
    {
        switch (storedKey)
        {
            case "directeur":
                role = SchoolRole.Directeur;
                return true;
            case "censeur":
                role = SchoolRole.Censeur;
                return true;
            case "surveillant":
                role = SchoolRole.Surveillant;
                return true;
            case "specialiste":
                role = SchoolRole.Specialiste;
                return true;
            default:
                role = default;
                return false;
        }
    }
}

/// <summary>Whether an actor belongs to one school or to the platform.</summary>
public enum ActorKind
{
    School,
    PlatformOperator,
}

/// <summary>
/// Platform operator identity. It deliberately has no school role, no tenant
/// binding, and no school user id: there is nothing to convert into a school
/// account (spec §6.1, parallel-acceptance P15-C01).
/// </summary>
public sealed record PlatformOperatorIdentityIsolated
{
    public PlatformOperatorIdentityIsolated(Guid operatorId)
    {
        if (operatorId == Guid.Empty)
        {
            throw new ArgumentException("Operator id must not be empty.", nameof(operatorId));
        }

        OperatorId = operatorId;
    }

    public Guid OperatorId { get; init; }
}

/// <summary>
/// A school actor: one user of one tenant holding exactly one of the four
/// school roles (ADR-0004). It deliberately has no platform operator id.
/// </summary>
public sealed record SchoolActorIdentityIsolated
{
    public SchoolActorIdentityIsolated(Guid tenantId, Guid userId, SchoolRole role)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Tenant id must not be empty.", nameof(tenantId));
        }

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("User id must not be empty.", nameof(userId));
        }

        if (!Enum.IsDefined(role))
        {
            throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown school role.");
        }

        TenantId = tenantId;
        UserId = userId;
        Role = role;
    }

    public Guid TenantId { get; init; }

    public Guid UserId { get; init; }

    public SchoolRole Role { get; init; }
}

/// <summary>
/// Discriminated actor identity. Exactly one side is populated, so a school
/// actor cannot present itself as a platform operator and vice versa; the
/// Directeur role (all school pages, ADR-0004) still is not a platform
/// identity, and a platform operator still owns no school session.
/// </summary>
public sealed record ActorIdentityIsolated
{
    private ActorIdentityIsolated(
        ActorKind kind,
        SchoolActorIdentityIsolated? school,
        PlatformOperatorIdentityIsolated? platformOperator)
    {
        Kind = kind;
        School = school;
        PlatformOperator = platformOperator;
    }

    public ActorKind Kind { get; init; }

    public SchoolActorIdentityIsolated? School { get; init; }

    public PlatformOperatorIdentityIsolated? PlatformOperator { get; init; }

    public static ActorIdentityIsolated FromSchool(SchoolActorIdentityIsolated school)
    {
        ArgumentNullException.ThrowIfNull(school);
        return new ActorIdentityIsolated(ActorKind.School, school, platformOperator: null);
    }

    public static ActorIdentityIsolated FromSchool(Guid tenantId, Guid userId, SchoolRole role) =>
        FromSchool(new SchoolActorIdentityIsolated(tenantId, userId, role));

    public static ActorIdentityIsolated FromPlatformOperator(PlatformOperatorIdentityIsolated platformOperator)
    {
        ArgumentNullException.ThrowIfNull(platformOperator);
        return new ActorIdentityIsolated(ActorKind.PlatformOperator, school: null, platformOperator);
    }

    public static ActorIdentityIsolated FromPlatformOperator(Guid operatorId) =>
        FromPlatformOperator(new PlatformOperatorIdentityIsolated(operatorId));
}

/// <summary>
/// Pure mutual-rejection gate between platform administration and school
/// work. Platform operators mutate no school data and read no business rows
/// through this gate — their only route to a tenant is the separate,
/// scoped support procedure, which is outside this isolated component.
/// School actors, including the Directeur, reach no platform administration
/// through this gate.
/// </summary>
public static class PlatformSchoolIdentityGateIsolated
{
    public static bool CanAccessPlatformAdministration(ActorIdentityIsolated actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return actor.Kind == ActorKind.PlatformOperator;
    }

    public static bool CanOpenSchoolSession(ActorIdentityIsolated actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return actor.Kind == ActorKind.School;
    }

    /// <summary>
    /// Business rows of <paramref name="tenantId"/> are readable only by a
    /// school actor of that same tenant. A platform operator reads none by
    /// default, for any tenant.
    /// </summary>
    public static bool CanReadTenantBusinessRows(ActorIdentityIsolated actor, Guid tenantId)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return actor.Kind == ActorKind.School
            && actor.School is not null
            && tenantId != Guid.Empty
            && actor.School.TenantId == tenantId;
    }

    /// <summary>
    /// Who may authorize a full (whole-package) export of a tenant. The
    /// subscription contract owns the final authorized-party definition
    /// (still open in the spec); this isolated concept admits the platform
    /// operator acting under an export procedure and the Directeur of the
    /// same tenant, and rejects every other school role and any cross-tenant
    /// school actor. Role-authorized ordinary exports are governed by the
    /// subscription decision, not by this gate.
    /// </summary>
    public static bool CanAuthorizeFullExport(ActorIdentityIsolated actor, Guid tenantId)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (tenantId == Guid.Empty)
        {
            return false;
        }

        return actor.Kind switch
        {
            ActorKind.PlatformOperator => true,
            ActorKind.School => actor.School is not null
                && actor.School.Role == SchoolRole.Directeur
                && actor.School.TenantId == tenantId,
            _ => false,
        };
    }
}
