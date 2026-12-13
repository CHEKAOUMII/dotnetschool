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
/// The one chronology every student-movement writer uses: movements order by
/// (<see cref="StudentMovement.MovementDate"/>, <see cref="StudentMovement.Id"/>) ascending and the
/// latest movement is the maximum. The movement Id is the same-day tie-breaker, matching the
/// historical movement-correction workflow, so a movement recorded later on the same day wins
/// over an earlier same-day movement. Callers must scope the movement collection to one student
/// record (same student, data school year and education cycle); <c>IsLatest*</c> additionally
/// filters to the candidate's own scope. Soft-deleted movements never count.
/// Status and section are separate projections: a status-bearing movement (one with a
/// <see cref="MovementTypeCodes.ResultingStatus"/>) can only be superseded by a later
/// status-bearing movement, and a section-bearing internal movement (one carrying a target
/// section) only by a later section-bearing one. An unrelated later event therefore does not
/// suppress a valid status or section change, and an older out-of-order entry is recorded in
/// history without overwriting a newer roster state.
/// </summary>
public static class StudentMovementChronology
{
    public static int Compare(StudentMovement left, StudentMovement right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        int byDate = left.MovementDate.CompareTo(right.MovementDate);
        return byDate != 0 ? byDate : left.Id.CompareTo(right.Id);
    }

    /// <summary>Latest live movement of any type in <paramref name="movements"/>, or null.</summary>
    public static StudentMovement? LatestMovement(IEnumerable<StudentMovement> movements) =>
        Latest(movements, static _ => true);

    /// <summary>Latest live status-bearing movement, or null.</summary>
    public static StudentMovement? LatestStatusMovement(IEnumerable<StudentMovement> movements) =>
        Latest(movements, IsStatusBearing);

    /// <summary>Latest live section-bearing movement, or null.</summary>
    public static StudentMovement? LatestSectionMovement(IEnumerable<StudentMovement> movements) =>
        Latest(movements, IsSectionBearing);

    public static bool IsLatestMovement(StudentMovement candidate, IEnumerable<StudentMovement> movements) =>
        IsLatest(candidate, movements, static _ => true);

    public static bool IsLatestStatusMovement(StudentMovement candidate, IEnumerable<StudentMovement> movements) =>
        IsLatest(candidate, movements, IsStatusBearing);

    public static bool IsLatestSectionMovement(StudentMovement candidate, IEnumerable<StudentMovement> movements) =>
        IsLatest(candidate, movements, IsSectionBearing);

    public static bool IsStatusBearing(StudentMovement movement)
    {
        ArgumentNullException.ThrowIfNull(movement);
        return MovementTypeCodes.ResultingStatus(movement.MovementType) is not null;
    }

    public static bool IsSectionBearing(StudentMovement movement)
    {
        ArgumentNullException.ThrowIfNull(movement);
        return movement.MovementType == MovementType.Internal && movement.ToSection is not null;
    }

    private static StudentMovement? Latest(
        IEnumerable<StudentMovement> movements, Func<StudentMovement, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(movements);
        StudentMovement? latest = null;
        foreach (StudentMovement movement in movements)
        {
            if (movement.DeletedAt is not null || !predicate(movement))
            {
                continue;
            }

            if (latest is null || Compare(movement, latest) > 0)
            {
                latest = movement;
            }
        }

        return latest;
    }

    private static bool IsLatest(
        StudentMovement candidate, IEnumerable<StudentMovement> movements, Func<StudentMovement, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(movements);
        if (candidate.DeletedAt is not null || !predicate(candidate))
        {
            return false;
        }

        StudentMovement? latest = Latest(
            movements.Where(movement => movement.StudentId == candidate.StudentId
                && string.Equals(movement.SchoolYear, candidate.SchoolYear, StringComparison.Ordinal)
                && string.Equals(movement.CycleCode, candidate.CycleCode, StringComparison.Ordinal)),
            predicate);
        return latest is not null
            && (ReferenceEquals(latest, candidate) || (candidate.Id > 0 && latest.Id == candidate.Id));
    }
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
