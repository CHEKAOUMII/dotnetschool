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
        RequireWrite(year, cycleCode);
        CorrectionSessionStamp stamp = _session.CorrectionStamp;
        ActorContext actor = _session.Current;
        RequireSession(year, cycleCode, actor.UserId, stamp);
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct);
        RuleSet active = await ActiveAsync(db, year, ct);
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

        (RulePackage oldPackage, bool legacy) = await ReadPackageAsync(db, active, cycleCode, package, ct);
        RulePackagePreview preview = BuildPreview(oldPackage, package, legacy);
        RequireSession(year, cycleCode, actor.UserId, stamp);
        if (_reviews.Count >= 128)
        {
            throw new InvalidOperationException("Too many pending rule package reviews; cancel an existing review.");
        }

        Guid token = Guid.NewGuid();
        var reviewed = new ReviewedPackage(year, cycleCode, active.Id, active.Revision, actor.UserId, stamp,
            parsed.CanonicalJson!, parsed.ContentHash!, CatalogHash(catalog));
        if (!_reviews.TryAdd(token, reviewed))
        {
            throw new InvalidOperationException("Unable to create a unique package review.");
        }

        return new RulePackageReview(token, preview, Array.Empty<RulePackageDiagnostic>(), legacy, parsed.CanonicalJson);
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

    private sealed record ReviewedPackage(string Year, string Cycle, int RuleSetId, int Revision,
        long ActorId, CorrectionSessionStamp Stamp, string CanonicalJson, string ContentHash, string CatalogHash);
}
