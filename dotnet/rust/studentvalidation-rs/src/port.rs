//! The Rust port of `src/Pencil2.Application/Students/StudentValidation.cs`.

#![forbid(unsafe_code)]

use serde_json::{Value, json};

fn is_valid_school_year(s: &str) -> bool {
    let b = s.as_bytes();
    b.len() == 9
        && b[4] == b'/'
        && b[..4].iter().all(u8::is_ascii_digit)
        && b[5..].iter().all(u8::is_ascii_digit)
}

/// Port of `RequireSchoolYear` (`src/Pencil2.Application/Students/StudentValidation.cs:48`).
pub fn require_school_year(value: Option<String>) -> Result<String, String> {
    let str_val = value.as_deref().unwrap_or("").trim();
    if str_val.is_empty() {
        return Err(
            "Pencil2.Domain.Students.StudentValidationException: السنة الدراسية مطلوبة".to_string(),
        );
    }
    if !is_valid_school_year(str_val) {
        return Err(
            "Pencil2.Domain.Students.StudentValidationException: السنة الدراسية يجب أن تكون بصيغة YYYY/YYYY (مثال: 2024/2025)"
                .to_string(),
        );
    }
    Ok(str_val.to_string())
}

/// Port of `NormalizeYear` (`src/Pencil2.Application/Students/StudentValidation.cs:66`).
pub fn normalize_year(value: Option<String>) -> Result<String, String> {
    // INFALLIBLE: pure trim.
    Ok(value.as_deref().unwrap_or("").trim().to_string())
}

/// Port of `NormalizePagination` (`src/Pencil2.Application/Students/StudentValidation.cs:107`).
pub fn normalize_pagination(page: i64, page_size: i64) -> Result<Value, String> {
    // INFALLIBLE: bounded i32 pagination normalization returning 3-element tuple array.
    let page_i32 = page as i32;
    let size_i32 = page_size as i32;
    let p = if page_i32 <= 0 { 1 } else { page_i32 }.max(1);
    let raw = if size_i32 <= 0 { 20 } else { size_i32 };
    let size = raw.clamp(1, 500);
    let offset = p.wrapping_sub(1).wrapping_mul(size);
    Ok(json!([p, size, offset]))
}
