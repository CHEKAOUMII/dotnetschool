// Pencil2 — identity probe seam for batch grouping (design §2.3/§8).

namespace Pencil2.Application.ImportCenter.NotesCc;

public interface INotesCcIdentityProbe
{
    /// <summary>Reads only the identity cells; used before a full preview.</summary>
    Task<NotesCcIdentity> ReadIdentityAsync(string path, CancellationToken ct = default);
}
