using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Pencil2.Infrastructure.Backup;

/// <summary>
/// D-SF1: pure selection of backup sets for rotation deletion.
/// Orders by (Sequence desc, FileName desc). Sets without a sequence sort below numbered sets.
/// A set survives if it is justCreatedPath, or in any of:
/// 1. Newest KeepCount sets (default 10)
/// 2. Newest set of each of the KeepDailyDays most recent local calendar days that have a set (default 14)
/// 3. Newest KeepPreMigration sets taken with BackupReason.PreMigration (default 3)
/// </summary>
public static class BackupRetention
{
    public static IReadOnlyList<BackupSetInfo> SelectForDeletion(
        IReadOnlyList<BackupSetInfo> sets,
        BackupOptions options,
        TimeZoneInfo zone,
        string justCreatedPath,
        string? requiredPreMigrationPath = null)
    {
        ArgumentNullException.ThrowIfNull(sets);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(zone);

        if (sets.Count == 0)
        {
            return [];
        }

        // Order by (Sequence desc, FileName desc)
        var ordered = sets
            .OrderByDescending(s => s.Sequence)
            .ThenByDescending(s => Path.GetFileName(s.DbPath), StringComparer.Ordinal)
            .ToList();

        var surviving = new HashSet<BackupSetInfo>();

        // 1. The set just created is NEVER deleted by its own rotation
        if (!string.IsNullOrEmpty(justCreatedPath))
        {
            string justCreatedName = Path.GetFileName(justCreatedPath);
            foreach (var set in ordered)
            {
                if (string.Equals(set.DbPath, justCreatedPath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetFileName(set.DbPath), justCreatedName, StringComparison.OrdinalIgnoreCase))
                {
                    surviving.Add(set);
                }
            }
        }

        if (!string.IsNullOrEmpty(requiredPreMigrationPath))
        {
            string requiredName = Path.GetFileName(requiredPreMigrationPath);
            foreach (var set in ordered)
            {
                if (string.Equals(set.DbPath, requiredPreMigrationPath, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileName(set.DbPath), requiredName, StringComparison.OrdinalIgnoreCase))
                {
                    surviving.Add(set);
                }
            }
        }

        // 2. Tier 1: newest KeepCount sets
        if (options.KeepCount > 0)
        {
            foreach (var set in ordered.Take(options.KeepCount))
            {
                surviving.Add(set);
            }
        }

        // 3. Tier 2: newest set of each of the KeepDailyDays most recent local calendar days that have a set
        if (options.KeepDailyDays > 0)
        {
            var dailyGroups = ordered
                .Where(s => s.Sequence > 0)
                .GroupBy(s => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
                    DateTime.SpecifyKind(s.CreatedUtc, DateTimeKind.Utc), zone)))
                .OrderByDescending(g => g.Key)
                .Take(options.KeepDailyDays);

            foreach (var group in dailyGroups)
            {
                surviving.Add(group.First());
            }
        }

        // 4. Tier 3: newest KeepPreMigration sets taken with BackupReason.PreMigration
        if (options.KeepPreMigration > 0)
        {
            var preMigrationSets = ordered
                .Where(s => s.Sequence > 0 && s.Reason == BackupReason.PreMigration)
                .Take(options.KeepPreMigration);

            foreach (var set in preMigrationSets)
            {
                surviving.Add(set);
            }
        }

        return ordered.Where(s => !surviving.Contains(s)).ToList();
    }
}
