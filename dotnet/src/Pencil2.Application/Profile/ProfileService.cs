// M5 profile-tab use cases.
// Spec: main/ipc/student-profile.js (sanitize + channels) + main/repos/student-profile.js.
// Channels: studentProfile:getAllTabs, studentProfile:saveTab, studentProfile:saveRiskSnapshot.
// Role/cycle checks are enforced here in Application, not in the UI.

using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Profile;

namespace Pencil2.Application.Profile;

public sealed record ProfileTabRow(string TabKey, string DataJson, string? UpdatedBy, DateTime UpdatedAt = default);

public sealed record SaveTabRequest(
    string StudentCode,
    string SchoolYear,
    string TabKey,
    string RawDataJson,
    string? UpdatedBy,
    DateTime? ExpectedUpdatedAt = null);

public enum SaveTabStatus
{
    Saved,
    UnknownStudent,
    ForeignCycle,
    Conflict
}

public sealed record SaveTabOutcome(SaveTabStatus Status, DateTime? UpdatedAt);

public sealed record SaveTabResult(bool Ok, string? Error, string? Code = null, DateTime? UpdatedAt = null);

public sealed record SaveRiskSnapshotRequest(
    string StudentCode,
    string SchoolYear,
    double RiskScore,
    string? RiskLevel,
    string? UpdatedBy);

public interface IProfileRepository
{
    Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(string studentCode, string schoolYear, string cycleCode,
        CancellationToken ct = default);

    /// <summary>
    /// Upsert keyed by (student_code, tab_key, school_year) scoped to cycle_code.
    /// Returns conflict when expectedUpdatedAt mismatches the live row.
    /// </summary>
    Task<SaveTabOutcome> SaveTabAsync(string studentCode, string schoolYear, string cycleCode, string tabKey,
        string sanitizedDataJson, string? updatedBy, DateTime? expectedUpdatedAt = null, CancellationToken ct = default);

    Task SaveRiskSnapshotAsync(string studentCode, string schoolYear, string cycleCode, long? riskScore,
        string? riskLevel, string? updatedBy, CancellationToken ct = default);
}

/// <summary>Sanitize + validation for profile-tab saves. Mirrors sanitizeProfileTabData.</summary>
public static class ProfileTabSanitizer
{
    public static SaveTabResult Sanitize(string tabKey, string rawDataJson, out string sanitizedJson)
    {
        sanitizedJson = "{}";

        if (!ProfileTabs.IsKnownTab(tabKey))
        {
            return new SaveTabResult(false, $"Unknown tab_key: {tabKey}");
        }

        string incoming = string.IsNullOrEmpty(rawDataJson) ? "{}" : rawDataJson;
        if (incoming.Length > ProfileTabs.MaxJsonLength)
        {
            return new SaveTabResult(false, "data_json exceeds maximum allowed size");
        }

        JsonDocument parsed;
        try
        {
            parsed = JsonDocument.Parse(incoming);
        }
        catch (JsonException)
        {
            return new SaveTabResult(false, "Invalid data_json: not valid JSON");
        }

        using (parsed)
        {
            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new SaveTabResult(false, "Invalid data_json: top-level object required");
            }

            // Strip unknown keys; values must be scalars or arrays of scalars.
            var allowed = ProfileTabs.Allowlist[tabKey];
            var kept = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var prop in parsed.RootElement.EnumerateObject())
            {
                if (!allowed.Contains(prop.Name))
                {
                    continue;
                }

                if (!TryConvertValue(prop.Value, out object? converted))
                {
                    return new SaveTabResult(false, $"Invalid value for field: {prop.Name}");
                }

                kept[prop.Name] = converted;
            }

            sanitizedJson = JsonSerializer.Serialize(kept);
            if (sanitizedJson.Length > ProfileTabs.MaxJsonLength)
            {
                return new SaveTabResult(false, "data_json exceeds maximum allowed size");
            }

            return new SaveTabResult(true, null);
        }
    }

    private static bool TryConvertValue(JsonElement el, out object? value)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.String:
                value = el.GetString();
                return true;
            case JsonValueKind.Number:
                value = el.TryGetInt64(out long l) ? l : el.GetDouble();
                return true;
            case JsonValueKind.True:
                value = true;
                return true;
            case JsonValueKind.False:
                value = false;
                return true;
            case JsonValueKind.Null:
                value = null;
                return true;
            case JsonValueKind.Array:
                var list = new List<object?>();
                foreach (var item in el.EnumerateArray())
                {
                    if (!TryConvertValue(item, out object? converted) || converted is List<object?>)
                    {
                        value = null;
                        return false;
                    }

                    list.Add(converted);
                }

                value = list;
                return true;
            default:
                value = null;
                return false;
        }
    }
}

public sealed class ProfileTabService
{
    private readonly IProfileRepository _repo;
    private readonly IActorProvider _actor;
    private readonly IAcademicWriteGuard _guard;
    private readonly IProfileCorrectionStore? _correctionStore;
    private readonly IUnitOfWork? _unitOfWork;
    private readonly TimeProvider _clock;

