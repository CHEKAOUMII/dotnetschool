using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;

namespace Pencil2.Contracts;

/// <summary>Authentication and academic scope attached to one grade-store request.</summary>
public sealed record GradeStoreCallScope(
    string? SessionToken,
    string? CycleCode,
    string? SchoolYear,
    string? AppVersion = null)
{
    /// <summary>Normalized tenant login code (<c>X-School-Code</c>); null in single-school mode.</summary>
    public string? SchoolCode { get; init; }
}

public sealed record GradeStoreSaveRequest(GradeRecord Record);

public sealed record GradeStoreSaveManyRequest(IReadOnlyList<GradeRecord> Records);

public sealed record GradeStoreMutationResponse(
    bool Success,
    long ConfigVersion);

public sealed record GradeStoreSaveManyResponse(
    IReadOnlyList<GradeWriteResult> Results,
    long ConfigVersion);

public sealed record GradeCorrectionHttpRequest(
    GradeCorrectionRequest Request,
    ConfirmedCorrectionEnvelope ConfirmedCorrection);

public sealed record GradeTeacherCorrectionHttpRequest(
    GradeTeacherCorrectionRequest Request,
    ConfirmedCorrectionEnvelope ConfirmedCorrection);
