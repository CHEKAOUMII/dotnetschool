using System.Text.Json;
using Pencil2.Domain.Common;

namespace Pencil2.Domain.Profile;

/// <summary>Lifecycle status of a student's annual orientation record.</summary>
public enum OrientationDecisionStatus
{
    NoRequest = 0,
    UnderReview = 1,
    Approved = 2,
}

public static class OrientationDecisionStatusCodes
{
    public const string NoRequest = "no_request";
    public const string UnderReview = "under_review";
    public const string Approved = "approved";

    public static string ToCode(OrientationDecisionStatus status) => status switch
    {
        OrientationDecisionStatus.NoRequest => NoRequest,
        OrientationDecisionStatus.UnderReview => UnderReview,
        OrientationDecisionStatus.Approved => Approved,
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    public static OrientationDecisionStatus Parse(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return OrientationDecisionStatus.NoRequest;
        }

        return code.Trim().ToLowerInvariant() switch
        {
            NoRequest or "none" or "empty" => OrientationDecisionStatus.NoRequest,
            UnderReview or "pending" or "draft" or "review" => OrientationDecisionStatus.UnderReview,
            Approved or "validated" or "confirmed" or "final" => OrientationDecisionStatus.Approved,
            _ => throw new BusinessRuleException($"حالة قرار التوجيه غير صالحة: {code}", "INVALID_ORIENTATION_STATUS"),
        };
    }

    public static string ToArabicLabel(OrientationDecisionStatus status) => status switch
    {
        OrientationDecisionStatus.NoRequest => "بدون طلب",
        OrientationDecisionStatus.UnderReview => "طلب قيد المراجعة",
        OrientationDecisionStatus.Approved => "قرار معتمد",
        _ => "غير محدد",
    };
}

/// <summary>One ranked orientation choice (stream/track + optional target institution).</summary>
public sealed record OrientationChoiceEntry(
    int Rank,
    string? StreamCode,
    string? TargetInstitution);

/// <summary>
/// Persistent student orientation requests and final approved decision for one school year and cycle.
/// Composite owner FK: (student_id, school_year) referencing students(id, school_year).
/// </summary>
public sealed class StudentOrientation : AuditableEntity, IAudited, ICycleScoped
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public int StudentId { get; set; }

    public string StudentCode { get; set; } = string.Empty;

    public string? FullName { get; set; }

    public string? Gender { get; set; }

    public string? Section { get; set; }

    public string? Level { get; set; }

    public string OriginStream { get; set; } = string.Empty;

    public string? Choice1 { get; set; }

    public string? Choice1Institution { get; set; }

    public string? Choice2 { get; set; }

    public string? Choice2Institution { get; set; }

    public string? Choice3 { get; set; }

    public string? Choice3Institution { get; set; }

    public string? ExtraChoicesJson { get; set; }

    public string? AssignedStream { get; set; }

    public string? ReceivingInstitution { get; set; }

    public OrientationDecisionStatus DecisionStatus { get; set; } = OrientationDecisionStatus.NoRequest;

    public string? DeviationReason { get; set; }

    public double? Average { get; set; }

    public int? RankNum { get; set; }

    public string? Notes { get; set; }

    public string SchoolYear { get; set; } = string.Empty;

    public string? CycleCode { get; set; } = string.Empty;

    public long? ApprovedByUserId { get; set; }

    public string? ApprovedByName { get; set; }

    public DateTime? ApprovedAtUtc { get; set; }

    public IReadOnlyList<OrientationChoiceEntry> GetRankedChoices()
    {
        List<OrientationChoiceEntry> choices = [];
        AddIfPresent(choices, 1, Choice1, Choice1Institution);
        AddIfPresent(choices, 2, Choice2, Choice2Institution);
        AddIfPresent(choices, 3, Choice3, Choice3Institution);

        if (!string.IsNullOrWhiteSpace(ExtraChoicesJson))
        {
            try
            {
                List<OrientationChoiceEntry>? extras =
                    JsonSerializer.Deserialize<List<OrientationChoiceEntry>>(ExtraChoicesJson, JsonOptions);
                if (extras is not null)
                {
                    foreach (OrientationChoiceEntry extra in extras.OrderBy(e => e.Rank))
                    {
                        if (extra.Rank > 3 && (!string.IsNullOrWhiteSpace(extra.StreamCode) || !string.IsNullOrWhiteSpace(extra.TargetInstitution)))
                        {
                            choices.Add(new OrientationChoiceEntry(
                                extra.Rank,
                                NormalizeOptional(extra.StreamCode),
                                NormalizeOptional(extra.TargetInstitution)));
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // Corrupt extra JSON should not break loading core 1..3 choices.
            }
        }

        return choices;
    }

    public void SetRankedChoices(IEnumerable<OrientationChoiceEntry>? choices)
    {
        List<OrientationChoiceEntry> normalized = (choices ?? [])
            .Where(c => c.Rank >= 1 && (!string.IsNullOrWhiteSpace(c.StreamCode) || !string.IsNullOrWhiteSpace(c.TargetInstitution)))
            .OrderBy(c => c.Rank)
            .Select((c, idx) => new OrientationChoiceEntry(
                idx + 1,
                NormalizeOptional(c.StreamCode),
                NormalizeOptional(c.TargetInstitution)))
            .ToList();

        Choice1 = normalized.ElementAtOrDefault(0)?.StreamCode;
        Choice1Institution = normalized.ElementAtOrDefault(0)?.TargetInstitution;
        Choice2 = normalized.ElementAtOrDefault(1)?.StreamCode;
        Choice2Institution = normalized.ElementAtOrDefault(1)?.TargetInstitution;
        Choice3 = normalized.ElementAtOrDefault(2)?.StreamCode;
        Choice3Institution = normalized.ElementAtOrDefault(2)?.TargetInstitution;

        List<OrientationChoiceEntry> extras = normalized.Skip(3).ToList();
        ExtraChoicesJson = extras.Count > 0
            ? JsonSerializer.Serialize(extras, JsonOptions)
            : null;
    }

    public bool HasAnyChoices() =>
        !string.IsNullOrWhiteSpace(Choice1)
        || !string.IsNullOrWhiteSpace(Choice2)
        || !string.IsNullOrWhiteSpace(Choice3)
        || !string.IsNullOrWhiteSpace(ExtraChoicesJson);

    public bool DiffersFromChoice1() =>
        DiffersFromChoice1(Choice1, Choice1Institution, AssignedStream, ReceivingInstitution);

    public static bool DiffersFromChoice1(
        string? choice1Stream,
        string? choice1Institution,
        string? assignedStream,
        string? receivingInstitution)
    {
        string? c1Stream = NormalizeOptional(choice1Stream);
        string? finalStream = NormalizeOptional(assignedStream);
        if (c1Stream is not null && finalStream is not null
            && !string.Equals(c1Stream, finalStream, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? c1Inst = NormalizeOptional(choice1Institution);
        string? finalInst = NormalizeOptional(receivingInstitution);
        if (c1Inst is not null && finalInst is not null
            && !string.Equals(c1Inst, finalInst, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    public static string? NormalizeOptional(string? value)
    {
        string trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static void AddIfPresent(
        List<OrientationChoiceEntry> choices,
        int rank,
        string? streamCode,
        string? targetInstitution)
    {
        string? s = NormalizeOptional(streamCode);
        string? inst = NormalizeOptional(targetInstitution);
        if (s is not null || inst is not null)
        {
            choices.Add(new OrientationChoiceEntry(rank, s, inst));
        }
    }
}
