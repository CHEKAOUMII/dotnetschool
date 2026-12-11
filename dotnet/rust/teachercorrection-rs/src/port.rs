//! The Rust port of `src/Pencil2.Application/Teachers/TeacherCorrection.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::push_dotnet_json_escaped;

/// Port of `CycleScope` (`src/Pencil2.Application/Teachers/TeacherCorrection.cs:35`).
pub fn cycle_scope(cycles: Option<Vec<String>>) -> Result<String, String> {
    let Some(list) = cycles else {
        return Err("System.ArgumentNullException: Value cannot be null.".to_string());
    };

    let mut unique: Vec<String> = Vec::with_capacity(list.len());
    for c in list {
        if !unique.contains(&c) {
            unique.push(c);
        }
    }
    unique.sort_by(|a, b| a.encode_utf16().cmp(b.encode_utf16()));

    let mut out = String::with_capacity(32);
    out.push('[');
    for (idx, item) in unique.iter().enumerate() {
        if idx > 0 {
            out.push(',');
        }
        push_dotnet_json_escaped(&mut out, item);
    }
    out.push(']');
    Ok(out)
}
