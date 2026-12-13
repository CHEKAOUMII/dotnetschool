using Pencil2.Domain.Common;

namespace Pencil2.Application.Auth;

public static class AuthorizationErrorCodes
{
    public const string AuthRequired = "AUTH_REQUIRED";
    public const string Forbidden = "FORBIDDEN";
    public const string CycleRequired = "CYCLE_REQUIRED";
}

public sealed class AuthorizationException : UserFacingException
{
    public AuthorizationException(string code, string message, params object?[] arguments)
        : base(message)
    {
        Code = code;
        Arguments = arguments;
    }

    public override string Code { get; }

    public override IReadOnlyList<object?> Arguments { get; }
}

/// <summary>
/// The single implementation of every role rule. Pure: it never reads the session;
/// services pass the <see cref="ActorContext"/> resolved from <see cref="IActorProvider"/>.
/// Blank, unknown, retired and internal roles fail closed and receive nothing;
/// mixed role sets receive the union.
/// </summary>
public static class AccessPolicy
{
    public static bool IsAllowed(ActorContext actor, Capability capability)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.Roles is null || actor.Roles.Count == 0)
        {
            return false;
        }

        return actor.Roles.Any(role => RoleCapabilities.HasCapability(role, capability));
    }

    public static void Require(ActorContext actor, Capability capability)
    {
        if (IsAllowed(actor, capability))
        {
            return;
        }

        // D-RF11: the UI resolves Errors.FORBIDDEN from resx; the exception carries no prose.
        throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
    }

    public static string RequireCycle(ActorContext actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(actor.CycleCode))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, string.Empty);
        }

        return actor.CycleCode.Trim();
    }
}
