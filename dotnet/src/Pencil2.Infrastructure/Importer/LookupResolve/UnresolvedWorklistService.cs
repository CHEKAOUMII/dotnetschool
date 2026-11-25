// Step 2b: unresolved worklist service — visible pending count, pending query,
// accept (creates an alias in the column's home table + triggers re-resolution),
// reject, withdraw-on-soft-delete, and the re-resolve action. Fail-closed:
// accepting without a suggestion, without the required scope, or for a reviewed
// row throws; cycles have no alias table (inference, not aliases).
using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Importer.LookupResolve;

public sealed record UnresolvedWorklistItem(
    string EntityType,
    long EntityRowId,
    string ColumnName,
    string RawText,
    string? SuggestedCanonical,
    double? Score,
    string Status);

/// <summary>
/// M27: writes an accepted canonical value back to the entity row that produced
/// the unresolved reference, so the worklist does not report success while the
/// lookup column stays NULL.
/// </summary>
public interface IUnresolvedEntityWriter
{
    Task<int> ApplyAsync(
        string entityType, long entityRowId, string columnName, string canonical,
        CancellationToken ct = default);
}

public sealed class UnresolvedWorklistService
{
    private readonly IUnresolvedReferenceSink _sink;
    private readonly IAliasWriter _aliases;
    private readonly IUnitOfWork _unit;
    private readonly IActorProvider _actor;
    private readonly Func<CancellationToken, Task<int>>? _reResolve;
    private readonly TimeProvider _clock;
    private readonly IUnresolvedEntityWriter? _entityWriter;

    public UnresolvedWorklistService(
        IUnresolvedReferenceSink sink,
        IAliasWriter aliases,
        IUnitOfWork unit,
        IActorProvider? actor = null,
        Func<CancellationToken, Task<int>>? reResolve = null,
        TimeProvider? clock = null,
        IUnresolvedEntityWriter? entityWriter = null)
    {
        ArgumentNullException.ThrowIfNull(unit);
        _sink = sink;
        _aliases = aliases;
        _unit = unit;
        _actor = actor ?? new WorklistDefaultActorProvider();
        _reResolve = reResolve;
        _clock = clock ?? TimeProvider.System;
        _entityWriter = entityWriter;
    }

    /// <summary>Visible unresolved count (pending rows).</summary>
    public Task<long> PendingCountAsync(CancellationToken ct = default) =>
        _sink.CountAsync(UnresolvedStatus.Pending, ct);

    public Task<long> CountByStatusAsync(string status, CancellationToken ct = default) =>
        _sink.CountAsync(status, ct);

    public async Task<IReadOnlyList<UnresolvedWorklistItem>> PendingAsync(int take = 200, CancellationToken ct = default)
    {
        IReadOnlyList<UnresolvedReferenceRow> rows = await _sink.ListAsync(UnresolvedStatus.Pending, take, ct).ConfigureAwait(false);
        return rows.Select(r => new UnresolvedWorklistItem(
            r.EntityType, r.EntityRowId, r.ColumnName, r.RawText,
            r.SuggestedCanonical, r.Score, r.Status)).ToList();
    }

    /// <summary>
    /// Accepts the suggestion: creates the alias (C1 + version stamp), marks the
    /// row accepted, and triggers re-resolution. Returns the re-resolved count
    /// (0 when no re-resolve callback is wired).
    /// </summary>
    public async Task<int> AcceptSuggestionAsync(
        string entityType, long entityRowId, string columnName, string? reviewedBy = null,
        string? scopeCycle = null, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.ImportWrite);
        string reviewer = !string.IsNullOrWhiteSpace(reviewedBy)
            ? reviewedBy
            : (!string.IsNullOrWhiteSpace(_actor.Current.Username) ? _actor.Current.Username : "system");

