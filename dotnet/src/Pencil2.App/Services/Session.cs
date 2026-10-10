// Composition-root glue: session -> actor/cycle/audit-user adapters and the
// prompts adapter that view-models use (IUserPrompts over IMessageService).
using Pencil2.App.Navigation;
using Pencil2.App.Students;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Repositories;

namespace Pencil2.App.Services;

/// <summary>
/// Single source of truth for "who is logged in and which cycle is active".
/// Implements the actor + cycle seams the view-models and shell consume.
/// </summary>
public sealed class AppSession : IActorProvider, ICycleProvider
{
    private static readonly (string Code, string Label, string Capability)[] Catalog =
    [
        (CycleCodes.Collegial, "الثانوي الإعدادي", "supported"),
        (CycleCodes.Qualifiant, "الثانوي التأهيلي", "supported"),
        (CycleCodes.Primary, "الابتدائي", "preview"),
    ];

    private readonly SessionContext _session;
    private readonly Func<long, Task<IReadOnlyList<string>>> _loadCycleAccess;
    private IReadOnlyList<string> _allowed = [];
    private string? _active;

    public AppSession(SessionContext session, Func<long, Task<IReadOnlyList<string>>> loadCycleAccess)
    {
        _session = session;
        _loadCycleAccess = loadCycleAccess;
    }

    public SessionUser? User => _session.Current;

    public string? ActiveCycle => _active;

    /// <summary>Resolves the cycles the signed-in user may use and picks the first supported one.</summary>
    public async Task InitializeAfterLoginAsync(CancellationToken ct = default)
    {
        SessionUser user = _session.Current ?? throw new InvalidOperationException("No signed-in user.");
        IReadOnlyList<string> rows = await _loadCycleAccess(user.Id).ConfigureAwait(true);
        _allowed = CycleAccess.HasFullCycleAccess(user.Role)
            ? Catalog.Select(c => c.Code).ToList()
            : rows.Where(CycleCodes.IsKnown).ToList();
        _active = _allowed.FirstOrDefault(c => Catalog.Any(k => k.Code == c && k.Capability == "supported"));
    }

    public ActorContext Current
    {
        get
        {
            SessionUser user = _session.Current
                ?? throw new UnauthorizedAccessException("Authentication required.");
            return new ActorContext(user.Id, _active ?? string.Empty, new HashSet<string>(StringComparer.Ordinal) { user.Role });
        }
    }

    public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(
        CancellationToken ct = default)
    {
        IReadOnlyList<(string, string, bool, string)> list = Catalog
            .Where(c => _allowed.Contains(c.Code))
            .Select(c => (c.Code, c.Label, true, c.Capability))
            .ToList();
        return Task.FromResult(list);
    }

    public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(_active);

    public Task SetActiveAsync(string cycleCode, CancellationToken ct = default)
    {
        if (!_allowed.Contains(cycleCode))
        {
            throw new UnauthorizedAccessException("CYCLE_NOT_ALLOWED");
        }

        _active = cycleCode;
        return Task.CompletedTask;
    }
}

/// <summary>Audit attribution: the signed-in user (null actor before login).</summary>
public sealed class SessionCurrentUser : ICurrentUser
{
    private readonly SessionContext _session;

    public SessionCurrentUser(SessionContext session) => _session = session;

    public int? UserId => _session.Current is { } u ? checked((int)u.Id) : null;

    public string? UserName => _session.Current?.Name ?? "system";
}

public sealed class RepositoryPageAccessStore : IPageAccessStore
{
    private readonly EfPageRoleAccessRepository _repo;

    public RepositoryPageAccessStore(EfPageRoleAccessRepository repo) => _repo = repo;

    public Task<IReadOnlyList<string>?> GetPageRolesAsync(string pageId, CancellationToken ct = default) =>
        _repo.GetPageRolesAsync(pageId, ct);
}

public sealed class WpfUserPrompts : IUserPrompts
{
    private readonly IMessageService _messages;
    private readonly ILocalizer _localizer;

    public WpfUserPrompts(IMessageService messages, ILocalizer localizer)
    {
        _messages = messages;
        _localizer = localizer;
    }

    public async Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default)
    {
        ConfirmResult result = await _messages.ConfirmAsync(new ConfirmRequest(title, message, ConfirmType.Warning), ct)
            .ConfigureAwait(true);
        return result.Confirmed;
    }

    public void Toast(string message, bool isError = false) =>
        _messages.Toast(message, isError ? MessageSeverity.Error : MessageSeverity.Success);
}