    public ProfileTabService(
        IProfileRepository repo,
        IActorProvider actor,
        IAcademicWriteGuard? guard = null,
        IProfileCorrectionStore? correctionStore = null,
        IUnitOfWork? unitOfWork = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _actor = actor;
        _correctionStore = correctionStore;
        _unitOfWork = unitOfWork;
        _clock = clock ?? TimeProvider.System;
        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, _clock);
    }

    public Task<IReadOnlyList<ProfileTabRow>> GetAllTabsAsync(string studentCode, string schoolYear, string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.PageView("student-profile-prototype"));
        string actorCycle = AccessPolicy.RequireCycle(actor);
        // P3: never let a caller read another cycle's profile by passing its code.
        if (!string.Equals(actorCycle, cycleCode.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        return _repo.ListTabsAsync(studentCode, schoolYear, actorCycle, ct);
    }

    public async Task<SaveTabResult> SaveTabAsync(SaveTabRequest request, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.StudentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SchoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.TabKey);
        string cycleCode = _guard.Require(AcademicWriteIntent.ForYear(Capability.ProfileWrite, request.SchoolYear));

        var result = ProfileTabSanitizer.Sanitize(request.TabKey, request.RawDataJson, out string? sanitized);
        if (!result.Ok)
        {
            return result;
        }

        SaveTabOutcome outcome = await _repo.SaveTabAsync(request.StudentCode, request.SchoolYear, cycleCode,
            request.TabKey, sanitized, request.UpdatedBy, request.ExpectedUpdatedAt, ct).ConfigureAwait(false);

        return outcome.Status switch
        {
            SaveTabStatus.Saved => new SaveTabResult(true, null, null, outcome.UpdatedAt),
            SaveTabStatus.Conflict => new SaveTabResult(false, "تم تعديل هذه البيانات في جلسة أخرى", "CONCURRENT_CHANGE"),
            SaveTabStatus.UnknownStudent => new SaveTabResult(false, "التلميذ غير مسجل في السلك أو السنة المحددين"),
            SaveTabStatus.ForeignCycle => new SaveTabResult(false, "ملف التلميذ لا ينتمي إلى السلك التعليمي النشط"),
            _ => new SaveTabResult(false, "فشل الحفظ")
        };
    }

    public Task SaveRiskSnapshotAsync(SaveRiskSnapshotRequest request, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.StudentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SchoolYear);
        string cycleCode = _guard.Require(AcademicWriteIntent.ForYear(Capability.ProfileWrite, request.SchoolYear));

        // JS: Math.round(score), null when not finite; level truncated to 50 chars.
        long? score = double.IsFinite(request.RiskScore)
            ? (long)Math.Round(request.RiskScore, MidpointRounding.AwayFromZero)
            : null;
        string? level = request.RiskLevel is not null && request.RiskLevel.Length > 50
            ? request.RiskLevel[..50]
            : request.RiskLevel;
        return _repo.SaveRiskSnapshotAsync(request.StudentCode, request.SchoolYear, cycleCode, score, level,
            request.UpdatedBy, ct);
    }

    public Task<ProfileCorrectionSnapshot?> GetTabCorrectionSnapshotAsync(
        string studentCode, string schoolYear, string cycleCode, string tabKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(tabKey);

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.PageView("student-profile-prototype"));
        string actorCycle = AccessPolicy.RequireCycle(actor);
        if (!string.Equals(actorCycle, cycleCode.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        SchoolYearCalendar.ValidateSchoolYear(schoolYear);
        string currentYear = SchoolYearCalendar.FromTimeProvider(_clock);
        if (string.CompareOrdinal(schoolYear, currentYear) >= 0)
        {
            throw new BusinessRuleException(
                "التصحيح مخصص للسنوات السابقة فقط.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        if (_correctionStore is null)
        {
            throw new InvalidOperationException("Profile correction store is not configured.");
        }

        return _correctionStore.ReadSnapshotAsync(studentCode, schoolYear, actorCycle, tabKey, ct);
    }

    public async Task CorrectHistoricalTabAsync(ProfileCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ProfileCorrection.Validate(request);

        SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);
        string currentYear = SchoolYearCalendar.FromTimeProvider(_clock);
        if (string.CompareOrdinal(request.SchoolYear, currentYear) >= 0)
        {
            throw new BusinessRuleException(
                "التصحيح مخصص للسنوات السابقة فقط.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        string cycleCode = _guard.Require(new AcademicWriteIntent(
            Capability.ProfileWrite,
            request.SchoolYear,
            StudentId: request.StudentId,
            Operation: ProfileCorrection.Operation,
            ProfileTabKey: request.TabKey,
            CycleCode: request.CycleCode,
            TargetDigest: ProfileCorrection.For(request, request.CycleCode).Target.InputDigest));

        if (!string.Equals(cycleCode, request.CycleCode.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, "Cycle mismatch.");
        }

        if (_correctionStore is null)
        {
            throw new InvalidOperationException("Profile correction store is not configured.");
        }

        await _correctionStore.CorrectAsync(request, ct).ConfigureAwait(false);
    }
}
