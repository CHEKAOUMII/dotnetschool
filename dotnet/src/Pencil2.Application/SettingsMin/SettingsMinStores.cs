// M0 minimum settings — generic settings store + current-school-year handling.
// Electron source: main/ipc/settings-ipc.js. settings:set requires SchoolSettingsWrite with
// an allow-listed key set; setSchoolYear uses the same SchoolSettingsWrite gate
// (D-RF2c). The login-screen switch is an in-memory ISchoolYearProvider concern.

using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.Students;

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
    public const string LevelAgePolicies = "levelAgePolicies";

    public static readonly IReadOnlySet<string> All = new HashSet<string>
    {
        CurrentSchoolYear, SchoolYear, Levels, LevelsMapping,
        PageVisibilityMap, SchoolInfo, SystemLogsRetentionDays, LevelAgePolicies,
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

    /// <summary>settings:set requires SchoolSettingsWrite and an allow-listed key.</summary>
    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.SchoolSettingsWrite);
        if (!AllowedSettingsKeys.All.Contains(key))
        {
            throw new ApplicationValidationException("مفتاح الإعداد غير صالح.");
        }

        if (string.Equals(key, AllowedSettingsKeys.SystemLogsRetentionDays, StringComparison.Ordinal))
        {
            if (!int.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out int retentionDays)
                || retentionDays < 365
                || retentionDays > 3650)
            {
                throw new ApplicationValidationException(
                    "يجب أن تكون مدة الاحتفاظ بسجلات النظام عددًا صحيحًا بين 365 و 3650 يومًا.",
                    "SETTING_OUT_OF_RANGE");
            }
        }
        if (string.Equals(key, AllowedSettingsKeys.LevelAgePolicies, StringComparison.Ordinal))
        {
            LevelAgePolicyValidator.ParseAndValidate(value);
        }

        await _store.SetAsync(key, value, ct);
    }

    /// <summary>
    /// settings:setSchoolYear requires SchoolSettingsWrite. The year must match YYYY/YYYY.
    /// The login-screen switch is an in-memory <c>ISchoolYearProvider</c> concern;
    /// persisted settings writes use <see cref="Capability.SchoolSettingsWrite"/>.
    /// </summary>
    public async Task SetSchoolYearAsync(string year, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.SchoolSettingsWrite);
        string next = StudentValidation.RequireSchoolYear(year);
        await _store.SetAsync(AllowedSettingsKeys.CurrentSchoolYear, next, ct);
    }

    public Task<string?> GetCurrentSchoolYearAsync(CancellationToken ct = default) =>
        _store.GetAsync(AllowedSettingsKeys.CurrentSchoolYear, ct);
}
