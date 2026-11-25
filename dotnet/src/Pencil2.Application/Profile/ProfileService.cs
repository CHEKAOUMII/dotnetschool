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

/// <summary>
/// The session scope captured when a save begins: data school year, education
/// cycle, authenticated user and the login/context generations of the session.
/// Passed through the write calls so admission can refuse writes whose captured
/// scope no longer matches the live session.
/// </summary>
public sealed record ProfileWriteScope(
    string SchoolYear,
    string CycleCode,
    long UserId,
    long LoginGeneration,
    long ContextGeneration);

public sealed record SaveTabRequest(
    string StudentCode,
    string SchoolYear,
    string TabKey,
    string RawDataJson,
    string? UpdatedBy,
    DateTime? ExpectedUpdatedAt = null,
    ProfileWriteScope? ExpectedScope = null);

public enum SaveTabStatus
{
    Saved,
    UnknownStudent,
    ForeignCycle,
    Conflict,
    ScopeChanged
}

public sealed record SaveTabOutcome(SaveTabStatus Status, DateTime? UpdatedAt);

public sealed record SaveTabResult(bool Ok, string? Error, string? Code = null, DateTime? UpdatedAt = null);

public sealed record SaveRiskSnapshotRequest(
    string StudentCode,
    string SchoolYear,
    double RiskScore,
    string? RiskLevel,
    string? UpdatedBy,
    ProfileWriteScope? ExpectedScope = null);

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
            return new SaveTabResult(false, $"تبويب الملف التربوي غير معروف: {tabKey}.");
        }

        string incoming = string.IsNullOrEmpty(rawDataJson) ? "{}" : rawDataJson;
        if (incoming.Length > ProfileTabs.MaxJsonLength)
        {
            return new SaveTabResult(false, "حجم بيانات التبويب يتجاوز الحد الأقصى المسموح به.");
        }

        JsonDocument parsed;
        try
        {
            parsed = JsonDocument.Parse(incoming);
        }
        catch (JsonException)
        {
            return new SaveTabResult(false, "بيانات التبويب غير صالحة (صيغة JSON غير سليمة).");
        }

        using (parsed)
        {
            if (parsed.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new SaveTabResult(false, "بيانات التبويب غير صالحة (يجب أن تكون كائن JSON).");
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
                    return new SaveTabResult(false, $"قيمة غير صالحة للحقل: {prop.Name}.");
                }

                kept[prop.Name] = converted;
            }

            sanitizedJson = JsonSerializer.Serialize(kept);
            if (sanitizedJson.Length > ProfileTabs.MaxJsonLength)
            {
                return new SaveTabResult(false, "حجم بيانات التبويب يتجاوز الحد الأقصى المسموح به.");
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
    public const string ScopeChangedCode = "SCOPE_CHANGED";
    public const string SwitchingCode = AcademicWriteGuardErrorCodes.DestinationSwitching;

    private readonly IProfileRepository _repo;
    private readonly IActorProvider _actor;
    private readonly IAcademicWriteGuard _guard;
    private readonly IProfileCorrectionStore? _correctionStore;
    private readonly IUnitOfWork? _unitOfWork;
    private readonly ICorrectionSession? _session;
    private readonly ISessionSwitchGate? _switchGate;
    private readonly TimeProvider _clock;

    public ProfileTabService(
        IProfileRepository repo,
        IActorProvider actor,
        IAcademicWriteGuard? guard = null,
        IProfileCorrectionStore? correctionStore = null,
        IUnitOfWork? unitOfWork = null,
        TimeProvider? clock = null,
        ICorrectionSession? session = null,
        ISessionSwitchGate? switchGate = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _actor = actor;
        _correctionStore = correctionStore;
        _unitOfWork = unitOfWork;
        _clock = clock ?? TimeProvider.System;
        _session = session;
        _switchGate = switchGate;
        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, _clock);
    }

    /// <summary>
    /// Thrown when admission finds the captured scope no longer matches the live
    /// session (destination switch published, sign-out, or a switch preparing).
    /// </summary>
    private static BusinessRuleException ScopeDrift(string code) =>
        new("تعذر الحفظ لأن سياق الجلسة تغيّر أثناء العملية؛ يُرجى إعادة تحميل الملف.", code);

    /// <summary>
    /// Scope admission before the write guard runs: refuses the write when a
    /// destination switch is preparing or when the expected scope captured at
    /// save start no longer matches the live session (actor, cycle, login and
    /// context generations, selected year).
    /// </summary>
    private void VerifyExpectedScope(string schoolYear, ProfileWriteScope? expectedScope)
    {
        if (_switchGate is { IsPreparing: true })
        {
            throw ScopeDrift(SwitchingCode);
        }

        if (expectedScope is null)
        {
            return;
        }

        ActorContext actor = _actor.Current;
        bool scopeMatches = actor.UserId == expectedScope.UserId
            && string.Equals(schoolYear.Trim(), expectedScope.SchoolYear.Trim(), StringComparison.Ordinal)
            && string.Equals(actor.CycleCode, expectedScope.CycleCode, StringComparison.OrdinalIgnoreCase);
        if (scopeMatches && _session is not null)
        {
            CorrectionSessionStamp stamp = _session.CorrectionStamp;
            scopeMatches = stamp.LoginGeneration == expectedScope.LoginGeneration
                && stamp.ContextGeneration == expectedScope.ContextGeneration
                && string.Equals(stamp.SelectedYear, expectedScope.SchoolYear, StringComparison.Ordinal);
        }

        if (!scopeMatches)
        {
            throw ScopeDrift(ScopeChangedCode);
        }
    }

    /// <summary>
    /// After the write guard validates the intent, refuse when the validated cycle
    /// drifted from the captured scope; the write must persist under the captured
    /// scope, never under a different cycle.
    /// </summary>
    private static string ConfirmValidatedScope(string validatedCycle, ProfileWriteScope? expectedScope)
    {
        if (expectedScope is not null
            && !string.Equals(validatedCycle, expectedScope.CycleCode, StringComparison.OrdinalIgnoreCase))
        {
            throw ScopeDrift(ScopeChangedCode);
        }

        return validatedCycle;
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

        string cycleCode;
        try
        {
            // Admission: refuse when a destination switch is preparing or the
            // captured scope no longer matches the live session; persist under the
            // validated (captured) scope otherwise.
            VerifyExpectedScope(request.SchoolYear, request.ExpectedScope);
            cycleCode = ConfirmValidatedScope(
                _guard.Require(AcademicWriteIntent.ForYear(Capability.ProfileWrite, request.SchoolYear)),
                request.ExpectedScope);
        }
        catch (BusinessRuleException ex) when (ex.Code is ScopeChangedCode or SwitchingCode)
        {
            return new SaveTabResult(false, "انتهى سياق الحفظ؛ أعد تحميل الملف قبل الحفظ", ex.Code);
        }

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
            SaveTabStatus.ScopeChanged => new SaveTabResult(false, "انتهى سياق الحفظ؛ أعد تحميل الملف قبل الحفظ", ScopeChangedCode),
            _ => new SaveTabResult(false, "فشل الحفظ")
        };
    }

    public Task SaveRiskSnapshotAsync(SaveRiskSnapshotRequest request, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.StudentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SchoolYear);
        VerifyExpectedScope(request.SchoolYear, request.ExpectedScope);
        string cycleCode = ConfirmValidatedScope(
            _guard.Require(AcademicWriteIntent.ForYear(Capability.ProfileWrite, request.SchoolYear)),
            request.ExpectedScope);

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
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, "السلك التعليمي غير مطابق.");
        }

        if (_correctionStore is null)
        {
            throw new InvalidOperationException("Profile correction store is not configured.");
        }

        await _correctionStore.CorrectAsync(request, ct).ConfigureAwait(false);
    }
}
