namespace Pencil2.Migrator;

/// <summary>Why a schema upgrade must stop before it writes.</summary>
internal enum SchemaHistoryRefusal
{
    None = 0,
    UnknownNewerHistory,
    UnrecognizedHistory,
    HistoryNotPrefix,
    UnrecognizedPopulatedSchema,
}

/// <summary>Comparison of known migrations, applied history, and tables those migrations create.</summary>
internal readonly record struct SchemaHistoryDecision(SchemaHistoryRefusal Refusal, string? Detail)
{
    public bool IsAllowed => Refusal == SchemaHistoryRefusal.None;
}

/// <summary>
/// Decides whether EF migration history is safe to upgrade.
/// An empty history plus any migration-owned table is refused; the table count is not a version.
/// </summary>
internal static class SchemaHistoryGate
{
    public static SchemaHistoryDecision Evaluate(
        IReadOnlyList<string> knownMigrationIds,
        IReadOnlyList<string> appliedMigrationIds,
        IReadOnlyCollection<string> presentMigrationTables)
    {
        ArgumentNullException.ThrowIfNull(knownMigrationIds);
        ArgumentNullException.ThrowIfNull(appliedMigrationIds);
        ArgumentNullException.ThrowIfNull(presentMigrationTables);

        if (knownMigrationIds.Count == 0)
        {
            return new SchemaHistoryDecision(
                SchemaHistoryRefusal.UnrecognizedHistory,
                "This build has no PostgreSQL EF migrations to apply.");
        }

        string head = knownMigrationIds[^1];
        HashSet<string> known = new(knownMigrationIds, StringComparer.Ordinal);

        for (int i = 0; i < appliedMigrationIds.Count; i++)
        {
            string appliedId = appliedMigrationIds[i];
            if (!known.Contains(appliedId))
            {
                bool newer = string.CompareOrdinal(appliedId, head) > 0;
                return new SchemaHistoryDecision(
                    newer ? SchemaHistoryRefusal.UnknownNewerHistory : SchemaHistoryRefusal.UnrecognizedHistory,
                    newer
                        ? $"Migration history contains '{appliedId}', which is not in this build and is newer than '{head}'."
                        : $"Migration history contains '{appliedId}', which is not in this build.");
            }

            if (!string.Equals(knownMigrationIds[i], appliedId, StringComparison.Ordinal))
            {
                return new SchemaHistoryDecision(
                    SchemaHistoryRefusal.HistoryNotPrefix,
                    $"Migration history has '{appliedId}' where this build expects '{knownMigrationIds[i]}'.");
            }
        }

        if (appliedMigrationIds.Count == 0 && presentMigrationTables.Count > 0)
        {
            string sample = presentMigrationTables.Order(StringComparer.Ordinal).First();
            return new SchemaHistoryDecision(
                SchemaHistoryRefusal.UnrecognizedPopulatedSchema,
                $"Table '{sample}' exists but EF migration history is empty. apply-schema will not guess a version from the tables that are present.");
        }

        return new SchemaHistoryDecision(SchemaHistoryRefusal.None, null);
    }
}
