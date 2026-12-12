using System.Collections.Frozen;
using Pencil2.Application.Auth;
using Pencil2.Domain.Common;

namespace Pencil2.Server.Security;

/// <summary>Per-request authenticated principal and academic scope bound to the current async execution flow.</summary>
public sealed record ServerRequestContext(
    OpaqueSessionRecord Session,
    string? ActiveCycleCode,
    string? SelectedSchoolYear,
    string? OperationId)
{
    internal Action? RestoreCorrectionOnRollback { get; set; }
    internal Func<IResult, CancellationToken, Task>? WriteIdempotencyOutcome { get; set; }
}

/// <summary>Async-flow-scoped accessor for the current <see cref="ServerRequestContext"/>.</summary>
public sealed class ServerRequestContextAccessor
{
    private readonly AsyncLocal<ServerRequestContext?> _current = new();

    public ServerRequestContext? Current => _current.Value;

    public IDisposable BeginScope(ServerRequestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        ServerRequestContext? previous = _current.Value;
        _current.Value = context;
        return new ScopeReset(this, previous);
    }

    private sealed class ScopeReset(ServerRequestContextAccessor owner, ServerRequestContext? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                owner._current.Value = previous;
                _disposed = true;
            }
        }
    }
}

/// <summary>
/// Server implementation of <see cref="IActorProvider"/> and <see cref="ICorrectionSession"/>
/// resolving the current request's actor, cycle, and correction stamp from <see cref="ServerRequestContextAccessor"/>.
/// </summary>
public sealed class ServerActorProvider(ServerRequestContextAccessor accessor) : IActorProvider, ICorrectionSession
{
    private static readonly FrozenSet<string> EmptyRoles = FrozenSet<string>.Empty;
    private static readonly ActorContext AnonymousActor = new(0, string.Empty, EmptyRoles, string.Empty);

    private readonly ServerRequestContextAccessor _accessor = accessor ?? throw new ArgumentNullException(nameof(accessor));

    public ActorContext Current
    {
        get
        {
            ServerRequestContext? ctx = _accessor.Current;
            if (ctx is null)
            {
                return AnonymousActor;
            }

            OpaqueSessionRecord session = ctx.Session;
            // A session role that is not one of the four stored roles grants nothing.
            IReadOnlySet<string> roles = Roles.Normalize(session.Role) is { } role
                ? new HashSet<string>(StringComparer.Ordinal) { role }
                : EmptyRoles;

            return new ActorContext(
                session.UserId,
                ctx.ActiveCycleCode ?? string.Empty,
                roles,
                session.UserName);
        }
    }

    public CorrectionSessionStamp CorrectionStamp
    {
        get
        {
            ServerRequestContext? ctx = _accessor.Current;
            if (ctx is null)
            {
                return new CorrectionSessionStamp(0, 0, null);
            }

            return new CorrectionSessionStamp(
                ctx.Session.LoginGeneration,
                ctx.Session.LoginGeneration,
                ctx.SelectedSchoolYear);
        }
    }

    public string? ActiveCycle => _accessor.Current?.ActiveCycleCode;

    public string? CurrentCycle => _accessor.Current?.ActiveCycleCode;
}

/// <summary>Per-request <see cref="ICurrentUser"/> bound into <see cref="Pencil2.Infrastructure.Data.AmbientCurrentUser"/>.</summary>
public sealed class RequestCurrentUser(long userId, string userName) : ICurrentUser
{
    public long? UserId => userId;

    public string? UserName => userName;
}
