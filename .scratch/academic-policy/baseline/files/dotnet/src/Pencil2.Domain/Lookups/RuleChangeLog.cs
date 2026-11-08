// Task 3: append-only change log for reference-data writes (rule_change_log).
// Plain POCO: append-only/hard-delete, so it must not inherit AuditableEntity and
// carries no relationships — the log survives the deletion of its rule set.

namespace Pencil2.Domain.Lookups;

/// <summary>Append-only record of one write to a reference-data table.</summary>
public sealed class RuleChangeLog
{
    public int Id { get; set; }

    public DateTime ChangedAt { get; set; }

    public string ChangedBy { get; set; } = string.Empty;

    /// <summary>
    /// One of 'subject_coefficients', 'exam_count_rules', 'subject_weight_rules',
    /// 'education_levels', 'stream_master', 'education_subjects'.
    /// </summary>
    public string TableName { get; set; } = string.Empty;

    /// <summary>Rule set the write belongs to; null for label edits on catalog tables.</summary>
    public int? RuleSetId { get; set; }

    /// <summary>JSON object of the natural key of the affected row.</summary>
    public string EntityKey { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;

    /// <summary>JSON snapshot before the write; null for inserts.</summary>
    public string? OldValue { get; set; }

    /// <summary>JSON snapshot after the write; null for deletes.</summary>
    public string? NewValue { get; set; }

    public string? Reason { get; set; }

    public string? MemoRef { get; set; }
}

/// <summary>Every action the change log accepts (also backs the DB CHECK constraint).</summary>
public static class RuleChangeActions
{
    public const string UpsertCustom = "upsert_custom";
    public const string ResetOfficial = "reset_official";
    public const string SeedUpdate = "seed_update";
    public const string LabelUpdate = "label_update";
    public const string LabelReset = "label_reset";

    public static readonly IReadOnlyList<string> All =
    [
        UpsertCustom,
        ResetOfficial,
        SeedUpdate,
        LabelUpdate,
        LabelReset,
    ];
}
