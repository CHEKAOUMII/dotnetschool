using Pencil2.Domain.Common;

namespace Pencil2.Domain.Students;

/// <summary>A Massar transfer retained even when the annual student record is still missing.</summary>
public sealed class StudentTransfer : AuditableEntity, IAudited, ICycleScoped
{
    public string StudentCode { get; set; } = "";
    public string FamilyName { get; set; } = "";
    public string GivenName { get; set; } = "";
    public MovementType Direction { get; set; }
    public DateOnly TransferDate { get; set; }
    public string TransferType { get; set; } = "";
    public string OriginSchool { get; set; } = "";
    public string ReceivingSchool { get; set; } = "";
    public string OtherDirectorate { get; set; } = "";
    public string OtherAcademy { get; set; } = "";
    public string Level { get; set; } = "";
    public string SchoolYear { get; set; } = "";
    public string CycleCode { get; set; } = "";
    string? ICycleScoped.CycleCode { get => CycleCode; set => CycleCode = value ?? ""; }
    public int? MovementId { get; set; }
    public string? CertificateNumber { get; set; }
    public DateOnly? CertificateDate { get; set; }
    public string? RequestNumber { get; set; }
    public DateOnly? RequestDate { get; set; }
}
