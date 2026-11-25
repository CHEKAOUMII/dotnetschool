// Pencil2 — one identity-probe read (design §2.3/§8). The SHA-256 fingerprint is
// computed over the exact byte stream the identity cells were parsed from, so a
// preview staged from the same bytes can be bound to this probe result and any
// workbook mutation between probe and preview is detectable.

namespace Pencil2.Application.ImportCenter.NotesCc;

/// <param name="Identity">The workbook's self-describing identity cells.</param>
/// <param name="SourceSha256">
/// Uppercase hex SHA-256 of the bytes the identity was read from; null when the
/// source could not be hashed (the caller then cannot bind and must not assume).
/// </param>
public sealed record NotesCcIdentityProbeResult(
    NotesCcIdentity Identity,
    string? SourceSha256);