        return await _unit.ExecuteAsync(async token =>
        {
            UnresolvedReferenceRow row =
                await RequirePendingAsync(entityType, entityRowId, columnName, token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(row.SuggestedCanonical))
            {
                throw new BusinessRuleException(
                    "لا يوجد اقتراح جاهز للقبول لهذا العنصر.",
                    "WORKLIST_NO_SUGGESTION");
            }

            string kind = LookupKindFor(columnName);
            string normalized = LookupNormalizer.Normalize(row.RawText);
            string suggestion = row.SuggestedCanonical!.Trim();
            switch (kind)
            {
                case LookupKinds.Level:
                    RequireScope(scopeCycle, "cycle", entityType, entityRowId, columnName);
                    await _aliases.WriteLevelAliasesAsync(
                        [new LevelAliasRow(null, scopeCycle!, row.RawText, normalized,
                            LookupNormalizer.Version, suggestion, "worklist")], token).ConfigureAwait(false);
                    break;
                case LookupKinds.Subject:
                    RequireScope(scopeCycle, "cycle", entityType, entityRowId, columnName);
                    await _aliases.WriteSubjectAliasesAsync(
                        [new SubjectAliasRow(null, scopeCycle, row.RawText, normalized,
                            LookupNormalizer.Version, suggestion, "worklist")], token).ConfigureAwait(false);
                    break;
                case LookupKinds.Section:
                    RequireScope(scopeCycle, "cycle", entityType, entityRowId, columnName);
                    await _aliases.WriteSectionAliasesAsync(
                        [new SectionAliasRow(scopeCycle!, row.RawText, normalized,
                            LookupNormalizer.Version, suggestion, "worklist")], token).ConfigureAwait(false);
                    break;
                default:
                    throw new BusinessRuleException(
                        "هذا الحقل لا يدعم القبول المباشر من قائمة العناصر غير المحسومة.",
                        "WORKLIST_UNSUPPORTED_COLUMN");
            }

            // The entity write and the reviewed stamp are one transaction: a
            // failure after the write must not leave an accepted-but-unapplied row.
            int applied = _entityWriter is null
                ? 0
                : await _entityWriter.ApplyAsync(entityType, entityRowId, columnName, suggestion, token)
                    .ConfigureAwait(false);
            await _sink.MarkReviewedAsync(
                entityType, entityRowId, columnName, UnresolvedStatus.Accepted,
                reviewer, _clock.GetUtcNow().UtcDateTime, token).ConfigureAwait(false);
            return applied + await ReResolveAsync(token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    public async Task RejectAsync(
        string entityType, long entityRowId, string columnName, string? reviewedBy = null, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.ImportWrite);
        string reviewer = !string.IsNullOrWhiteSpace(reviewedBy)
            ? reviewedBy
            : (!string.IsNullOrWhiteSpace(_actor.Current.Username) ? _actor.Current.Username : "system");

        await RequirePendingAsync(entityType, entityRowId, columnName, ct).ConfigureAwait(false);
        await _sink.MarkReviewedAsync(
            entityType, entityRowId, columnName, UnresolvedStatus.Rejected,
            reviewer, _clock.GetUtcNow().UtcDateTime, ct).ConfigureAwait(false);
    }

    /// <summary>Withdraws pending rows when the owner is soft-deleted (parent wires this).</summary>
    public Task WithdrawForOwnerAsync(string entityType, long entityRowId, CancellationToken ct = default) =>
        _sink.WithdrawForOwnerAsync(entityType, entityRowId, ct);

    /// <summary>Re-resolve action: re-runs resolution after alias changes.</summary>
    public Task<int> ReResolveAsync(CancellationToken ct = default) =>
        _reResolve is null ? Task.FromResult(0) : _reResolve(ct);

    private async Task<UnresolvedReferenceRow> RequirePendingAsync(
        string entityType, long entityRowId, string columnName, CancellationToken ct)
    {
        UnresolvedReferenceRow? row = await _sink.GetAsync(entityType, entityRowId, columnName, ct).ConfigureAwait(false);
        if (row is null)
        {
            throw new BusinessRuleException(
                "العنصر المطلوب غير موجود في قائمة العناصر غير المحسومة.",
                "WORKLIST_ROW_NOT_FOUND");
        }

        if (!string.Equals(row.Status, UnresolvedStatus.Pending, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "تمت مراجعة هذا العنصر مسبقًا؛ يرجى تحديث القائمة.",
                "WORKLIST_ALREADY_REVIEWED");
        }

        return row;
    }

    private static string LookupKindFor(string column) => column switch
    {
        "level" or "level_code" => LookupKinds.Level,
        "subject" or "subject_code" => LookupKinds.Subject,
        "section" or "from_section" or "to_section" => LookupKinds.Section,
        "cycle_code" => throw new BusinessRuleException(
            "مقترحات السلك التعليمي تُحسم عبر الاستدلال أو السياسة، وليس عبر جدول المرادفات.",
            "WORKLIST_CYCLE_NO_ALIASES"),
        _ => throw new BusinessRuleException(
            "هذا الحقل لا يملك جدول مرادفات معتمد.",
            "WORKLIST_UNSUPPORTED_COLUMN"),
    };

    private static void RequireScope(
        string? scope, string scopeName, string entityType, long entityRowId, string columnName)
    {
        _ = scopeName;
        _ = entityType;
        _ = entityRowId;
        _ = columnName;
        if (string.IsNullOrWhiteSpace(scope))
        {
            throw new BusinessRuleException(
                "قبول هذا المقترح يتطلب تحديد السلك التعليمي المرتبط بالسجل.",
                "WORKLIST_SCOPE_REQUIRED");
        }
    }

    private sealed class WorklistDefaultActorProvider : IActorProvider
    {
        private static readonly ActorContext DefaultContext =
            new(1, string.Empty, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Admin }, "system");

        public ActorContext Current => DefaultContext;
    }
}
