// Shared staff/students reconstruction (§5.5 / rebuild plan §6.4): pure merge of
// consecutive compensation slots into display groups. Ports js/pages/compensation-tracking.js
// `mergeConsecutiveSessions` + `buildMergedRecord` and the CONSECUTIVE_SLOT_MAP from
// js/utils.js (h1→h2, h2→h3, h3→h4, h5→h6, h6→h7, h7→h8 — no h4→h5: the morning and
// afternoon blocks are not consecutive). Reuses TimetableSlots.ConsecutiveSlotMap,
// which carries exactly that chain. Sorting of the merged list ports the legacy
// `applyFilters` order: pending first, then absence_date descending.
using System.Globalization;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Staff;

public static class CompensationMerge
{
    /// <summary>
    /// Groups rows by (absence_date, teacher_name, section, subject) — the legacy
    /// merge key <c>absence_date|teacher_name|section|subject</c> — sorts each
    /// group by slot number and splits runs where the next slot is the mapped
    /// successor of the previous one (<c>CONSECUTIVE_SLOT_MAP[prev] === curr</c>).
    /// Each run becomes one <see cref="CompensationRowGroup"/> holding the
    /// underlying sessions (the legacy merged record kept <c>ids</c> + combined
    /// time; the view derives both from the sessions). Output order: pending
    /// (not fully compensated) first, then absence_date descending; ties keep
    /// first-encounter order (legacy sort is stable).
    /// </summary>
    public static IReadOnlyList<CompensationRowGroup> MergeConsecutive(
        IEnumerable<CompensationSession> records)
    {
        ArgumentNullException.ThrowIfNull(records);

        // Legacy groups with a plain object; insertion order of first encounter.
        List<List<CompensationSession>> groups = new();
        Dictionary<string, List<CompensationSession>> index =
            new(StringComparer.Ordinal);
        foreach (CompensationSession record in records)
        {
            string key = string.Concat(
                record.AbsenceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                "|",
                record.TeacherName ?? string.Empty,
                "|",
                record.Section ?? string.Empty,
                "|",
                record.Subject ?? string.Empty);
            if (!index.TryGetValue(key, out List<CompensationSession>? group))
            {
                group = new List<CompensationSession>();
                index[key] = group;
                groups.Add(group);
            }

            group.Add(record);
        }

        List<CompensationRowGroup> merged = new();
        foreach (List<CompensationSession> group in groups)
        {
            // Legacy: sort by parseInt(slot.replace('h','')) || 0, then chain runs.
            List<CompensationSession> sorted = group.OrderBy(SlotNumber).ToList();
            List<CompensationSession> run = [sorted[0]];
            for (int i = 1; i < sorted.Count; i++)
            {
                if (IsConsecutive(SlotKey(run[^1]), SlotKey(sorted[i])))
                {
                    run.Add(sorted[i]);
                }
                else
                {
                    merged.Add(new CompensationRowGroup(run));
                    run = [sorted[i]];
                }
            }

            merged.Add(new CompensationRowGroup(run));
        }

        // Legacy applyFilters: pending first (compensated asc), then date desc.
        // A group counts as compensated only when every underlying row is done
        // (buildMergedRecord: `compensated: run.every(r => r.compensated)`).
        return merged
            .OrderBy(g => IsDone(g) ? 1 : 0)
            .ThenByDescending(g => g.Sessions[0].AbsenceDate)
            .ToList();
    }

    /// <summary>True when every session of the group is compensated (legacy merged status).</summary>
    public static bool IsDone(CompensationRowGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        foreach (CompensationSession session in group.Sessions)
        {
            if (!session.Compensated)
            {
                return false;
            }
        }

        return group.Sessions.Count > 0;
    }

    private static string SlotKey(CompensationSession session) =>
        (session.PeriodSlot ?? string.Empty).ToLowerInvariant();

    private static bool IsConsecutive(string previous, string next) =>
        TimetableSlots.ConsecutiveSlotMap.TryGetValue(previous, out string? expected)
        && string.Equals(expected, next, StringComparison.Ordinal);

    /// <summary>Ports <c>parseInt((slot || '').toLowerCase().replace('h', '')) || 0</c>:
    /// leading digits of the slot key; 0 when absent or unparsable.</summary>
    private static int SlotNumber(CompensationSession session)
    {
        string slot = SlotKey(session).Replace("h", string.Empty);
        int end = 0;
        while (end < slot.Length && char.IsAsciiDigit(slot[end]))
        {
            end++;
        }

        return end > 0 && int.TryParse(slot[..end], out int number) ? number : 0;
    }
}
