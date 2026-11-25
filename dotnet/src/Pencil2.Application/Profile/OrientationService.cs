// M9 orientation: error-contract normalize + import validation + stage transitions.
// Spec: js/shared/errors/orientation-error-contract.js,
// main/ipc/orientation.js (bulkUpsert/list/stats/clearYear/delete),
// main/repos/stage-transition.js (Slice 6 seam).

using System.Text.RegularExpressions;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Councils;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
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

    Task<OrientationRepositorySnapshot> LoadWorkspaceAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<OrientationOperationOutcome> SaveChoicesAsync(
        string schoolYear, string cycleCode, SaveOrientationChoicesRequest request, string actorName,
        CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<OrientationOperationOutcome> ApproveDecisionAsync(
        string schoolYear, string cycleCode, ApproveOrientationDecisionRequest request,
        long actorUserId, string actorName, DateTime approvedAtUtc, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<OrientationOperationOutcome> ReopenDecisionAsync(
        string schoolYear, string cycleCode, ReopenOrientationDecisionRequest request,
        long actorUserId, string actorName, CancellationToken ct = default) =>
        throw new NotSupportedException();

    Task<OrientationBatchApplyResult> ApplyChoicesBatchAsync(
        string schoolYear, string cycleCode, IReadOnlyList<OrientationChoiceImportRow> rows, string actorName,
        CancellationToken ct = default) =>
        throw new NotSupportedException();
}

/// <summary>Actor-scoped application boundary over the orientation port.</summary>
public sealed class OrientationService
{
    public const string OrientationPageId = "students-orientation";

    private readonly IOrientationRepository _repo;
    private readonly IActorProvider _actor;
    private readonly IAcademicWriteGuard _guard;
    private readonly IClassCouncilDecisionSummaryReader? _councilSummaryReader;
    private readonly TimeProvider _clock;

    public OrientationService(
        IOrientationRepository repo,
        IActorProvider actor,
        IAcademicWriteGuard? guard = null,
        IClassCouncilDecisionSummaryReader? councilSummaryReader = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _actor = actor;
        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance);
        _councilSummaryReader = councilSummaryReader;
        _clock = clock ?? TimeProvider.System;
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

    [ReadOnlyOperation("Evaluates orientation choices write capability without writing.")]
    public AcademicWriteDecision EvaluateChoicesWriteAccess(string schoolYear) =>
        _guard.Evaluate(AcademicWriteIntent.ForYear(Capability.OrientationWrite, schoolYear));

    [ReadOnlyOperation("Evaluates orientation decision approval capability without writing.")]
    public AcademicWriteDecision EvaluateDecisionApprovalAccess(string schoolYear) =>
        _guard.Evaluate(AcademicWriteIntent.ForYear(Capability.OrientationApprove, schoolYear));

    public async Task<OrientationWorkspaceSnapshot> LoadWorkspaceAsync(
        string schoolYear,
        OrientationCaseFilter? filter = null,
        CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.PageView(OrientationPageId));
        string cycleCode = AccessPolicy.RequireCycle(actor);
        string validYear = SchoolYearCalendar.ValidateSchoolYear(schoolYear);

        OrientationRepositorySnapshot snapshot =
            await _repo.LoadWorkspaceAsync(validYear, cycleCode, ct).ConfigureAwait(false);

        IReadOnlyDictionary<string, StudentCouncilDecisionSummary>? councilMap = null;
        if (_councilSummaryReader is not null)
        {
            councilMap = await _councilSummaryReader
                .ListApprovedByYearAsync(validYear, cycleCode, ct)
                .ConfigureAwait(false);
        }

        IReadOnlyList<OrientationCaseDto> enriched = councilMap is null || councilMap.Count == 0
            ? snapshot.Cases
            : snapshot.Cases.Select(c =>
                councilMap.TryGetValue(c.StudentCode, out StudentCouncilDecisionSummary? council)
                    ? c with
                    {
                        CouncilDecisionCode = council.DecisionCode,
                        CouncilDecisionLabel = council.DecisionLabel,
                        CouncilDecisionStatus = council.Status,
                    }
                    : c).ToList();

        IReadOnlyList<OrientationCaseDto> filtered = ApplyFilter(enriched, filter);
        IReadOnlyDictionary<string, string> streamLabels = snapshot.StreamOptions
            .ToDictionary(s => s.Code, s => s.LabelAr, StringComparer.OrdinalIgnoreCase);
        OrientationKpiSummary summary = ComputeSummary(filtered, snapshot.CurrentSchoolName, streamLabels);

        return new OrientationWorkspaceSnapshot(
            snapshot.SchoolYear,
            snapshot.CycleCode,
            snapshot.CurrentSchoolName,
            filtered,
            enriched,
            summary,
            snapshot.StreamOptions,
            snapshot.SectionOptions,
            snapshot.InstitutionOptions);
    }

    public async Task<OrientationOperationOutcome> SaveChoicesAsync(
        SaveOrientationChoicesRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string cycleCode = _guard.Require(AcademicWriteIntent.ForYear(Capability.OrientationWrite, request.SchoolYear));
        string validYear = SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);
        string actorName = ResolveActorName(_actor.Current);

        if (string.IsNullOrWhiteSpace(request.StudentCode))
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.InvalidChoices, "رمز مسار التلميذ مطلوب.");
        }

        List<OrientationChoiceEntry> normalizedChoices = NormalizeAndValidateChoices(request.Choices, out string? choiceError);
        if (choiceError is not null)
        {
            return new OrientationOperationOutcome(false, OrientationWorkflowErrorCodes.InvalidChoices, choiceError);
        }

        if (normalizedChoices.Count == 0)
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.InvalidChoices, "يجب إدخال رغبة واحدة على الأقل.");
        }

        if ((request.Average.HasValue && !double.IsFinite(request.Average.Value))
            || (request.RankNum.HasValue && request.RankNum.Value < 0))
        {
            return new OrientationOperationOutcome(
                false, "INVALID_NUMERIC_VALUE", "قيمة المعدل أو الرتبة غير صالحة.");
        }

        SaveOrientationChoicesRequest cleanRequest = request with
        {
            StudentCode = request.StudentCode.Trim(),
            SchoolYear = validYear,
            OriginStream = StudentOrientation.NormalizeOptional(request.OriginStream),
            Choices = normalizedChoices,
            Notes = StudentOrientation.NormalizeOptional(request.Notes),
        };

        return await _repo.SaveChoicesAsync(validYear, cycleCode, cleanRequest, actorName, ct).ConfigureAwait(false);
    }

    public async Task<OrientationOperationOutcome> ApproveDecisionAsync(
        ApproveOrientationDecisionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string cycleCode = _guard.Require(AcademicWriteIntent.ForYear(Capability.OrientationApprove, request.SchoolYear));
        string validYear = SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);
        ActorContext actor = _actor.Current;
        string actorName = ResolveActorName(actor);

        if (string.IsNullOrWhiteSpace(request.StudentCode))
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.InvalidDecision, "رمز مسار التلميذ مطلوب.");
        }

        if (string.IsNullOrWhiteSpace(request.AssignedStream))
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.InvalidDecision, "يجب تحديد المسلك أو الشعبة النهائية قبل الاعتماد.");
        }

        if (string.IsNullOrWhiteSpace(request.ReceivingInstitution))
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.InvalidDecision, "يجب تحديد مؤسسة الاستقبال قبل الاعتماد.");
        }

        ApproveOrientationDecisionRequest cleanRequest = request with
        {
            StudentCode = request.StudentCode.Trim(),
            SchoolYear = validYear,
            AssignedStream = request.AssignedStream.Trim(),
            ReceivingInstitution = request.ReceivingInstitution.Trim(),
            DeviationReason = StudentOrientation.NormalizeOptional(request.DeviationReason),
            Notes = StudentOrientation.NormalizeOptional(request.Notes),
        };

        return await _repo.ApproveDecisionAsync(
            validYear,
            cycleCode,
            cleanRequest,
            actor.UserId,
            actorName,
            _clock.GetUtcNow().UtcDateTime,
            ct).ConfigureAwait(false);
    }

    public async Task<OrientationOperationOutcome> ReopenDecisionAsync(
        ReopenOrientationDecisionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string cycleCode = _guard.Require(AcademicWriteIntent.ForYear(Capability.OrientationApprove, request.SchoolYear));
        string validYear = SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);
        ActorContext actor = _actor.Current;
        string actorName = ResolveActorName(actor);

        if (string.IsNullOrWhiteSpace(request.StudentCode))
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.InvalidDecision, "رمز مسار التلميذ مطلوب.");
        }

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            return new OrientationOperationOutcome(
                false, OrientationWorkflowErrorCodes.ReopenReasonRequired, "يجب إدخال سبب إعادة فتح قرار التوجيه للمراجعة.");
        }

        ReopenOrientationDecisionRequest cleanRequest = request with
        {
            StudentCode = request.StudentCode.Trim(),
            SchoolYear = validYear,
            Reason = request.Reason.Trim(),
        };

        return await _repo.ReopenDecisionAsync(validYear, cycleCode, cleanRequest, actor.UserId, actorName, ct)
            .ConfigureAwait(false);
    }

    public async Task<OrientationBatchPreview> PreviewChoicesBatchAsync(
        string schoolYear,
        IReadOnlyList<OrientationChoiceImportRow> rows,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.PageView(OrientationPageId));
        string cycleCode = AccessPolicy.RequireCycle(actor);
        string validYear = SchoolYearCalendar.ValidateSchoolYear(schoolYear);

        OrientationRepositorySnapshot snapshot =
            await _repo.LoadWorkspaceAsync(validYear, cycleCode, ct).ConfigureAwait(false);

        return BuildBatchPreview(validYear, cycleCode, snapshot, rows);
    }

    public async Task<OrientationBatchApplyResult> ApplyChoicesBatchAsync(
        string schoolYear,
        IReadOnlyList<OrientationChoiceImportRow> rows,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        string cycleCode = _guard.Require(AcademicWriteIntent.ForYear(Capability.OrientationWrite, schoolYear));
        string validYear = SchoolYearCalendar.ValidateSchoolYear(schoolYear);
        string actorName = ResolveActorName(_actor.Current);

        if (rows.Count == 0)
        {
            return new OrientationBatchApplyResult(false, "EMPTY_FILE", 0, 0, 0, 0, 0, []);
        }

        OrientationRepositorySnapshot snapshot =
            await _repo.LoadWorkspaceAsync(validYear, cycleCode, ct).ConfigureAwait(false);
        OrientationBatchPreview preview = BuildBatchPreview(validYear, cycleCode, snapshot, rows);

        HashSet<int> applicableRows = preview.Items
            .Where(i => i.Status is OrientationPreviewRowStatus.NewRequest or OrientationPreviewRowStatus.UpdateChoices)
            .Select(i => i.RowNumber)
            .ToHashSet();

        if (applicableRows.Count == 0)
        {
            List<string> skips = preview.Items
                .Where(i => i.Status != OrientationPreviewRowStatus.Unchanged)
                .Select(i => $"row {i.RowNumber}: {i.ReasonCode ?? i.Status.ToString()}")
                .Take(OrientationErrors.MaxSkipReasons)
                .ToList();

            bool allProtectedOrUnchanged = preview.ConflictOrErrorCount == 0;
            return new OrientationBatchApplyResult(
                allProtectedOrUnchanged,
                allProtectedOrUnchanged ? null : "INVALID_RECORD",
                0,
                0,
                preview.UnchangedCount,
                preview.ProtectedApprovedCount,
                preview.ConflictOrErrorCount,
                skips);
        }

        List<OrientationChoiceImportRow> cleanRows = rows
            .Where(r => applicableRows.Contains(r.RowNumber))
            .Select(r =>
            {
                List<OrientationChoiceEntry> normalized = NormalizeAndValidateChoices(r.Choices, out _);
                return r with
                {
                    StudentCode = r.StudentCode.Trim(),
                    SchoolYear = validYear,
                    OriginStream = StudentOrientation.NormalizeOptional(r.OriginStream),
                    Choices = normalized,
                    Notes = StudentOrientation.NormalizeOptional(r.Notes),
                };
            })
            .ToList();

        OrientationBatchApplyResult repoResult = await _repo
            .ApplyChoicesBatchAsync(validYear, cycleCode, cleanRows, actorName, ct)
            .ConfigureAwait(false);

        List<string> combinedSkips = preview.Items
            .Where(i => i.Status is not OrientationPreviewRowStatus.NewRequest
                and not OrientationPreviewRowStatus.UpdateChoices
                and not OrientationPreviewRowStatus.Unchanged)
            .Select(i => $"row {i.RowNumber}: {i.ReasonCode ?? i.Status.ToString()}")
            .Concat(repoResult.SkipReasons)
            .Take(OrientationErrors.MaxSkipReasons)
            .ToList();

        return repoResult with
        {
            UnchangedCount = repoResult.UnchangedCount + preview.UnchangedCount,
            ProtectedApprovedSkippedCount = repoResult.ProtectedApprovedSkippedCount + preview.ProtectedApprovedCount,
            RejectedCount = repoResult.RejectedCount + preview.ConflictOrErrorCount,
            SkipReasons = combinedSkips,
        };
    }

    public static IReadOnlyList<OrientationCaseDto> ApplyFilter(
        IReadOnlyList<OrientationCaseDto> cases,
        OrientationCaseFilter? filter)
    {
        if (filter is null)
        {
            return cases;
        }

        string search = (filter.SearchTerm ?? string.Empty).Trim();
        string? section = StudentOrientation.NormalizeOptional(filter.Section);
        string? finalStream = StudentOrientation.NormalizeOptional(filter.FinalStream);
        string? institution = StudentOrientation.NormalizeOptional(filter.ReceivingInstitution);

        return cases.Where(c =>
        {
            if (search.Length > 0)
            {
                bool matchesCode = c.StudentCode.Contains(search, StringComparison.OrdinalIgnoreCase);
                bool matchesName = c.FullName.Contains(search, StringComparison.OrdinalIgnoreCase);
                if (!matchesCode && !matchesName)
                {
                    return false;
                }
            }

            if (section is not null && !string.Equals(c.Section, section, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (finalStream is not null && !string.Equals(c.AssignedStream, finalStream, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (institution is not null && !string.Equals(c.ReceivingInstitution, institution, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (filter.TransferredOnly && !c.IsTransferred)
            {
                return false;
            }

            if (filter.Status.HasValue && c.DecisionStatus != filter.Status.Value)
            {
                return false;
            }

            return true;
        }).ToList();
    }

    public static OrientationKpiSummary ComputeSummary(
        IReadOnlyList<OrientationCaseDto> cases,
        string currentSchoolName,
        IReadOnlyDictionary<string, string>? streamLabels = null)
    {
        int total = cases.Count;
        int noRequest = 0;
        int underReview = 0;
        int approved = 0;
        int transferred = 0;
        int deviated = 0;

        Dictionary<string, int> streamCounts = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> institutionCounts = new(StringComparer.OrdinalIgnoreCase);

        foreach (OrientationCaseDto item in cases)
        {
            switch (item.DecisionStatus)
            {
                case OrientationDecisionStatus.NoRequest:
                    noRequest++;
                    break;
                case OrientationDecisionStatus.UnderReview:
                    underReview++;
                    break;
                case OrientationDecisionStatus.Approved:
                    approved++;
                    break;
            }

            if (item.IsTransferred)
            {
                transferred++;
            }

            if (item.DiffersFromChoices)
            {
                deviated++;
            }

            string? finalStream = StudentOrientation.NormalizeOptional(item.AssignedStream);
            if (finalStream is not null)
            {
                streamCounts[finalStream] = streamCounts.GetValueOrDefault(finalStream) + 1;
            }

            string? inst = StudentOrientation.NormalizeOptional(item.ReceivingInstitution);
            if (inst is not null)
            {
                institutionCounts[inst] = institutionCounts.GetValueOrDefault(inst) + 1;
            }
        }

        List<OrientationStreamStat> streamStats = streamCounts
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new OrientationStreamStat(
                kv.Key,
                streamLabels is not null && streamLabels.TryGetValue(kv.Key, out string? label) ? label : kv.Key,
                kv.Value))
            .ToList();

        string normalizedCurrent = NormalizeInstitutionKey(currentSchoolName);
        List<OrientationInstitutionStat> institutionStats = institutionCounts
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new OrientationInstitutionStat(
                kv.Key,
                kv.Value,
                normalizedCurrent.Length > 0 && !string.Equals(NormalizeInstitutionKey(kv.Key), normalizedCurrent, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        return new OrientationKpiSummary(
            total,
            noRequest,
            underReview,
            approved,
            transferred,
            deviated,
            streamStats,
            institutionStats);
    }

    public static bool IsExternalTransfer(
        OrientationDecisionStatus status,
        string? receivingInstitution,
        string? currentSchoolName)
    {
        if (status != OrientationDecisionStatus.Approved)
        {
            return false;
        }

        string rec = NormalizeInstitutionKey(receivingInstitution);
        if (rec.Length == 0)
        {
            return false;
        }

        string current = NormalizeInstitutionKey(currentSchoolName);
        if (current.Length == 0)
        {
            // When school identity name is not configured yet, check against explicit external indicator?
            // Safer: cannot prove institution differs from unconfigured current school, so return false.
            return false;
        }

        return !string.Equals(rec, current, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeInstitutionKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return Regex.Replace(value.Trim(), @"\s+", " ");
    }

    private static string ResolveActorName(ActorContext actor) =>
        !string.IsNullOrWhiteSpace(actor.Username) ? actor.Username.Trim() : $"user:{actor.UserId}";

    private static List<OrientationChoiceEntry> NormalizeAndValidateChoices(
        IReadOnlyList<OrientationChoiceEntry>? choices,
        out string? error)
    {
        error = null;
        if (choices is null)
        {
            return [];
        }

        List<OrientationChoiceEntry> result = [];
        HashSet<string> seenKeys = new(StringComparer.OrdinalIgnoreCase);

        foreach (OrientationChoiceEntry entry in choices.OrderBy(c => c.Rank))
        {
            string? stream = StudentOrientation.NormalizeOptional(entry.StreamCode);
            string? inst = StudentOrientation.NormalizeOptional(entry.TargetInstitution);
            if (stream is null && inst is null)
            {
                continue;
            }

            if (stream is null)
            {
                error = $"يجب تحديد الشعبة أو المسلك في الرغبة رقم {entry.Rank}.";
                return [];
            }

            string key = $"{stream}\u001F{inst ?? string.Empty}";
            if (!seenKeys.Add(key))
            {
                error = "توجد رغبات مكررة بنفس المسلك والمؤسسة.";
                return [];
            }

            result.Add(new OrientationChoiceEntry(result.Count + 1, stream, inst));
        }

        return result;
    }

    private static OrientationBatchPreview BuildBatchPreview(
        string schoolYear,
        string cycleCode,
        OrientationRepositorySnapshot snapshot,
        IReadOnlyList<OrientationChoiceImportRow> rows)
    {
        Dictionary<string, OrientationCaseDto> existingCases = snapshot.Cases
            .ToDictionary(c => c.StudentCode, StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenCodes = new(StringComparer.OrdinalIgnoreCase);
        List<OrientationBatchPreviewItem> items = new(rows.Count);

        int newCount = 0;
        int updateCount = 0;
        int unchangedCount = 0;
        int protectedCount = 0;
        int conflictCount = 0;

        foreach (OrientationChoiceImportRow row in rows)
        {
            string code = (row.StudentCode ?? string.Empty).Trim();
            if (code.Length == 0)
            {
                conflictCount++;
                items.Add(new OrientationBatchPreviewItem(
                    row.RowNumber, code, null, OrientationPreviewRowStatus.InvalidRow,
                    "MISSING_STUDENT_CODE", "رمز مسار مفقود."));
                continue;
            }

            if (!seenCodes.Add(code))
            {
                conflictCount++;
                items.Add(new OrientationBatchPreviewItem(
                    row.RowNumber, code, null, OrientationPreviewRowStatus.DuplicateInBatch,
                    "DUPLICATE_STUDENT_CODE", "رمز مسار مكرر داخل نفس الدفعة."));
                continue;
            }

            if (!string.Equals(row.SchoolYear?.Trim(), schoolYear, StringComparison.Ordinal))
            {
                conflictCount++;
                items.Add(new OrientationBatchPreviewItem(
                    row.RowNumber, code, null, OrientationPreviewRowStatus.YearMismatch,
                    "SCHOOL_YEAR_MISMATCH", $"سنة الصف ({row.SchoolYear}) لا تطابق سنة البيانات ({schoolYear})."));
                continue;
            }

            if (!snapshot.YearStudentIndex.TryGetValue(code, out OrientationStudentIndexEntry? studentIndex))
            {
                conflictCount++;
                items.Add(new OrientationBatchPreviewItem(
                    row.RowNumber, code, null, OrientationPreviewRowStatus.UnknownStudent,
                    OrientationWorkflowErrorCodes.StudentNotFound, "التلميذ غير مسجل في هذه السنة."));
                continue;
            }

            if (!string.Equals(studentIndex.CycleCode, cycleCode, StringComparison.OrdinalIgnoreCase))
            {
                conflictCount++;
                items.Add(new OrientationBatchPreviewItem(
                    row.RowNumber, code, studentIndex.FullName, OrientationPreviewRowStatus.ForeignCycle,
                    OrientationWorkflowErrorCodes.ForeignCycle, "التلميذ ينتمي إلى سلك تعليمي آخر."));
                continue;
            }

            List<OrientationChoiceEntry> normalizedChoices = NormalizeAndValidateChoices(row.Choices, out string? choiceError);
            if (choiceError is not null || normalizedChoices.Count == 0)
            {
                conflictCount++;
                items.Add(new OrientationBatchPreviewItem(
                    row.RowNumber, code, studentIndex.FullName, OrientationPreviewRowStatus.InvalidRow,
                    OrientationWorkflowErrorCodes.InvalidChoices, choiceError ?? "لا توجد رغبة صالحة في الصف."));
                continue;
            }

            if ((row.Average.HasValue && !double.IsFinite(row.Average.Value))
                || (row.RankNum.HasValue && row.RankNum.Value < 0))
            {
                conflictCount++;
                items.Add(new OrientationBatchPreviewItem(
                    row.RowNumber, code, studentIndex.FullName, OrientationPreviewRowStatus.InvalidRow,
                    "INVALID_NUMERIC_VALUE", "قيمة المعدل أو الرتبة غير صالحة."));
                continue;
            }

            if (!existingCases.TryGetValue(code, out OrientationCaseDto? current) || current.OrientationId is null)
            {
                newCount++;
                items.Add(new OrientationBatchPreviewItem(
                    row.RowNumber, code, studentIndex.FullName, OrientationPreviewRowStatus.NewRequest,
                    null, "طلب جديد."));
                continue;
            }

            if (current.DecisionStatus == OrientationDecisionStatus.Approved)
            {
                protectedCount++;
                items.Add(new OrientationBatchPreviewItem(
                    row.RowNumber, code, studentIndex.FullName, OrientationPreviewRowStatus.ProtectedApproved,
                    OrientationWorkflowErrorCodes.ApprovedProtected, "القرار معتمد ومحمّي من الكتابة فوقه."));
                continue;
            }

            if (AreChoicesEquivalent(current, normalizedChoices, row))
            {
                unchangedCount++;
                items.Add(new OrientationBatchPreviewItem(
                    row.RowNumber, code, studentIndex.FullName, OrientationPreviewRowStatus.Unchanged,
                    null, "مطابق للمسجل مسبقاً."));
                continue;
            }

            updateCount++;
            items.Add(new OrientationBatchPreviewItem(
                row.RowNumber, code, studentIndex.FullName, OrientationPreviewRowStatus.UpdateChoices,
                null, "تحديث رغبات قيد المراجعة."));
        }

        return new OrientationBatchPreview(
            schoolYear,
            cycleCode,
            rows.Count,
            newCount,
            updateCount,
            unchangedCount,
            protectedCount,
            conflictCount,
            CanApply: newCount + updateCount > 0,
            items);
    }

    private static bool AreChoicesEquivalent(
        OrientationCaseDto existing,
        List<OrientationChoiceEntry> incomingChoices,
        OrientationChoiceImportRow incomingRow)
    {
        if (existing.RankedChoices.Count != incomingChoices.Count)
        {
            return false;
        }

        for (int i = 0; i < existing.RankedChoices.Count; i++)
        {
            OrientationChoiceEntry a = existing.RankedChoices[i];
            OrientationChoiceEntry b = incomingChoices[i];
            if (!string.Equals(a.StreamCode, b.StreamCode, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(a.TargetInstitution, b.TargetInstitution, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        string? incomingOrigin = StudentOrientation.NormalizeOptional(incomingRow.OriginStream);
        if (incomingOrigin is not null
            && !string.Equals(existing.OriginStream, incomingOrigin, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (incomingRow.Average.HasValue && existing.Average != incomingRow.Average)
        {
            return false;
        }

        if (incomingRow.RankNum.HasValue && existing.RankNum != incomingRow.RankNum)
        {
            return false;
        }

        string? incomingNotes = StudentOrientation.NormalizeOptional(incomingRow.Notes);
        if (incomingNotes is not null && !string.Equals(existing.Notes, incomingNotes, StringComparison.Ordinal))
        {
            return false;
        }

        return true;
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
