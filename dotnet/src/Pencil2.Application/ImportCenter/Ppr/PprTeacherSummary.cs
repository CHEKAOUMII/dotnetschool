namespace Pencil2.Application.ImportCenter.Ppr;

/// <summary>
/// Preview counts for teacher records in the destination school year.
/// </summary>
public sealed record PprTeacherSummary(
    string Destination,
    int New,
    int Changed,
    int Unchanged);
