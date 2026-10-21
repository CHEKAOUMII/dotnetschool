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

    public SettingsMinService(ISettingsStore store) => _store = store;

    /// <summary>settings:get — open read (mirrors handleRead).</summary>
    public Task<string?> GetAsync(string key, CancellationToken ct = default) =>
        _store.GetAsync(key, ct);

    /// <summary>settings:set — admin only, allow-listed keys only.</summary>
    public async Task SetAsync(
        string key, string value, ActorContext actor, CancellationToken ct = default)
    {
        AccessPolicy.Require(actor, Permission.Admin);
        if (!AllowedSettingsKeys.All.Contains(key))
        {
            throw new StudentValidationException("Invalid setting key");
        }

        await _store.SetAsync(key, value, ct);
    }

    /// <summary>
    /// settings:setSchoolYear — any write role, allowed pre-login. The year must
    /// match YYYY/YYYY. No admin session required (login-screen switch).
    /// </summary>
    public async Task SetSchoolYearAsync(
        string year, IReadOnlySet<string> roles, CancellationToken ct = default)
    {
        if (!AccessPolicy.HasWriteRole(roles))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden, "This operation requires a non-viewer role.");
        }

        string next = StudentValidation.RequireSchoolYear(year);
        await _store.SetAsync(AllowedSettingsKeys.CurrentSchoolYear, next, ct);
    }

    public Task<string?> GetCurrentSchoolYearAsync(CancellationToken ct = default) =>
        _store.GetAsync(AllowedSettingsKeys.CurrentSchoolYear, ct);
}
