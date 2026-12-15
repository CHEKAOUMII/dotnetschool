using Pencil2.App.Grades;
using Pencil2.App.Settings;
using Pencil2.App.Navigation;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Domain.Common;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Hydrates <see cref="PageRegistry"/> overrides from <c>GET /api/v1/settings/bootstrap</c>.
/// </summary>
public sealed class PilotPageAccessStore(PilotSessionState sessionState) : IPageAccessStore
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));

    public async Task<IReadOnlyList<string>?> GetPageRolesAsync(string pageId, CancellationToken ct = default)
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>> all = await GetAllAsync(ct).ConfigureAwait(false);
        return all.TryGetValue(PageRegistry.NormalizePageId(pageId), out IReadOnlyList<string>? roles)
            ? roles
            : null;
    }

    public Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> GetAllAsync(CancellationToken ct = default)
    {
        SettingsBootstrapResponse? bootstrap = _sessionState.Bootstrap;
        if (bootstrap is null)
        {
            return Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(
                new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase));
        }

        string resolvedRole = Roles.Normalize(bootstrap.Role) ?? string.Empty;
        HashSet<string> allowedPages = new(
            bootstrap.AllowedPages.Select(PageRegistry.NormalizePageId),
            StringComparer.OrdinalIgnoreCase);
        HashSet<string> allPageIds = new(RoleCapabilities.PageIds, StringComparer.OrdinalIgnoreCase);
        foreach (string pageId in allowedPages)
        {
            allPageIds.Add(pageId);
        }

        Dictionary<string, IReadOnlyList<string>> overrides = new(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string> granted = [resolvedRole];
        IReadOnlyList<string> denied = [];

        foreach (string pageId in allPageIds)
        {
            string normalized = PageRegistry.NormalizePageId(pageId);
            overrides[normalized] = allowedPages.Contains(normalized) ? granted : denied;
        }

        // Deployed servers may omit "students-roster-preview" from bootstrap.AllowedPages;
        // derive the contextual preview route from "settings-imports" + Capability.ImportWrite
        // while keeping "settings-imports" itself gated by bootstrap.SupportedPages.
        overrides["students-roster-preview"] = AllowsRosterPreview(bootstrap) ? granted : denied;
        // The office directory is a desktop page. Deployed servers list settings-users
        // for a directeur and do not yet advertise settings-offices.
        overrides[OfficeDirectoryViewModel.PageId] = AllowsOfficeDirectory(_sessionState) ? granted : denied;

        return Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<string>>>(overrides);
    }

    internal static bool AllowsRosterPreview(SettingsBootstrapResponse bootstrap) =>
        bootstrap.GrantedCapabilities.Contains(Capability.ImportWrite.Name, StringComparer.OrdinalIgnoreCase)
        && bootstrap.AllowedPages.Select(PageRegistry.NormalizePageId)
            .Any(page => page is "students-roster-preview" or "settings-imports");

    internal static bool AllowsOfficeDirectory(PilotSessionState? session) =>
        session?.Options is { TenantRoutingEnabled: true, OfficeBindingEnabled: true }
        && session.Bootstrap is { } bootstrap
        && string.Equals(Roles.Normalize(bootstrap.Role), Roles.Directeur, StringComparison.Ordinal)
        && bootstrap.AllowedPages.Select(PageRegistry.NormalizePageId)
            .Any(page => string.Equals(page, "settings-users", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Read-only school identity adapter backed by <c>SettingsBootstrapResponse</c>.
/// Writes fail closed rather than touching local SQLite.
/// </summary>
public sealed class PilotSchoolIdentityStore(
    PilotSessionState sessionState,
    Func<string?> activeYearProvider) : ISchoolIdentityStore
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly Func<string?> _activeYearProvider = activeYearProvider ?? throw new ArgumentNullException(nameof(activeYearProvider));

    internal SchoolSessionIdentity? CurrentSchool => _sessionState.School;

    public async Task<SchoolIdentity> GetAsync(CancellationToken ct = default)
    {
        SchoolSessionIdentity? school = CurrentSchool;
        SchoolIdentity identity = await LoadAsync(ct).ConfigureAwait(false);
        if (school != CurrentSchool)
        {
            throw new BusinessRuleException("تغيرت المؤسسة أثناء تحميل الهوية.", "DOCUMENT_TENANT_CHANGED");
        }

        return Pin(identity, school);
    }

    internal static SchoolIdentity Pin(SchoolIdentity identity, SchoolSessionIdentity? school) =>
        identity with
        {
            DocumentPin = school is null ? null : new DocumentSchoolPin(
                school.TenantId, school.LoginCode, school.AccessGeneration,
                TenantMark(school)),
        };

    internal static string TenantMark(SchoolSessionIdentity? school) =>
        school?.TenantKind switch
        {
            "Training" => "تدريب",
            "Trial" => "تجربة",
            "Demo" => "عرض توضيحي",
            _ => string.Empty,
        };

    private async Task<SchoolIdentity> LoadAsync(CancellationToken ct)
    {
        SettingsBootstrapResponse? bootstrap = _sessionState.Bootstrap;
        string year = _activeYearProvider() ?? _sessionState.DefaultSchoolYear ?? string.Empty;
        if (bootstrap is not null
            && bootstrap.SupportedPages.Contains("settings-school", StringComparer.OrdinalIgnoreCase)
            && bootstrap.AllowedPages.Contains("settings-school", StringComparer.OrdinalIgnoreCase))
        {
            SchoolIdentityResponse response = await _sessionState.ExecuteAsync(
                static (client, token) => client.GetSchoolIdentityAsync(token), ct).ConfigureAwait(false);
            return response.Identity with { SchoolYear = year };
        }

        return SchoolIdentity.Defaults with
        {
            Academy = bootstrap?.AcademyName ?? string.Empty,
            Directorate = bootstrap?.ProvinceName ?? string.Empty,
            SchoolName = bootstrap?.SchoolName ?? string.Empty,
            SchoolCode = bootstrap?.SchoolCode ?? string.Empty,
            SchoolYear = year,
        };
    }

    public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) =>
        throw new BusinessRuleException(
            "تعديل هوية المؤسسة غير متاح في الوضع التجريبي للخادم المركزي.",
            "PILOT_WRITE_NOT_SUPPORTED");
}

