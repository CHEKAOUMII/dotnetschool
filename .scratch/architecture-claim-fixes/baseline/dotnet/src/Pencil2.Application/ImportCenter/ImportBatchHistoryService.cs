// Import-boundary ticket 04 (metadata milestone): authorized metadata history
// queries over the general import-attempt ledger. Authorization happens BEFORE
// any ledger read: the session actor must hold Capability.ImportWrite, the
// session cycle must be present and the active session school year (the Staff
// ISchoolYearProvider) must exist and match the existing YYYY/YYYY format.
// Initial scope is the caller's own attempts bound to the session school year and
// cycle. Unknown-context refusal attempts never list and surface only through
// exact-id GetAsync, minimally, and only for their owning actor. This service
// reads no raw evidence, decodes no audit JSON and offers no all-user/admin
// browsing.

using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Application.Students;

namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Application boundary for import-attempt metadata history. The UI consumes
/// <see cref="ImportBatchSummary"/> only; no EF or domain entity crosses it.
/// </summary>
public sealed class ImportBatchHistoryService
{
    /// <summary>Default list size.</summary>
    public const int DefaultListLimit = 20;

    /// <summary>Hard ceiling for one history page; the reader applies the same ceiling.</summary>
    public const int MaxListLimit = 100;

    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider _schoolYears;
    private readonly IImportBatchHistoryReader _reader;

    public ImportBatchHistoryService(
        IActorProvider actor,
        ISchoolYearProvider schoolYears,
        IImportBatchHistoryReader reader)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(schoolYears);
        ArgumentNullException.ThrowIfNull(reader);
        _actor = actor;
        _schoolYears = schoolYears;
        _reader = reader;
    }

    /// <summary>
    /// The caller's own attempts bound to the session school year and cycle,
    /// newest first. <paramref name="maxCount"/> is clamped to
    /// [1, <see cref="MaxListLimit"/>].
    /// </summary>
    public async Task<IReadOnlyList<ImportBatchSummary>> ListAsync(
        int maxCount = DefaultListLimit,
        CancellationToken ct = default)
    {
        (ActorContext actor, string cycle, string year) = await RequireContextAsync(ct).ConfigureAwait(false);
        int limit = Math.Clamp(maxCount, 1, MaxListLimit);
        return await _reader.ListInScopeAsync(actor.UserId, year, cycle, limit, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The caller's own attempt with <paramref name="batchId"/>, or null when it
    /// is missing, owned by someone else, or bound to another year/cycle. A
    /// caller's own unknown-context refusal attempt comes back as the minimal
    /// summary (identity, status, timestamps, stable refusal code) with every
    /// context and source field cleared.
    /// </summary>
    public async Task<ImportBatchSummary?> GetAsync(long batchId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchId);
        (ActorContext actor, string cycle, string year) = await RequireContextAsync(ct).ConfigureAwait(false);

        ImportBatchSummary? summary = await _reader.FindOwnAsync(batchId, actor.UserId, ct).ConfigureAwait(false);
        if (summary is null)
        {
            return null;
        }

        if (!summary.HasKnownContext)
        {
            return MinimalUnknownContext(summary);
        }

        bool inScope = string.Equals(summary.SchoolYear!.Trim(), year, StringComparison.OrdinalIgnoreCase)
            && string.Equals(summary.CycleCode!.Trim(), cycle, StringComparison.OrdinalIgnoreCase);
        return inScope ? summary : null;
    }

    private async Task<(ActorContext Actor, string Cycle, string Year)> RequireContextAsync(CancellationToken ct)
    {
        // AppSession.Current fails closed with AUTH_REQUIRED when signed out;
        // Require then fails closed with FORBIDDEN for roles without the capability.
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.ImportWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        string? activeYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(false);
        // Existing contract: YYYY/YYYY, INVALID_SCHOOL_YEAR when missing or malformed.
        string year = StudentValidation.RequireSchoolYear(activeYear);
        return (actor, cycle, year);
    }

    private static ImportBatchSummary MinimalUnknownContext(ImportBatchSummary summary) =>
        summary with
        {
            Kind = null,
            SchoolYear = null,
            CycleCode = null,
            SourceFileName = null,
            CommittedCount = 0,
            SkippedCount = 0,
            RejectedCount = 0,
            CountUnit = null,
            GradeBatchId = null,
        };
}
