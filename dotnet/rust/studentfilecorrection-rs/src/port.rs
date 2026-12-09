//! The Rust port of `src/Pencil2.Application/Students/StudentFileCorrection.cs`.

#![forbid(unsafe_code)]

use std::fmt::Write;

use pencil2_grading_catalog::push_dotnet_json_escaped;
use sha2::{Digest, Sha256};

/// Port of `FingerprintAbsent` (`src/Pencil2.Application/Students/StudentFileCorrection.cs:102`).
pub fn fingerprint_absent(
    student_id: i64,
    school_year: String,
    cycle_code: String,
    doc_key: String,
) -> Result<String, String> {
    if school_year.trim().is_empty() {
        return Err("System.ArgumentException: schoolYear cannot be whitespace".to_string());
    }
    if cycle_code.trim().is_empty() {
        return Err("System.ArgumentException: cycleCode cannot be whitespace".to_string());
    }
    if doc_key.trim().is_empty() {
        return Err("System.ArgumentException: docKey cannot be whitespace".to_string());
    }

    let mut payload = String::with_capacity(128);
    payload.push_str("{\"present\":false,\"StudentId\":");
    let _ = write!(payload, "{}", student_id as i32);
    payload.push_str(",\"SchoolYear\":");
    push_dotnet_json_escaped(&mut payload, &school_year);
    payload.push_str(",\"CycleCode\":");
    push_dotnet_json_escaped(&mut payload, &cycle_code);
    payload.push_str(",\"DocKey\":");
    push_dotnet_json_escaped(&mut payload, doc_key.trim());
    payload.push('}');

    let digest = Sha256::digest(payload.as_bytes());
    let mut hex = String::with_capacity(64);
    for b in digest {
        let _ = write!(hex, "{b:02X}");
    }
    Ok(hex)
}
