// Pencil2 — one absence identity-probe read (audit F09). The SHA-256 fingerprint
// is computed over the exact byte stream the header identity was parsed from, so
// a preview staged from the same bytes can be bound to this probe result
// (preview.SourceSha256) and any workbook mutation between probe and preview is
// detectable before the staged preview is accepted.
namespace Pencil2.Application.ImportCenter.Absences;

/// <param name="Identity">The workbook's header identity (layout L1–L3).</param>
/// <param name="SourceSha256">
/// Uppercase hex SHA-256 of the bytes the identity was read from; null when the
/// source could not be hashed (the caller then cannot bind and must not assume).
/// </param>
public sealed record MassarAbsenceIdentityProbeResult(
    MassarAbsenceIdentity Identity,
    string? SourceSha256);
