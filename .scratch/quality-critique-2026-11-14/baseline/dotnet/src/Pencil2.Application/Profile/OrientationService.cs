// M9 orientation: error-contract normalize + import validation + stage transitions.
// Spec: js/shared/errors/orientation-error-contract.js,
// main/ipc/orientation.js (bulkUpsert/list/stats/clearYear/delete),
// main/repos/stage-transition.js (Slice 6 seam).

using System.Text.RegularExpressions;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Profile;

namespace Pencil2.Application.Profile;

public sealed record OrientationFailure(
    string Code,
    string Message,
    IReadOnlyDictionary<string, object?>? Details,
    bool Retryable,
    string Severity,
    string Classification,
    string Section);

/// <summary>Port of the orientation-error-contract normalize/userMessage/safeDetails.</summary>
public static class OrientationErrorContract
{
    private static readonly HashSet<string> AllowedDetailKeys = new(StringComparer.Ordinal)
    {
        "schoolYear", "school_year", "field", "fieldName", "row", "rowNumber",
        "rowCount", "duplicateCount", "duplicatesInFile", "accepted", "rejected",
        "skipped", "inserted", "updated", "unchanged", "operation", "retryHint",
        "reasons", "details", "skipReasons", "phase", "ipcCode", "requested",
        "listYear", "statsYear", "fileYear", "selectedYear", "parseSkipped"
    };

    private static readonly HashSet<string> AllowedOperations = new(StringComparer.Ordinal)
    {
        "list", "stats", "bulkUpsert", "clearYear", "delete"
    };

    private static readonly HashSet<string> NumericKeys = new(StringComparer.Ordinal)
    {
        "row", "rowNumber", "rowCount", "duplicateCount", "duplicatesInFile",
        "accepted", "rejected", "skipped", "inserted", "updated", "unchanged", "parseSkipped"
    };

    private static readonly HashSet<string> AuthLeanCodes = new(StringComparer.Ordinal)
    {
        "UNAUTHENTICATED", "FORBIDDEN", "SESSION_LOCKED"
    };

    public static OrientationFailure UnknownFallback() => new(
        OrientationErrors.InternalErrorCode, OrientationErrors.UnknownMessage,
        null, true, "error", "infrastructure", "unknown");

    public static IReadOnlyDictionary<string, object?>? SafeDetails(
        IReadOnlyDictionary<string, object?>? details, int maxSkipReasons = OrientationErrors.MaxSkipReasons)
    {
        if (details is null)
        {
            return null;
        }

        int maxSkip = Math.Min(OrientationErrors.HardMaxSkipReasons, Math.Max(1, maxSkipReasons));
        var output = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var (key, value) in details)
        {
            if (!AllowedDetailKeys.Contains(key))
            {
                continue;
            }

            if (key == "operation")
            {
                string op = value?.ToString() ?? string.Empty;
                if (AllowedOperations.Contains(op))
                {
                    output[key] = op;
                }

                continue;
            }

            if (key == "retryHint")
            {
                string hint = value?.ToString() ?? string.Empty;
                if (hint.Length > 200)
                {
                    hint = hint[..200];
                }

                if (hint.Length > 0)
                {
                    output[key] = hint;
                }

                continue;
            }

            if (key is "reasons" or "details" or "skipReasons")
            {
                if (value is System.Collections.IEnumerable e and not string)
                {
                    output[key] = e.Cast<object?>().Take(maxSkip).ToList();
                }

                continue;
            }

            if (NumericKeys.Contains(key))
            {
                if (TryToDouble(value, out double n))
                {
                    output[key] = n;
                }

                continue;
            }

            if (value is string or double or float or int or long or bool || value is null)
            {
                output[key] = value;
            }
        }

