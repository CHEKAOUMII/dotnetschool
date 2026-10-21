// M0 minimum settings — generic settings store + current-school-year handling.
// Electron source: main/ipc/settings-ipc.js. settings:set is admin-only with an
// allow-listed key set; setSchoolYear is open to all write roles (viewer excluded)
// and allowed pre-login (school-year switch on the login screen).

using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;

namespace Pencil2.Application.SettingsMin;

public static class AllowedSettingsKeys
{
    public const string CurrentSchoolYear = "currentSchoolYear";
    public const string SchoolYear = "schoolYear";
    public const string Levels = "levels";
    public const string LevelsMapping = "levelsMapping";
    public const string PageVisibilityMap = "pageVisibilityMap";
    public const string SchoolInfo = "school_info";
    public const string SystemLogsRetentionDays = "systemLogsRetentionDays";

    public static readonly IReadOnlySet<string> All = new HashSet<string>
    {
        CurrentSchoolYear, SchoolYear, Levels, LevelsMapping,
        PageVisibilityMap, SchoolInfo, SystemLogsRetentionDays,
    };
}

public interface ISettingsStore
{
    Task<string?> GetAsync(string key, CancellationToken ct = default);
    Task SetAsync(string key, string value, CancellationToken ct = default);
}

public sealed class SettingsMinService
{
    private readonly ISettingsStore _store;
    private readonly IActorProvider _actor;

    public SettingsMinService(ISettingsStore store, IActorProvider actor)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(actor);
        _store = store;
        _actor = actor;
    }

    /// <summary>settings:get — open read (mirrors handleRead).</summary>
    public Task<string?> GetAsync(string key, CancellationToken ct = default) =>
        _store.GetAsync(key, ct);

    /// <summary>settings:set — admin only, allow-listed keys only.</summary>
    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Permission.Admin);
        if (!AllowedSettingsKeys.All.Contains(key))
        {
            throw new StudentValidationException("Invalid setting key");
        }

        await _store.SetAsync(key, value, ct);
    }

    /// <summary>
    /// settings:setSchoolYear — any write role. The year must match YYYY/YYYY.
    /// The login-screen switch is an in-memory <c>ISchoolYearProvider</c> concern;
    /// persisted settings writes require a signed-in non-viewer.
    /// </summary>
    public async Task SetSchoolYearAsync(string year, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Permission.Write);
        string next = StudentValidation.RequireSchoolYear(year);
        await _store.SetAsync(AllowedSettingsKeys.CurrentSchoolYear, next, ct);
    }

    public Task<string?> GetCurrentSchoolYearAsync(CancellationToken ct = default) =>
        _store.GetAsync(AllowedSettingsKeys.CurrentSchoolYear, ct);
}
