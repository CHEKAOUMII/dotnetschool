using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Audit;
using CycleProfileAssignment = Pencil2.Domain.Lookups.CycleProfileAssignment;

namespace Pencil2.Infrastructure.Data.StageRules;

public sealed partial class EfRulePackageService : IRulePackageService
{
    private readonly IDbContextFactory<Pencil2DbContext> _factory;
    private readonly ICorrectionSession _session;
    private readonly IAcademicWriteGuard _guard;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<Guid, ReviewedPackage> _reviews = new();

    public EfRulePackageService(IDbContextFactory<Pencil2DbContext> factory,
        ICorrectionSession session, IAcademicWriteGuard guard, TimeProvider clock)
    {
        _factory = factory;
        _session = session;
        _guard = guard;
        _clock = clock;
    }

    public async Task<RulePackageReview> PreviewAsync(string schoolYear, string cycleCode, string json,
        CancellationToken ct = default)
    {
        string year = SchoolYearCalendar.ValidateSchoolYear(schoolYear);
        string currentYear = SchoolYearCalendar.FromTimeProvider(_clock);
        if (string.CompareOrdinal(year, currentYear) > 0)
        {
            throw new InvalidOperationException("Package review requires a current or prior school year.");
        }

        bool isHistorical = string.CompareOrdinal(year, currentYear) < 0;
        if (isHistorical)
        {
            RequireHistoricalPreview(year, cycleCode);
        }
        else
        {
            RequireWrite(year, cycleCode);
        }

        CorrectionSessionStamp stamp = _session.CorrectionStamp;
        ActorContext actor = _session.Current;
        if (isHistorical)
        {
            RequireHistoricalSession(year, cycleCode, actor.UserId, stamp);
        }
        else
        {
            RequireSession(year, cycleCode, actor.UserId, stamp);
        }

        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct);
        RuleSet source = isHistorical ? await PublishedSourceAsync(db, year, ct) : await ActiveAsync(db, year, ct);
        RulePackageValidationContext catalog = await CatalogAsync(db, year, cycleCode, ct);
        RulePackageResult parsed = RulePackageCodec.Parse(json, catalog);
        if (!parsed.Ok)
        {
            return new RulePackageReview(null, null, parsed.Diagnostics, false, null);
        }

        RulePackage package = parsed.Package!;
        if (package.AbsenceRisk is not null)
        {
            return new RulePackageReview(null, null,
                [new RulePackageDiagnostic("PACKAGE_ABSENCE_RISK_UNSUPPORTED", "$.absenceRisk",
                    "Absence-risk parameters are not yet applied by the analytics runtime.")], false, null);
        }

        (RulePackage oldPackage, bool legacy) = await ReadPackageAsync(db, source, cycleCode, package, ct);
        RulePackagePreview preview = BuildPreview(oldPackage, package, legacy);
        if (isHistorical)
        {
            RequireHistoricalSession(year, cycleCode, actor.UserId, stamp);
        }
        else
        {
            RequireSession(year, cycleCode, actor.UserId, stamp);
        }

        if (_reviews.Count >= 128)
        {
            throw new BusinessRuleException(
                "يوجد عدد كبير من مراجعات حزم القواعد المعلقة؛ يرجى إلغاء مراجعة سابقة أولاً.",
                "TOO_MANY_PENDING_REVIEWS");
        }

        Guid token = Guid.NewGuid();
        string catalogHash = CatalogHash(catalog);
        var reviewed = new ReviewedPackage(year, cycleCode, source.Id, source.Revision, source.Status,
            actor.UserId, stamp, RolesHash(actor), parsed.CanonicalJson!, parsed.ContentHash!, catalogHash, isHistorical);
        if (!_reviews.TryAdd(token, reviewed))
        {
            throw new InvalidOperationException("Unable to create a unique package review.");
        }