        return output.Count > 0 ? output : null;
    }

    public static OrientationFailure Normalize(string? code, string? message,
        IReadOnlyDictionary<string, object?>? details = null, bool? retryable = null)
    {
        var def = OrientationErrors.GetDefinition(code);
        string? resolvedCode = def?.Code ?? code;

        if (def is null && (resolvedCode is null || !AuthLeanCodes.Contains(resolvedCode)))
        {
            resolvedCode = OrientationErrors.InternalErrorCode;
        }

        var catalogDef = OrientationErrors.GetDefinition(resolvedCode);
        bool isKnown = catalogDef is not null;
        string rawMsg = (message ?? string.Empty).Trim();

        string safeMessage;
        if (isKnown)
        {
            safeMessage = ContainsArabic(rawMsg) && !LooksInternal(rawMsg) ? rawMsg : catalogDef!.Message;
        }
        else if (ContainsArabic(rawMsg) && !LooksInternal(rawMsg))
        {
            safeMessage = rawMsg;
        }
        else
        {
            safeMessage = OrientationErrors.UnknownMessage;
        }

        return new OrientationFailure(
            resolvedCode!,
            safeMessage,
            SafeDetails(details),
            retryable ?? (isKnown && catalogDef!.Retryable),
            isKnown ? catalogDef!.Severity.ToString().ToLowerInvariant() : "error",
            isKnown ? catalogDef!.Classification : "infrastructure",
            isKnown ? catalogDef!.Section : "unknown");
    }

    /// <summary>FR-002a: context frames, never replaces: "base — context".</summary>
    public static string UserMessage(string code, string? presentationContext = null)
    {
        var def = OrientationErrors.GetDefinition(code);
        string baseMessage = def?.Message ?? OrientationErrors.UnknownMessage;
        string ctx = (presentationContext ?? string.Empty).Trim();
        return ctx.Length == 0 || ctx == baseMessage ? baseMessage : baseMessage + " — " + ctx;
    }

    private static bool ContainsArabic(string s) => s.Any(c => c is >= '\u0600' and <= '\u06FF');

    private static bool LooksInternal(string msg)
    {
        if (msg.Length == 0)
        {
            return true;
        }

        if (Regex.IsMatch(msg, "SQLITE|ENOENT|EACCES|EPERM|ECONNREFUSED|ENOTFOUND",
                RegexOptions.IgnoreCase))
        {
            return true;
        }

        if (Regex.IsMatch(msg, @"\.js:\d+|at\s+\S+\s+\(", RegexOptions.IgnoreCase))
        {
            return true;
        }

        if (Regex.IsMatch(msg, "^(Error:|TypeError:|SyntaxError:)", RegexOptions.IgnoreCase))
        {
            return true;
        }

        return msg.Contains("[sync:capture]", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryToDouble(object? value, out double result)
    {
        switch (value)
        {
            case double d when double.IsFinite(d): result = d; return true;
            case float f when double.IsFinite(f): result = f; return true;
            case int i: result = i; return true;
            case long l: result = l; return true;
            default: result = 0; return false;
        }
    }
}

public sealed record OrientationImportResult(
    bool Ok,
    string? ErrorCode,
    int Inserted,
    int Updated,
    int Unchanged,
    int Rejected,
    IReadOnlyList<string> SkipReasons);

public interface IOrientationRepository
{
    IReadOnlyList<OrientationRecord> List(string schoolYear, CancellationToken ct = default);
    OrientationImportResult BulkUpsert(string schoolYear, IReadOnlyList<OrientationRecord> records,
        CancellationToken ct = default);
    int ClearYear(string schoolYear, CancellationToken ct = default);
    bool Delete(string studentCode, string schoolYear, CancellationToken ct = default);
}

/// <summary>Actor-scoped application boundary over the orientation port.</summary>
public sealed class OrientationService
{
    private readonly IOrientationRepository _repo;
    private readonly IActorProvider _actor;
    private readonly IAcademicWriteGuard _guard;

    public OrientationService(
        IOrientationRepository repo,
        IActorProvider actor,
        IAcademicWriteGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _actor = actor;
        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance);
    }

    public IReadOnlyList<OrientationRecord> List(string schoolYear, CancellationToken ct = default) =>
        _repo.List(schoolYear, ct);

    public OrientationImportResult BulkUpsert(
        string schoolYear, IReadOnlyList<OrientationRecord> records, CancellationToken ct = default)
    {
        _guard.Require(AcademicWriteIntent.ForYear(Capability.OrientationWrite, schoolYear));
        return _repo.BulkUpsert(schoolYear, records, ct);
    }

    public int ClearYear(string schoolYear, CancellationToken ct = default)
    {
        _guard.Require(AcademicWriteIntent.ForYear(Capability.OrientationWrite, schoolYear));
        return _repo.ClearYear(schoolYear, ct);
    }

    public bool Delete(string studentCode, string schoolYear, CancellationToken ct = default)
    {
        _guard.Require(AcademicWriteIntent.ForYear(Capability.OrientationWrite, schoolYear));
        return _repo.Delete(studentCode, schoolYear, ct);
    }
}

/// <summary>M9 import validation before commit: year format, per-row checks, year match.</summary>
public static class OrientationImportValidator
{
    private static readonly Regex SchoolYearPattern = new(@"^\d{4}/\d{4}$", RegexOptions.Compiled);

    public static bool IsValidSchoolYear(string? year) =>
        year is not null && SchoolYearPattern.IsMatch(year);

