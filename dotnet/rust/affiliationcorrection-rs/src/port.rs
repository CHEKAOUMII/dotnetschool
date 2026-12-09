//! The Rust port of `src/Pencil2.Application/Teachers/AffiliationCorrection.cs`.

#![forbid(unsafe_code)]

use std::fmt::Write;

use pencil2_grading_catalog::push_dotnet_json_escaped;
use sha2::{Digest, Sha256};

/// Port of `FingerprintAbsent` (`src/Pencil2.Application/Teachers/AffiliationCorrection.cs:114`).
pub fn fingerprint_absent(
    teacher_id: i64,
    school_year: String,
    cycle_code: String,
) -> Result<String, String> {
    // INFALLIBLE: pure JSON serialization + SHA-256 hex digest.
    let mut payload = String::with_capacity(96);
    payload.push_str("{\"present\":false,\"TeacherId\":");
    let _ = write!(payload, "{}", teacher_id as i32);
    payload.push_str(",\"SchoolYear\":");
    push_dotnet_json_escaped(&mut payload, &school_year);
    payload.push_str(",\"CycleCode\":");
    push_dotnet_json_escaped(&mut payload, &cycle_code);
    payload.push('}');

    let digest = Sha256::digest(payload.as_bytes());
    let mut hex = String::with_capacity(64);
    for b in digest {
        let _ = write!(hex, "{b:02X}");
    }
    Ok(hex)
}
