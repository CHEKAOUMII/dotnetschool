// Pencil2 — identity probe seam for absence batch grouping (audit F09).
namespace Pencil2.Application.ImportCenter.Absences;

/// <summary>
/// Reads only the header identity cells plus the workbook fingerprint; used
/// before a full preview so batching/grouping and duplicate decisions can be
/// bound to verified bytes and rechecked against the staged preview's source
/// hash. Establishment summaries (L4) remain refused by the underlying layout
/// detection, exactly as in the full reader.
/// </summary>
public interface IMassarAbsenceIdentityProbe
{
    Task<MassarAbsenceIdentityProbeResult> ReadIdentityAsync(string path, CancellationToken ct = default);
}