    public static OrientationImportResult Validate(string schoolYear, IReadOnlyList<OrientationRecord> records)
    {
        if (!IsValidSchoolYear(schoolYear))
        {
            return Fail("INVALID_SCHOOL_YEAR", records.Count);
        }

        if (records.Count == 0)
        {
            return Fail("EMPTY_FILE", 0);
        }

        var skipReasons = new List<string>();
        var valid = new List<OrientationRecord>();
        foreach (var (record, index) in records.Select((r, i) => (r, i)))
        {
            int row = index + 1;
            if (string.IsNullOrWhiteSpace(record.StudentCode))
            {
                skipReasons.Add($"row {row}: MISSING_STUDENT_CODE");
                continue;
            }

            if (record.SchoolYear != schoolYear)
            {
                skipReasons.Add($"row {row}: SCHOOL_YEAR_MISMATCH");
                continue;
            }

            if (string.IsNullOrWhiteSpace(record.OriginStream))
            {
                skipReasons.Add($"row {row}: MISSING_ORIGIN_STREAM");
                continue;
            }

            if ((record.Average.HasValue && !double.IsFinite(record.Average.Value)) ||
                (record.Rank.HasValue && record.Rank.Value < 0))
            {
                skipReasons.Add($"row {row}: INVALID_NUMERIC_VALUE");
                continue;
            }

            valid.Add(record);
        }

        if (valid.Count == 0)
        {
            return new OrientationImportResult(false, "INVALID_RECORD", 0, 0, 0, records.Count,
                skipReasons.Take(OrientationErrors.MaxSkipReasons).ToList());
        }

        return new OrientationImportResult(true, null, 0, 0, 0, records.Count - valid.Count,
            skipReasons.Take(OrientationErrors.MaxSkipReasons).ToList());
    }

    private static OrientationImportResult Fail(string code, int rejected) =>
        new(false, code, 0, 0, 0, rejected, []);
}

public sealed record StageTransitionRequest(
    string TransitionType,
    string StudentCode,
    string FromYear,
    string ToYear,
    string FromCycle,
    string ToCycle,
    string IdempotencyKey,
    string? Reason,
    string? Actor);

public sealed record StageTransitionResult(bool Ok, string? ErrorCode, string? Message);

/// <summary>
/// M9 stage transitions (Slice 6 seam). Inter-year creates a NEW student row in
/// toYear; intra-year reclassifies in place and realigns child cycle_code copies.
/// Child realignment + dual-cycle authorization are enforced by the repository.
/// </summary>
public interface IStageTransitionRepository
{
    StageTransitionResult Apply(StageTransitionRequest request, CancellationToken ct = default);
}

/// <summary>Actor-scoped application boundary over the stage-transition port.</summary>
public sealed class StageTransitionService
{
    private readonly IStageTransitionRepository _repo;
    private readonly IActorProvider _actor;
    private readonly IAcademicWriteGuard _guard;

    public StageTransitionService(
        IStageTransitionRepository repo,
        IActorProvider actor,
        IAcademicWriteGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _actor = actor;
        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance);
    }

    public StageTransitionResult Apply(StageTransitionRequest request, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.StudentsWrite);
        StageTransitionResult validation = StageTransitionValidator.Validate(request);
        if (!validation.Ok)
        {
            return validation;
        }

        _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, request.FromYear));
        if (!string.Equals(request.ToYear, request.FromYear, StringComparison.Ordinal))
        {
            _guard.Require(AcademicWriteIntent.ForYear(Capability.StudentsWrite, request.ToYear));
        }

        return _repo.Apply(request, ct);
    }
}

public static class StageTransitionValidator
{
    private static readonly Regex SchoolYearPattern = new(@"^\d{4}/\d{4}$", RegexOptions.Compiled);

    public static StageTransitionResult Validate(StageTransitionRequest request)
    {
        if (request.TransitionType is not TransitionTypes.InterYear and not TransitionTypes.IntraYear)
        {
            return new StageTransitionResult(false, "INVALID_TRANSITION", "نوع الانتقال غير معروف");
        }

        if (!SchoolYearPattern.IsMatch(request.FromYear) || !SchoolYearPattern.IsMatch(request.ToYear))
        {
            return new StageTransitionResult(false, "INVALID_TRANSITION", "الموسم الدراسي غير صالح");
        }

        if (request.TransitionType == TransitionTypes.IntraYear && request.FromYear != request.ToYear)
        {
            return new StageTransitionResult(false, "INVALID_TRANSITION",
                "إعادة التصنيف داخل السنة تتطلب نفس الموسم الدراسي");
        }

        if (request.TransitionType == TransitionTypes.InterYear && request.FromYear == request.ToYear)
        {
            return new StageTransitionResult(false, "INVALID_TRANSITION",
                "الانتقال بين السنوات يتطلب موسمين مختلفين");
        }

        if (string.IsNullOrWhiteSpace(request.StudentCode) ||
            string.IsNullOrWhiteSpace(request.FromCycle) ||
            string.IsNullOrWhiteSpace(request.ToCycle) ||
            string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            return new StageTransitionResult(false, "INVALID_TRANSITION", "حقول الانتقال ناقصة");
        }

        return new StageTransitionResult(true, null, null);
    }
}
