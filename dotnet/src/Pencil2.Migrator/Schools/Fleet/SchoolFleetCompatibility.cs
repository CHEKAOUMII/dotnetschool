namespace Pencil2.Migrator.Schools.Fleet;

/// <summary>Decision of the compatibility gate for one inspected school state.</summary>
public sealed record SchoolFleetCompatibilityDecision(
    bool IsBlocked,
    bool IsCurrent,
    bool IsServingCompatible,
    string? BlockFailureCode,
    string? Detail);

/// <summary>
/// Version gate for a fleet run (spec §3.3 steps 3 and 6). <see cref="KnownMigrationIds"/> is the ordered
/// migration list of this build; its last entry is the expected head. <see cref="MinimumServingMigrationId"/>
/// is the oldest schema this build is tested to read and write, which is what lets an Expand–Contract
/// intermediate release serve schools that are still on the previous schema while the fleet catches up (O09).
/// </summary>
public sealed record SchoolFleetCompatibilityPolicy(
    IReadOnlyList<string> KnownMigrationIds,
    string MinimumServingMigrationId)
{
    /// <summary>Expected head: the last known migration, or empty for an unvalidated empty policy.</summary>
    public string ExpectedHeadMigrationId =>
        KnownMigrationIds.Count == 0 ? string.Empty : KnownMigrationIds[^1];

    /// <summary>Index of <see cref="MinimumServingMigrationId"/> in the known list, or -1 when unknown.</summary>
    public int MinimumServingIndex => IndexOf(MinimumServingMigrationId);

    /// <summary>Returns the ordinal index of a migration id, or -1 when this build does not know it.</summary>
    public int IndexOf(string migrationId)
    {
        ArgumentNullException.ThrowIfNull(migrationId);
        for (int i = 0; i < KnownMigrationIds.Count; i++)
        {
            if (string.Equals(KnownMigrationIds[i], migrationId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Evaluates an inspected state. Blocks on drift, unknown or non-prefix history, and a populated
    /// schema without history (the version is never guessed from table presence). A state below the
    /// serving range is not blocked here; the runner decides whether to migrate or block it (§3.3 step 6).
    /// </summary>
    public SchoolFleetCompatibilityDecision Evaluate(SchoolFleetSchoolState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(state.AppliedMigrationIds);

        if (!string.IsNullOrWhiteSpace(state.HistoryRefusalCode))
        {
            string historyDetail = state.DriftProblems is { Count: > 0 }
                ? string.Join("; ", state.DriftProblems)
                : "Migration history is not recognized by this build.";
            return Blocked(state.HistoryRefusalCode, historyDetail);
        }

        if (state.DriftProblems is { Count: > 0 })
        {
            return Blocked(
                SchoolFleetFailureCodes.Drift,
                string.Join("; ", state.DriftProblems));
        }

        for (int i = 0; i < state.AppliedMigrationIds.Count; i++)
        {
            string appliedId = state.AppliedMigrationIds[i];
            if (IndexOf(appliedId) < 0)
            {
                return Blocked(
                    SchoolFleetFailureCodes.UnknownHistory,
                    $"Migration history contains '{appliedId}', which is not in this build.");
            }

            if (i >= KnownMigrationIds.Count)
            {
                return Blocked(
                    SchoolFleetFailureCodes.HistoryNotPrefix,
                    $"Migration history has '{appliedId}' after the expected head '{ExpectedHeadMigrationId}'.");
            }

            if (!string.Equals(KnownMigrationIds[i], appliedId, StringComparison.Ordinal))
            {
                return Blocked(
                    SchoolFleetFailureCodes.HistoryNotPrefix,
                    $"Migration history has '{appliedId}' where this build expects '{KnownMigrationIds[i]}'.");
            }
        }

        if (state.AppliedMigrationIds.Count == 0 && state.PresentMigrationTableCount > 0)
        {
            return Blocked(
                SchoolFleetFailureCodes.Drift,
                "Migration tables exist but migration history is empty. The version will not be guessed from the tables that are present.");
        }

        bool isCurrent = state.AppliedMigrationIds.Count == KnownMigrationIds.Count;
        int actualIndex = state.AppliedMigrationIds.Count - 1;
        bool isServingCompatible = actualIndex >= 0 && MinimumServingIndex >= 0 && actualIndex >= MinimumServingIndex && actualIndex < KnownMigrationIds.Count;
        return new SchoolFleetCompatibilityDecision(
            IsBlocked: false,
            IsCurrent: isCurrent,
            IsServingCompatible: isServingCompatible,
            BlockFailureCode: null,
            Detail: null);
    }

    /// <summary>Validates the known list and the serving minimum. Throws <see cref="ArgumentException"/> when inconsistent.</summary>
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(KnownMigrationIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(MinimumServingMigrationId);

        if (KnownMigrationIds.Count == 0)
        {
            throw new ArgumentException("This build has no known PostgreSQL migrations.", nameof(KnownMigrationIds));
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string migrationId in KnownMigrationIds)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(migrationId);
            if (!seen.Add(migrationId))
            {
                throw new ArgumentException($"Migration '{migrationId}' appears twice in the known list.", nameof(KnownMigrationIds));
            }
        }

        if (IndexOf(MinimumServingMigrationId) < 0)
        {
            throw new ArgumentException(
                $"Minimum serving migration '{MinimumServingMigrationId}' is not in the known migration list.",
                nameof(MinimumServingMigrationId));
        }
    }

    private static SchoolFleetCompatibilityDecision Blocked(string failureCode, string detail) =>
        new(
            IsBlocked: true,
            IsCurrent: false,
            IsServingCompatible: false,
            BlockFailureCode: failureCode,
            Detail: detail);
}
