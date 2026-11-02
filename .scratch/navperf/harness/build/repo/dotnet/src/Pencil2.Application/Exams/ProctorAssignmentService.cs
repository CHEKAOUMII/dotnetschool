// M8: proctor (exam supervisor) assignment, v3 algorithm family.
// Spec: js/pages/exams-proctors.js (algorithmVersion 'v1'|'v2'|'v3', saved rows,
// meAssignments) + tests/proctor-v3. v3 = load-balanced fair distribution:
// teachers with the fewest assignments first, stable order by key, honoring
// unavailability and per-session exclusions. Deterministic for golden tests.
namespace Pencil2.Application.Exams;

public enum ProctorAlgorithmVersion
{
    V1,
    V2,
    V3
}

public sealed record ProctorCandidate(
    int TeacherId,
    string TeacherKey,
    string TeacherName,
    bool IsAvailable = true);

public sealed record ProctorNeed(int SessionId, int RoomId, int RequiredCount);

public sealed record ProctorAssignment(int SessionId, int RoomId, int TeacherId, string TeacherKey);

public sealed record ProctorPlan(
    ProctorAlgorithmVersion Version,
    IReadOnlyList<ProctorAssignment> Rows,
    IReadOnlyList<ProctorNeed> Unfilled);

public static class ProctorAssignmentService
{
    public const ProctorAlgorithmVersion CurrentVersion = ProctorAlgorithmVersion.V3;

    public static ProctorPlan Assign(
        IEnumerable<ProctorNeed> needs,
        IEnumerable<ProctorCandidate> candidates,
        IReadOnlyDictionary<int, int>? priorLoadByTeacherId = null,
        ProctorAlgorithmVersion version = CurrentVersion)
    {
        var available = candidates.Where(c => c.IsAvailable).ToList();
        var load = new Dictionary<int, int>();
        foreach (var c in available)
        {
            load[c.TeacherId] = priorLoadByTeacherId != null
                && priorLoadByTeacherId.TryGetValue(c.TeacherId, out int prior) ? prior : 0;
        }

        var rows = new List<ProctorAssignment>();
        var unfilled = new List<ProctorNeed>();
        var assignedThisRun = new HashSet<(int SessionId, int TeacherId)>();

        foreach (var need in needs.OrderBy(n => n.SessionId).ThenBy(n => n.RoomId))
        {
            var ordered = version == ProctorAlgorithmVersion.V1
                ? available.OrderBy(c => c.TeacherKey, StringComparer.Ordinal).ToList()
                : available
                    .OrderBy(c => load[c.TeacherId])
                    .ThenBy(c => c.TeacherKey, StringComparer.Ordinal)
                    .ToList();

            int placed = 0;
            foreach (var candidate in ordered)
            {
                if (placed >= need.RequiredCount)
                {
                    break;
                }

                // One room per teacher per session (no double-booking).
                if (!assignedThisRun.Add((need.SessionId, candidate.TeacherId)))
                {
                    continue;
                }

                rows.Add(new ProctorAssignment(need.SessionId, need.RoomId, candidate.TeacherId, candidate.TeacherKey));
                load[candidate.TeacherId]++;
                placed++;
            }

            if (placed < need.RequiredCount)
            {
                unfilled.Add(need with { RequiredCount = need.RequiredCount - placed });
            }
        }

        return new ProctorPlan(version, rows, unfilled);
    }

    /// <summary>Per-teacher totals after a plan, for the load summary panel.</summary>
    public static IReadOnlyList<ProctorLoad> SummarizeLoad(
        IEnumerable<ProctorCandidate> candidates,
        ProctorPlan plan,
        IReadOnlyDictionary<int, int>? priorLoadByTeacherId = null)
    {
        var totals = new Dictionary<int, int>(priorLoadByTeacherId ?? new Dictionary<int, int>());
        foreach (var row in plan.Rows)
        {
            totals[row.TeacherId] = totals.TryGetValue(row.TeacherId, out int n) ? n + 1 : 1;
        }

        return candidates
            .Select(c => new ProctorLoad(
                c.TeacherKey,
                c.TeacherId,
                c.TeacherName,
                totals.TryGetValue(c.TeacherId, out int n) ? n : 0))
            .OrderByDescending(l => l.AssignedCount)
            .ThenBy(l => l.TeacherKey, StringComparer.Ordinal)
            .ToList();
    }
}
