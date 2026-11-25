// Pencil2 — identity probe seam for batch grouping (design §2.3/§8).

namespace Pencil2.Application.ImportCenter.NotesCc;

public interface INotesCcIdentityProbe
{
    /// <summary>
    /// Reads only the identity cells plus the workbook fingerprint; used before a full
    /// preview so batching and duplicate decisions can be bound to verified bytes and
    /// rechecked against the staged preview's source hash.
    /// </summary>
    Task<NotesCcIdentityProbeResult> ReadIdentityAsync(string path, CancellationToken ct = default);
}
