//! The Rust port of `src/Pencil2.Application/Students/StudentMovementCorrection.cs`.

#![forbid(unsafe_code)]

use std::fmt::Write;

use pencil2_grading_catalog::push_dotnet_json_escaped;
use sha2::{Digest, Sha256};

fn sha256_upper_hex(bytes: &[u8]) -> String {
    let digest = Sha256::digest(bytes);
    let mut hex = String::with_capacity(64);
    for b in digest {
        let _ = write!(hex, "{b:02X}");
    }
    hex
}

/// Port of `HashString` (`src/Pencil2.Application/Students/StudentMovementCorrection.cs:335`).
pub fn hash_string(value: Option<String>) -> Result<Option<String>, String> {
    // INFALLIBLE: returns None on null or SHA-256 uppercase hex of UTF-8 bytes.
    Ok(value.map(|s| sha256_upper_hex(s.as_bytes())))
}

/// Port of `ComputePairedEvidenceHash` (`src/Pencil2.Application/Students/StudentMovementCorrection.cs:349`).
pub fn compute_paired_evidence_hash(
    movement_state_hash: String,
    student_state_hash: String,
) -> Result<String, String> {
    if movement_state_hash.trim().is_empty() {
        return Err("System.ArgumentException: movementStateHash cannot be whitespace".to_string());
    }
    if student_state_hash.trim().is_empty() {
        return Err("System.ArgumentException: studentStateHash cannot be whitespace".to_string());
    }

    let mut payload = String::with_capacity(160);
    payload.push_str("{\"MovementState\":");
    push_dotnet_json_escaped(&mut payload, &movement_state_hash);
    payload.push_str(",\"StudentState\":");
    push_dotnet_json_escaped(&mut payload, &student_state_hash);
    payload.push('}');
    Ok(sha256_upper_hex(payload.as_bytes()))
}