/// <summary>
/// Server-backed <see cref="ISettingsStore"/> routing allowed settings keys (such as level age policies)
/// over HTTPS to PostgreSQL without ever touching local SQLite.
/// </summary>
public sealed class PilotSettingsStore(
    PilotSessionState sessionState,
    PilotIdempotentOperationRunner operations) : ISettingsStore
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly PilotIdempotentOperationRunner _operations = operations ?? throw new ArgumentNullException(nameof(operations));

    public async Task<string?> GetAsync(string key, CancellationToken ct = default)
    {
        SettingKeyValueDto dto = await _sessionState.ExecuteAsync(
            _sessionState.CaptureScope(),
            (client, token) => client.GetSettingValueAsync(key, token),
            ct).ConfigureAwait(false);
        return dto.Value;
    }

    public Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        return _operations.ExecuteAsync(
            "settings.kv.set",
            scope.CycleCode ?? string.Empty,
            scope.SchoolYear ?? string.Empty,
            new { key, value },
            (operationId, token) => _sessionState.ExecuteAsync(
                scope, (client, innerCt) => client.SetSettingValueAsync(key, value, operationId, innerCt), token),
            ct);
    }
}

/// <summary>
/// Restricts sidebar and page navigation to explicitly server-supported pilot pages.
/// </summary>
public sealed class PilotModuleAvailability(
    IModuleAvailability inner,
    PilotSessionState? sessionState = null) : IModuleAvailability
{
    private static readonly HashSet<string> BaselinePages = new(StringComparer.OrdinalIgnoreCase)
    {
        "index",
        "students-list",
        "student-profile-prototype",
        "students-roster-preview",
        "absence-daily",
        "absence-analytics",
        "timetable",
        "timetable-teachers",
        "timetable-students",
        "students-orientation",
        "teachers-list",
        "staff-attendance",
        "class-council",
        "absence-correspondence",
        PilotGradeSheetCapabilities.OverviewPageId,
    };

    private static readonly HashSet<string> AdvertisedPages = new(StringComparer.OrdinalIgnoreCase)
    {
        ContinuousAssessmentMarksPage.Id,
        PeriodicGradeSheetConstants.PageId,
        "grades-results",
        ExamPaperTrackingService.PageId,
        "settings-school",
        "settings-defaults",
        "settings-users",
        "absence-weekly",
        "absence-students",
        "students-arrivals",
        "students-departures",
        "students-access-codes",
        "school-file-request",
        "school-file-send",
        "inspectors",
        "settings-imports",
        "timetable-redistribution",
        "students-movement",
        "compensation-tracking",
        "staff-daily-report",
        "staff-work-certificates",
        "staff-minutes",
        "tracking-teachers-performance",
    };

    private readonly IModuleAvailability _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly PilotSessionState? _sessionState = sessionState;

    public static IReadOnlyCollection<string> PilotPages { get; } = [.. BaselinePages, "timetable-rooms", OfficeDirectoryViewModel.PageId, .. AdvertisedPages];

    public bool IsAvailable(Type port) => _inner.IsAvailable(port);

    public bool IsPageAvailable(string pageId)
    {
        if (string.IsNullOrWhiteSpace(pageId))
        {
            return false;
        }

        string normalized = PageRegistry.NormalizePageId(pageId);
        if (string.Equals(normalized, OfficeDirectoryViewModel.PageId, StringComparison.OrdinalIgnoreCase))
        {
            return PilotPageAccessStore.AllowsOfficeDirectory(_sessionState);
        }

        if (string.Equals(normalized, "timetable-rooms", StringComparison.OrdinalIgnoreCase))
        {
            return _sessionState?.Bootstrap?.SupportsTimetableRoomScope == true;
        }

        if (AdvertisedPages.Contains(normalized))
        {
            return _sessionState?.Bootstrap?.SupportedPages.Contains(normalized, StringComparer.OrdinalIgnoreCase) == true;
        }

        return BaselinePages.Contains(normalized);
    }
}
