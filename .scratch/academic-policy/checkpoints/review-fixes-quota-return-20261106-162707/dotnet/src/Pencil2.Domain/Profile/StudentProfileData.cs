using Pencil2.Domain.Common;

namespace Pencil2.Domain.Profile;

// Profile contents can contain sensitive notes and must not enter audit payloads.
public sealed class StudentProfileData : AuditableEntity
{
    public int StudentId { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string TabKey { get; set; } = string.Empty;
    public string DataJson { get; set; } = "{}";
    public string SchoolYear { get; set; } = string.Empty;
    public string CycleCode { get; set; } = string.Empty;
    public string? UpdatedBy { get; set; }
}

public sealed class StudentRiskSnapshot : AuditableEntity
{
    public int StudentId { get; set; }
    public string StudentCode { get; set; } = string.Empty;
    public string SchoolYear { get; set; } = string.Empty;
    public long? RiskScore { get; set; }
    public string? RiskLevel { get; set; }
    public string? UpdatedBy { get; set; }
}
