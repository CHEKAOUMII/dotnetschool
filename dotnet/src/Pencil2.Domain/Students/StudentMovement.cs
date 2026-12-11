// M1 Students — movement entity.
// Electron behavior ported from: main/repos/student-movements.js, main/db/schema.js.
// Quarantine table (student_movements_quarantine) is dropped per plan §7 (import-time
// reject report only). Sync capture dropped; movements inherit the owner's cycle.

using Pencil2.Domain.Common;

namespace Pencil2.Domain.Students;

public enum MovementType
{
    Arrival,
    Departure,
    Internal,
    Dropout,
    Expulsion,
    NotEnrolled,
    TransferredIn,
}

public static class MovementTypeCodes
{
    public const string Arrival = "arrival";
    public const string Departure = "departure";
    public const string Internal = "internal";
    public const string Dropout = "dropout";
    public const string Expulsion = "expulsion";
    public const string NotEnrolled = "not_enrolled";
    public const string TransferredIn = "transferred_in";

    /// <summary>Movement types joined as "status evidence" by getByStatus.</summary>
    public static readonly IReadOnlySet<string> StatusEvidence =
        new HashSet<string> { Dropout, Expulsion, NotEnrolled, TransferredIn };

    public static StudentStatus? ResultingStatus(MovementType movement) => movement switch
    {
        MovementType.Arrival => StudentStatus.Active,
        MovementType.Departure => StudentStatus.Inactive,
        MovementType.Dropout => StudentStatus.Dropout,
        _ => null,
    };

    public static string ToCode(MovementType type) => type switch
    {
        MovementType.Arrival => Arrival,
        MovementType.Departure => Departure,
        MovementType.Internal => Internal,
        MovementType.Dropout => Dropout,
        MovementType.Expulsion => Expulsion,
        MovementType.NotEnrolled => NotEnrolled,
        MovementType.TransferredIn => TransferredIn,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    public static MovementType Parse(string? code) => code?.Trim() switch
    {
        Arrival => MovementType.Arrival,
        Departure => MovementType.Departure,
        Internal => MovementType.Internal,
        Dropout => MovementType.Dropout,
        Expulsion => MovementType.Expulsion,
        NotEnrolled => MovementType.NotEnrolled,
        TransferredIn => MovementType.TransferredIn,
        _ => throw new StudentValidationException($"نوع الحركة غير صالح: {code}"),
    };
}

/// <summary>
/// Student movement (arrival / departure / internal transfer / status change).
/// Composite owner FK: (student_id, cycle_code) referencing the student row.
/// </summary>
public sealed class StudentMovement : AuditableEntity, IAudited
{
    public int StudentId { get; set; }
    public MovementType MovementType { get; set; }
    public string? FromSection { get; set; }
    public string? ToSection { get; set; }
    public DateOnly MovementDate { get; set; }
    public string? Notes { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public string CycleCode { get; set; } = string.Empty;
}