        var correction = new RulePackageCorrectionRequest(year, cycleCode, source.Id, source.Revision,
            source.Status, parsed.ContentHash!, catalogHash, parsed.CanonicalJson!, string.Empty);
        return new RulePackageReview(token, preview, Array.Empty<RulePackageDiagnostic>(), legacy,
            parsed.CanonicalJson, correction);
    }

    public async Task<int> PublishAsync(Guid token, string reason, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (!_reviews.TryRemove(token, out ReviewedPackage? reviewed))
        {
            throw new InvalidOperationException("The package review is missing or already used.");
        }

        RequireReviewedSession(reviewed);
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct);
        return await RuleRevisionPublisher.InTransactionAsync(db, async () =>
        {
            RequireReviewedSession(reviewed);
            RuleSet active = await ActiveAsync(db, reviewed.Year, ct);
            if (active.Id != reviewed.RuleSetId || active.Revision != reviewed.Revision)
            {
                throw new InvalidOperationException("The reviewed rule revision is no longer active.");
            }

            RulePackageValidationContext catalog = await CatalogAsync(db, reviewed.Year, reviewed.Cycle, ct);
            if (CatalogHash(catalog) != reviewed.CatalogHash)
            {
                throw new InvalidOperationException("The destination catalog changed after review.");
            }

            RulePackageResult parsed = RulePackageCodec.Parse(reviewed.CanonicalJson, catalog);
            if (!parsed.Ok || parsed.ContentHash != reviewed.ContentHash || parsed.Package!.AbsenceRisk is not null)
            {
                throw new InvalidOperationException("The reviewed package no longer validates.");
            }

            RuleSet draft = await RuleRevisionPublisher.CloneDraftAsync(db, active,
                ActorName(_session.Current), reason.Trim(), ct);
            await ReplaceCycleAsync(db, draft, parsed.Package, reason.Trim(), ct);
            db.AuditLog.Add(new AuditLogEntry
            {
                UtcAt = db.UtcNow,
                ActorUserId = reviewed.ActorId,
                Action = AuditAction.Imported,
                EntityType = "RulePackage",
                EntityId = draft.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                CycleCode = reviewed.Cycle,
                BeforeJson = JsonSerializer.Serialize(new { reviewed.Year, reviewed.RuleSetId, reviewed.Revision }),
                AfterJson = JsonSerializer.Serialize(new { reviewed.ContentHash, parsed.Package.Source.MemoRef }),
                Reason = reason.Trim(),
            });
            await RuleRevisionPublisher.PublishAsync(db, draft, active, ct);
            RequireReviewedSession(reviewed);
            return draft.Id;
        }, ct);
    }

    public async Task<int> PublishHistoricalAsync(Guid token, RulePackageCorrectionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Reason);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.CanonicalJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ContentHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.CatalogHash);
        if (!_reviews.TryRemove(token, out ReviewedPackage? reviewed))
        {
            throw new InvalidOperationException("The package review is missing or already used.");
        }

        if (!reviewed.IsHistorical)
        {
            throw new InvalidOperationException("Historical package publication requires a historical review.");
        }

        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("Historical package publication requires a confirmed operation.");
        if (!confirmation.Matches(RulePackageCorrection.For(request))
            || confirmation.Reason != request.Reason.Trim()
            || confirmation.ActorId != reviewed.ActorId)
        {
            throw new InvalidOperationException("The package correction differs from the confirmed operation.");
        }

        if (request.SchoolYear != reviewed.Year || request.CycleCode != reviewed.Cycle
            || request.ExpectedRuleSetId != reviewed.RuleSetId || request.ExpectedRevision != reviewed.Revision
            || request.ExpectedStatus != reviewed.Status || request.ContentHash != reviewed.ContentHash
            || request.CatalogHash != reviewed.CatalogHash || request.CanonicalJson != reviewed.CanonicalJson)
        {
            throw new InvalidOperationException("The package correction differs from the reviewed package.");
        }

        RequireHistoricalSession(reviewed.Year, reviewed.Cycle, reviewed.ActorId, reviewed.Stamp);
        ActorContext currentActor = _session.Current;
        if (RolesHash(currentActor) != reviewed.RolesHash)
        {
            throw new InvalidOperationException("The package review roles changed.");
        }

        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct);
        return await RuleRevisionPublisher.InTransactionAsync(db, async () =>
        {
            RequireHistoricalSession(reviewed.Year, reviewed.Cycle, reviewed.ActorId, reviewed.Stamp);
            confirmation.RequireValid();
            RuleSet published = await PublishedSourceAsync(db, reviewed.Year, ct);
            if (published.Id != reviewed.RuleSetId || published.Revision != reviewed.Revision
                || published.Status != reviewed.Status)
            {
                throw new InvalidOperationException("The reviewed rule revision is no longer the published revision.");
            }

            RulePackageValidationContext catalog = await CatalogAsync(db, reviewed.Year, reviewed.Cycle, ct);
            if (CatalogHash(catalog) != reviewed.CatalogHash)
            {
                throw new InvalidOperationException("The destination catalog changed after review.");
            }

            RulePackageResult parsed = RulePackageCodec.Parse(reviewed.CanonicalJson, catalog);
            if (!parsed.Ok || parsed.ContentHash != reviewed.ContentHash || parsed.Package!.AbsenceRisk is not null)
            {
                throw new InvalidOperationException("The reviewed package no longer validates.");
            }

            RulePackageCorrectionPlan plan = await RulePackageCorrectionPlan.CreateAsync(db, request, published,
                ActorName(_session.Current), reviewed.ActorId, parsed.Package, ct);
            using (plan.Enter())
            {
                string actorCycle = _guard.Require(new AcademicWriteIntent(Capability.RuleEdit, request.SchoolYear,
                    Operation: RulePackageCorrection.Operation, RuleCorrection: plan.Operation));
                if (actorCycle != request.CycleCode)
                {
                    throw new InvalidOperationException("The package correction cycle changed.");
                }

                RuleSet draft = await RuleRevisionPublisher.CloneDraftAsync(db, published,
                    ActorName(_session.Current), request.Reason.Trim(), ct);
                await ReplaceCycleAsync(db, draft, parsed.Package, request.Reason.Trim(), ct);
                var audit = new AuditLogEntry
                {
                    UtcAt = db.UtcNow,
                    ActorUserId = reviewed.ActorId,
                    Action = AuditAction.Imported,
                    EntityType = "RulePackage",
                    EntityId = draft.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    CycleCode = reviewed.Cycle,
                    BeforeJson = RulePackageCorrectionPlan.AuditBeforeJson(request),
                    AfterJson = RulePackageCorrectionPlan.AuditAfterJson(request.ContentHash, parsed.Package.Source.MemoRef),
                    Reason = request.Reason.Trim(),
                };
                db.AuditLog.Add(audit);
                plan.BindAudit(audit);
                if (published.Status == RuleSetStatuses.Active)
                {
                    await RuleRevisionPublisher.PublishAsync(db, draft, published, ct);
                }
                else
                {
                    // An already-Closed published source is immutable: only the successor is
                    // activated and its assignments rebound. Nothing else may change.
                    List<CycleProfileAssignment> assignments = await db.CycleProfileAssignments
                        .Where(row => row.SchoolYear == draft.SchoolYear && row.RuleSetId == published.Id)
                        .ToListAsync(ct);
                    foreach (CycleProfileAssignment assignment in assignments)
                    {
                        assignment.RuleSetId = draft.Id;
                    }

                    draft.Status = RuleSetStatuses.Active;
                    await db.SaveChangesAsync(ct);
                }

                await plan.RequireCompletedAsync(true, ct);
                RequireHistoricalSession(reviewed.Year, reviewed.Cycle, reviewed.ActorId, reviewed.Stamp);
                confirmation.RequireValid();
                return draft.Id;
            }
        }, ct);
    }

    public void Cancel(Guid token) => _reviews.TryRemove(token, out _);

    public async Task<IReadOnlyList<RulePackageRevision>> ListRevisionsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        string year = SchoolYearCalendar.ValidateSchoolYear(schoolYear);
        if (AccessPolicy.RequireCycle(_session.Current) != cycleCode)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct);
        return await db.RuleSets.AsNoTracking()
            .Where(row => row.SchoolYear == year
                && (row.Status == RuleSetStatuses.Active || row.Status == RuleSetStatuses.Closed))
            .OrderByDescending(row => row.Revision)
            .Select(row => new RulePackageRevision(row.Id, row.Revision, row.Status == RuleSetStatuses.Active))
            .ToListAsync(ct);
    }

    public async Task<RulePackageExport> ExportAsync(string schoolYear, string cycleCode, int? ruleSetId,
        CancellationToken ct = default)
    {
        string year = SchoolYearCalendar.ValidateSchoolYear(schoolYear);
        ActorContext actor = _session.Current;
        if (AccessPolicy.RequireCycle(actor) != cycleCode)
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct);
        RuleSet set = ruleSetId is null ? await ActiveAsync(db, year, ct)
            : await db.RuleSets.AsNoTracking().SingleAsync(row => row.Id == ruleSetId && row.SchoolYear == year
                && (row.Status == RuleSetStatuses.Active || row.Status == RuleSetStatuses.Closed), ct);
        (RulePackage? package, bool legacy) = await ReadExportAsync(db, set, cycleCode, ct);
        if (package is null)
        {
            return new RulePackageExport(set.Id, set.Revision, null, legacy, Array.Empty<RulePackageDiagnostic>());
        }

        RulePackageValidationContext catalog = await CatalogAsync(db, year, cycleCode, ct);
        RulePackageResult parsed = RulePackageCodec.Parse(RulePackageCodec.Serialize(package), catalog);
        return new RulePackageExport(set.Id, set.Revision, parsed.CanonicalJson, false, parsed.Diagnostics);
    }

    private void RequireWrite(string year, string cycle)
    {
        if (year != SchoolYearCalendar.FromTimeProvider(_clock)
            || _guard.Require(AcademicWriteIntent.ForYear(Capability.RuleEdit, year)) != cycle)
        {
            throw new InvalidOperationException("Package publication requires the current school year and actor cycle.");
        }
    }

    private void RequireReviewedSession(ReviewedPackage reviewed)
    {
        RequireWrite(reviewed.Year, reviewed.Cycle);
        RequireSession(reviewed.Year, reviewed.Cycle, reviewed.ActorId, reviewed.Stamp);
    }

    private void RequireHistoricalPreview(string year, string cycle)
    {
        ActorContext actor = _session.Current;
        if (AccessPolicy.RequireCycle(actor) != cycle
            || !AccessPolicy.IsAllowed(actor, Capability.RuleEdit)
            || !AccessPolicy.IsAllowed(actor, Capability.YearReopen))
        {
            throw new InvalidOperationException("Historical package review requires the rule-edit and year-reopen capabilities.");
        }

        if (string.CompareOrdinal(year, SchoolYearCalendar.FromTimeProvider(_clock)) >= 0)
        {
            throw new InvalidOperationException("Historical package review requires a prior school year.");
        }
    }

    private void RequireHistoricalSession(string year, string cycle, long actorId, CorrectionSessionStamp stamp)
    {
        ActorContext actor = _session.Current;
        if (actor.UserId != actorId || actor.CycleCode != cycle || stamp.SelectedYear != year
            || _session.CorrectionStamp != stamp || !AccessPolicy.IsAllowed(actor, Capability.RuleEdit)
            || !AccessPolicy.IsAllowed(actor, Capability.YearReopen))
        {
            throw new InvalidOperationException("The historical package review no longer matches the session.");
        }

        if (string.CompareOrdinal(year, SchoolYearCalendar.FromTimeProvider(_clock)) >= 0)
        {
            throw new InvalidOperationException("Historical package review requires a prior school year.");
        }
    }

    private static string RolesHash(ActorContext actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        IReadOnlySet<string> roles = actor.Roles ?? new HashSet<string>();
        string joined = string.Join(",", roles.OrderBy(role => role, StringComparer.Ordinal));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(joined)));
    }

    private void RequireSession(string year, string cycle, long actorId, CorrectionSessionStamp stamp)
    {
        ActorContext actor = _session.Current;
        if (actor.UserId != actorId || actor.CycleCode != cycle || stamp.SelectedYear != year
            || _session.CorrectionStamp != stamp || !AccessPolicy.IsAllowed(actor, Capability.RuleEdit))
        {
            throw new InvalidOperationException("The package review no longer matches the session.");
        }
    }

    private static string ActorName(ActorContext actor) =>
        string.IsNullOrWhiteSpace(actor.Username)
            ? actor.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture) : actor.Username;

    private static RulePackagePreview BuildPreview(RulePackage oldPackage, RulePackage package, bool legacy)
    {
        RulePackagePreview preview = RulePackagePreviewBuilder.Build(oldPackage, package);
        if (!legacy)
        {
            return preview;
        }

        RulePackagePreview policy = RulePackagePreviewBuilder.Build(null, package);
        string[] policySections =
        [
            RulePackagePreviewBuilder.SectionApplicability,
            RulePackagePreviewBuilder.SectionSource,
            RulePackagePreviewBuilder.SectionGrading,
            RulePackagePreviewBuilder.SectionMentionBands,
            RulePackagePreviewBuilder.SectionCommentBands,
        ];
        return preview with
        {
            Changes = policy.Changes.Where(change => policySections.Contains(change.Section, StringComparer.Ordinal))
                .Concat(preview.Changes).ToList().AsReadOnly(),
        };
    }

    private static async Task<RuleSet> ActiveAsync(Pencil2DbContext db, string year, CancellationToken ct) =>
        await db.RuleSets.AsNoTracking().SingleAsync(row => row.SchoolYear == year
            && row.Status == RuleSetStatuses.Active, ct);

    /// <summary>
    /// Deterministic latest valid published revision for a school year: the single Active row when
    /// one exists, otherwise the highest-revision Closed published row. Never accepts a draft and
    /// never invents missing history; throws when the year has no published revision. Ordinary
    /// current-year and individual-rule semantics keep their strict Active requirement.
    /// </summary>
    private static async Task<RuleSet> PublishedSourceAsync(Pencil2DbContext db, string year, CancellationToken ct) =>
        await db.RuleSets.AsNoTracking()
            .Where(row => row.SchoolYear == year
                && (row.Status == RuleSetStatuses.Active || row.Status == RuleSetStatuses.Closed))
            .OrderByDescending(row => row.Revision)
            .ThenByDescending(row => row.Id)
            .FirstOrDefaultAsync(ct)
        ?? throw new BusinessRuleException(
            "لا تتوفر نسخة قواعد منشورة للسنة الدراسية المطلوبة.",
            "NO_PUBLISHED_RULE_REVISION");

    private static string CatalogHash(RulePackageValidationContext catalog)
    {
        string text = JsonSerializer.Serialize(new
        {
            Levels = catalog.LevelCodes.OrderBy(code => code, StringComparer.Ordinal),
            Streams = catalog.StreamCodes.OrderBy(code => code, StringComparer.Ordinal),
            Subjects = catalog.SubjectCodes.OrderBy(code => code, StringComparer.Ordinal),
            Pairs = catalog.LevelStreams.OrderBy(pair => pair.LevelCode, StringComparer.Ordinal)
                .ThenBy(pair => pair.StreamCode, StringComparer.Ordinal),
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private sealed record ReviewedPackage(string Year, string Cycle, int RuleSetId, int Revision, string Status,
        long ActorId, CorrectionSessionStamp Stamp, string RolesHash, string CanonicalJson, string ContentHash,
        string CatalogHash, bool IsHistorical);
}
