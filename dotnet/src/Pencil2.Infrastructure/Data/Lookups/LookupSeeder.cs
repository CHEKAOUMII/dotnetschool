// Step 2a: startup seed upsert for the lookup catalogs (§4 seeding policy).
// INSERT missing rows; UPDATE only when the incoming seed_version exceeds the
// stored one; official rows are deactivate-only (is_active never touched);
// soft-deleted rows are skipped (never auto-resurrected); custom rows are never
// touched. No fixed-ID HasData seeds. Wiring (call once at startup after migrate):
//   await using var db = await factory.CreateDbContextAsync();
//   await LookupSeeder.SeedAsync(db);

using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;

namespace Pencil2.Infrastructure.Data.Lookups;

public sealed record LookupSeedResult(int Inserted, int Updated, int Skipped);

public static class LookupSeeder
{
    public static async Task<LookupSeedResult> SeedAsync(Pencil2DbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        int inserted = 0, updated = 0, skipped = 0;

        foreach (LookupSeedData.CycleSeed seed in LookupSeedData.Cycles)
        {
            Cycle? row = await db.Cycles
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(e => e.Code == seed.Code, ct)
                .ConfigureAwait(false);
            if (row is null)
            {
                db.Cycles.Add(new Cycle
                {
                    Code = seed.Code,
                    LabelAr = seed.LabelAr,
                    SortOrder = seed.SortOrder,
                    IsActive = true,
                    Source = RuleSource.Official,
                    SeedVersion = LookupSeedData.SeedVersion,
                });
                inserted++;
            }
            else if (ApplySeed(row, seed.LabelAr, labelFr: null, seed.SortOrder))
            {
                updated++;
            }
            else
            {
                skipped++;
            }
        }

        foreach (LookupSeedData.LevelSeed seed in LookupSeedData.Levels)
        {
            EducationLevel? row = await db.EducationLevels
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(
                    e => e.LevelCode == seed.LevelCode && e.CycleCode == seed.CycleCode, ct)
                .ConfigureAwait(false);
            if (row is null)
            {
                db.EducationLevels.Add(new EducationLevel
                {
                    LevelCode = seed.LevelCode,
                    CycleCode = seed.CycleCode,
                    LabelAr = seed.LabelAr,
                    SortOrder = seed.SortOrder,
                    IsActive = true,
                    IsWildcard = seed.IsWildcard,
                    Source = RuleSource.Official,
                    SeedVersion = LookupSeedData.SeedVersion,
                });
                inserted++;
            }
            else if (ApplySeed(row, seed.LabelAr, labelFr: null, seed.SortOrder))
            {
                updated++;
            }
            else
            {
                skipped++;
            }
        }

        foreach (LookupSeedData.SubjectSeed seed in LookupSeedData.Subjects)
        {
            EducationSubject? row = await db.EducationSubjects
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(e => e.SubjectCode == seed.SubjectCode, ct)
                .ConfigureAwait(false);
            if (row is null)
            {
                db.EducationSubjects.Add(new EducationSubject
                {
                    SubjectCode = seed.SubjectCode,
                    LabelAr = seed.LabelAr,
                    SortOrder = seed.SortOrder,
                    IsActive = true,
                    Source = RuleSource.Official,
                    SeedVersion = LookupSeedData.SeedVersion,
                });
                inserted++;
            }
            else if (ApplySeed(row, seed.LabelAr, labelFr: null, seed.SortOrder))
            {
                updated++;
            }
            else
            {
                skipped++;
            }
        }

        foreach (LookupSeedData.StreamSeed seed in LookupSeedData.Streams)
        {
            StreamMaster? row = await db.StreamMasters
                .IgnoreQueryFilters()
                .SingleOrDefaultAsync(
                    e => e.CycleCode == seed.CycleCode && e.StreamCode == seed.StreamCode, ct)
                .ConfigureAwait(false);
            if (row is null)
            {
                db.StreamMasters.Add(new StreamMaster
                {
                    CycleCode = seed.CycleCode,
                    StreamCode = seed.StreamCode,
                    LabelAr = seed.LabelAr,
                    IsActive = true,
                    IsWildcard = seed.IsWildcard,
                    Source = RuleSource.Official,
                    SeedVersion = LookupSeedData.SeedVersion,
                });
                inserted++;
            }
            else if (ApplySeed(row, seed.LabelAr, labelFr: null, unusedSortOrder: 0))
            {
                updated++;
            }
            else
            {
                skipped++;
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new LookupSeedResult(inserted, updated, skipped);
    }

    /// <summary>
    /// Applies seed-managed columns to an existing row. Returns true when the row
    /// changed. Custom, soft-deleted, and inactive-official rows are never touched;
    /// legacy-imported rows (null source) are adopted as official without changing
    /// their active flag. Active official rows update only on a version increase.
    /// </summary>
    private static bool ApplySeedCore(
        DateTime? deletedAt,
        RuleSource? source,
        bool isActive,
        int? seedVersion,
        Action apply)
    {
        if (deletedAt.HasValue || source == RuleSource.Custom)
        {
            return false;
        }

        if (source is null)
        {
            apply();
            return true;
        }

        if (!isActive || (seedVersion ?? 0) >= LookupSeedData.SeedVersion)
        {
            return false;
        }

        apply();
        return true;
    }

    private static bool ApplySeed(Cycle row, string labelAr, string? labelFr, int sortOrder) =>
        ApplySeedCore(row.DeletedAt, row.Source, row.IsActive, row.SeedVersion, () =>
        {
            row.Source = RuleSource.Official;
            row.SeedVersion = LookupSeedData.SeedVersion;
            row.LabelAr = labelAr;
            row.LabelFr = labelFr;
            row.SortOrder = sortOrder;
        });

    private static bool ApplySeed(EducationLevel row, string labelAr, string? labelFr, int sortOrder) =>
        ApplySeedCore(row.DeletedAt, row.Source, row.IsActive, row.SeedVersion, () =>
        {
            row.Source = RuleSource.Official;
            row.SeedVersion = LookupSeedData.SeedVersion;
            row.LabelAr = labelAr;
            row.LabelFr = labelFr;
            row.SortOrder = sortOrder;
        });

    private static bool ApplySeed(EducationSubject row, string labelAr, string? labelFr, int sortOrder) =>
        ApplySeedCore(row.DeletedAt, row.Source, row.IsActive, row.SeedVersion, () =>
        {
            row.Source = RuleSource.Official;
            row.SeedVersion = LookupSeedData.SeedVersion;
            row.LabelAr = labelAr;
            row.LabelFr = labelFr;
            row.SortOrder = sortOrder;
        });

    private static bool ApplySeed(StreamMaster row, string labelAr, string? labelFr, int unusedSortOrder) =>
        ApplySeedCore(row.DeletedAt, row.Source, row.IsActive, row.SeedVersion, () =>
        {
            row.Source = RuleSource.Official;
            row.SeedVersion = LookupSeedData.SeedVersion;
            row.LabelAr = labelAr;
        });
}
