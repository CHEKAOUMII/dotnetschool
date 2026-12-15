using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.Domain.Tests.Students;

/// <summary>
/// Finding 4: one (MovementDate, Id) chronology for manual entry, transfer linking
/// and corrections, with status and section evaluated as separate projections.
/// </summary>
public sealed class StudentMovementChronologyTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "collegial";

    private static StudentMovement Movement(
        int id,
        MovementType type,
        string date,
        string? toSection = null,
        string schoolYear = Year,
        string cycleCode = Cycle,
        DateTime? deletedAt = null) => new()
    {
        Id = id,
        StudentId = 5,
        MovementType = type,
        ToSection = toSection,
        MovementDate = DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture),
        SchoolYear = schoolYear,
        CycleCode = cycleCode,
        DeletedAt = deletedAt,
    };

    [Fact]
    public void LatestMovementOrdersByDateThenId()
    {
        var older = Movement(9, MovementType.Departure, "2025-10-01");
        var newerSameDayLowerId = Movement(2, MovementType.Arrival, "2025-11-01");
        var newerSameDayHigherId = Movement(7, MovementType.Departure, "2025-11-01");

        Assert.Same(newerSameDayHigherId,
            StudentMovementChronology.LatestMovement([older, newerSameDayLowerId, newerSameDayHigherId]));
        Assert.True(StudentMovementChronology.Compare(newerSameDayHigherId, newerSameDayLowerId) > 0);
        Assert.True(StudentMovementChronology.Compare(older, newerSameDayHigherId) < 0);
    }

    [Fact]
    public void OlderDepartureIsNotLatestStatusAfterNewerArrival()
    {
        var arrival = Movement(1, MovementType.Arrival, "2025-11-10");
        var departure = Movement(2, MovementType.Departure, "2025-10-05");

        Assert.False(StudentMovementChronology.IsLatestStatusMovement(departure, [arrival, departure]));
        Assert.True(StudentMovementChronology.IsLatestStatusMovement(arrival, [arrival, departure]));
    }

    [Fact]
    public void SameDayLaterRecordedMovementWinsTheStatusTie()
    {
        var arrival = Movement(3, MovementType.Arrival, "2025-11-10");
        var departure = Movement(4, MovementType.Departure, "2025-11-10");

        Assert.True(StudentMovementChronology.IsLatestStatusMovement(departure, [arrival, departure]));
        Assert.False(StudentMovementChronology.IsLatestStatusMovement(arrival, [arrival, departure]));
    }

    [Fact]
    public void StatusAndSectionAreEvaluatedIndependently()
    {
        // A later status event does not suppress an earlier internal section move,
        // because no later section-bearing movement exists.
        var arrival = Movement(1, MovementType.Arrival, "2025-11-10");
        var sectionMove = Movement(2, MovementType.Internal, "2025-10-05", toSection: "S2");

        Assert.True(StudentMovementChronology.IsLatestSectionMovement(sectionMove, [arrival, sectionMove]));

        // A later internal move does not suppress an earlier departure's status
        // effect, because no later status-bearing movement exists.
        var laterInternal = Movement(1, MovementType.Internal, "2025-11-10", toSection: "S3");
        var departure = Movement(2, MovementType.Departure, "2025-10-05");

        Assert.True(StudentMovementChronology.IsLatestStatusMovement(departure, [laterInternal, departure]));
        Assert.False(StudentMovementChronology.IsLatestSectionMovement(departure, [laterInternal, departure]));
    }

    [Fact]
    public void OlderInternalIsNotLatestSectionAfterNewerInternal()
    {
        var newer = Movement(1, MovementType.Internal, "2025-11-10", toSection: "S3");
        var older = Movement(2, MovementType.Internal, "2025-10-05", toSection: "S2");

        Assert.False(StudentMovementChronology.IsLatestSectionMovement(older, [newer, older]));
        Assert.Equal("S3", StudentMovementChronology.LatestSectionMovement([newer, older])!.ToSection);
    }

    [Fact]
    public void MovementsOutsideTheCandidateSchoolYearOrCycleDoNotSupersedeIt()
    {
        var otherYear = Movement(1, MovementType.Arrival, "2026-11-10", schoolYear: "2026/2027");
        var otherCycle = Movement(2, MovementType.Arrival, "2026-10-10", cycleCode: "qualifiant");
        var departure = Movement(3, MovementType.Departure, "2025-10-05");

        Assert.True(StudentMovementChronology.IsLatestStatusMovement(
            departure, [otherYear, otherCycle, departure]));
    }

    [Fact]
    public void DeletedMovementsNeverSupersedeALiveCandidate()
    {
        var deletedArrival = Movement(1, MovementType.Arrival, "2025-11-10",
            deletedAt: new DateTime(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc));
        var departure = Movement(2, MovementType.Departure, "2025-10-05");

        Assert.True(StudentMovementChronology.IsLatestStatusMovement(departure, [deletedArrival, departure]));
        Assert.Null(StudentMovementChronology.LatestStatusMovement([deletedArrival]));
    }

    [Theory]
    [InlineData(MovementType.Expulsion)]
    [InlineData(MovementType.NotEnrolled)]
    [InlineData(MovementType.TransferredIn)]
    public void MovementsWithoutAResultingStatusAreNotStatusBearing(MovementType type)
    {
        StudentMovement movement = Movement(1, type, "2025-10-05");

        Assert.False(StudentMovementChronology.IsStatusBearing(movement));
        Assert.False(StudentMovementChronology.IsLatestStatusMovement(movement, [movement]));
    }

    [Fact]
    public void InternalMovementWithoutATargetSectionIsNotSectionBearing()
    {
        StudentMovement movement = Movement(1, MovementType.Internal, "2025-10-05");

        Assert.False(StudentMovementChronology.IsSectionBearing(movement));
        Assert.False(StudentMovementChronology.IsLatestSectionMovement(movement, [movement]));
    }
}
