using Pencil2.Domain.Common;

namespace Pencil2.Domain.Councils;

public static class ClassCouncilDecisionStatus
{
    public const string Draft = "draft";
    public const string Approved = "approved";
    public const string Superseded = "superseded";

    public static bool IsValid(string? status) =>
        status is Draft or Approved or Superseded;
}

public static class ClassCouncilTermCodes
{
    public const string Term1 = "1";
    public const string Term2 = "2";

    public static bool IsValid(string? termCode) =>
        termCode is Term1 or Term2;
}

/// <summary>
/// Persisted class council decision record with immutable approved snapshot support
/// and tracked revisions. Mirrors CalculationIssuanceRecord provenance & immutability.
/// </summary>
public sealed class ClassCouncilDecision : AuditableEntity, IAudited, ICycleScoped
{
    public string SchoolYear { get; set; } = string.Empty;
    public string? CycleCode { get; set; }
    public string TermCode { get; set; } = ClassCouncilTermCodes.Term1;

    public int? StudentId { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string StudentName { get; set; } = string.Empty;
    public string SectionCode { get; set; } = string.Empty;
    public string? LevelCode { get; set; }

    public int Revision { get; set; } = 1;
    public int? SupersedesDecisionId { get; set; }
    public bool IsCurrent { get; set; } = true;
    public string Status { get; set; } = ClassCouncilDecisionStatus.Draft;

    public int? RuleSetId { get; set; }
    public int? RuleRevision { get; set; }
    public string? Algorithm { get; set; }

    public DateOnly? ReferenceDate { get; set; }
    public string? ReferenceDateSource { get; set; }
    public string? ReferenceDateLabel { get; set; }

    public double? Term1Average { get; set; }
    public double? Term2Average { get; set; }
    public double? GeneralAverage { get; set; }

    public int? ClassRank { get; set; }
    public int ClassCohortSize { get; set; }
    public bool IsClassTie { get; set; }

    public int? LevelRank { get; set; }
    public int LevelCohortSize { get; set; }
    public bool IsLevelTie { get; set; }

    public string? Mention { get; set; }
    public string? Comment { get; set; }
    public string? PassingText { get; set; }
    public bool IsProvisional { get; set; }
    public string? MissingDataSummary { get; set; }

    public string? SuggestedDecisionCode { get; set; }
    public string? SuggestedDecisionLabel { get; set; }
    public string? DecisionCode { get; set; }
    public string DecisionLabel { get; set; } = string.Empty;
    public bool IsOverride { get; set; }
    public string? OverrideReason { get; set; }
    public string? CouncilNote { get; set; }

    public string InputSnapshotHash { get; set; } = string.Empty;
    public string SnapshotJson { get; set; } = "{}";
    public string SnapshotHash { get; set; } = string.Empty;

    public string? ReviewedByUserId { get; set; }
    public string? ReviewedByName { get; set; }
    public DateTime? ReviewedAt { get; set; }

    public string? ApprovedByUserId { get; set; }
    public string? ApprovedByName { get; set; }
    public DateTime? ApprovedAt { get; set; }

    public string? RevisionReason { get; set; }
}
