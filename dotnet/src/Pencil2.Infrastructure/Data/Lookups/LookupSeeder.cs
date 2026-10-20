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

        // M34: load each catalog once (4 queries) instead of one query per seed
        // row (80 round-trips on every start).
        Dictionary<string, Cycle> cycles = (await db.Cycles.IgnoreQueryFilters().ToListAsync(ct)
                .ConfigureAwait(false))
            .GroupBy(e => e.Code, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        Dictionary<(string LevelCode, string CycleCode), EducationLevel> levels =
            (await db.EducationLevels.IgnoreQueryFilters().ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(e => (e.LevelCode, e.CycleCode))
            .ToDictionary(g => g.Key, g => g.First());
        Dictionary<string, EducationSubject> subjects =
            (await db.EducationSubjects.IgnoreQueryFilters().ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(e => e.SubjectCode, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        Dictionary<(string CycleCode, string StreamCode), StreamMaster> streams =
            (await db.StreamMasters.IgnoreQueryFilters().ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(e => (e.CycleCode, e.StreamCode))
            .ToDictionary(g => g.Key, g => g.First());

        foreach (LookupSeedData.CycleSeed seed in LookupSeedData.Cycles)
        {
            cycles.TryGetValue(seed.Code, out Cycle? row);
            if (row is null)
            {
                row = new Cycle
                {
                    Code = seed.Code,
                    LabelAr = seed.LabelAr,
                    SortOrder = seed.SortOrder,
                    IsActive = true,
                    Source = RuleSource.Official,
                    SeedVersion = LookupSeedData.SeedVersion,
                };
                db.Cycles.Add(row);
                cycles[seed.Code] = row;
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
            levels.TryGetValue((seed.LevelCode, seed.CycleCode), out EducationLevel? row);
            if (row is null)
            {
                row = new EducationLevel
                {
                    LevelCode = seed.LevelCode,
                    CycleCode = seed.CycleCode,
                    LabelAr = seed.LabelAr,
                    SortOrder = seed.SortOrder,
                    IsActive = true,
                    IsWildcard = seed.IsWildcard,
                    Source = RuleSource.Official,
                    SeedVersion = LookupSeedData.SeedVersion,
                };
                db.EducationLevels.Add(row);
                levels[(seed.LevelCode, seed.CycleCode)] = row;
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
            subjects.TryGetValue(seed.SubjectCode, out EducationSubject? row);
            if (row is null)
            {
                row = new EducationSubject
                {
                    SubjectCode = seed.SubjectCode,
                    LabelAr = seed.LabelAr,
                    SortOrder = seed.SortOrder,
                    IsActive = true,
                    Source = RuleSource.Official,
                    SeedVersion = LookupSeedData.SeedVersion,
                };
                db.EducationSubjects.Add(row);
                subjects[seed.SubjectCode] = row;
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
            streams.TryGetValue((seed.CycleCode, seed.StreamCode), out StreamMaster? row);
            if (row is null)
            {
                row = new StreamMaster
                {
                    CycleCode = seed.CycleCode,
                    StreamCode = seed.StreamCode,
                    LabelAr = seed.LabelAr,
                    IsActive = true,
                    IsWildcard = seed.IsWildcard,
                    Source = RuleSource.Official,
                    SeedVersion = LookupSeedData.SeedVersion,
                };
                db.StreamMasters.Add(row);
                streams[(seed.CycleCode, seed.StreamCode)] = row;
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
            row.LabelFr = labelFr ?? row.LabelFr;
            row.SortOrder = sortOrder;
        });

    private static bool ApplySeed(EducationLevel row, string labelAr, string? labelFr, int sortOrder) =>
        ApplySeedCore(row.DeletedAt, row.Source, row.IsActive, row.SeedVersion, () =>
        {
            row.Source = RuleSource.Official;
            row.SeedVersion = LookupSeedData.SeedVersion;
            row.LabelAr = labelAr;
            row.LabelFr = labelFr ?? row.LabelFr;
            row.SortOrder = sortOrder;
        });

    private static bool ApplySeed(EducationSubject row, string labelAr, string? labelFr, int sortOrder) =>
        ApplySeedCore(row.DeletedAt, row.Source, row.IsActive, row.SeedVersion, () =>
        {
            row.Source = RuleSource.Official;
            row.SeedVersion = LookupSeedData.SeedVersion;
            row.LabelAr = labelAr;
            row.LabelFr = labelFr ?? row.LabelFr;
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
