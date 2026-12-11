//! The Rust port of `src/Pencil2.Application/Grades/GradeTeacherCorrection.cs`.

#![forbid(unsafe_code)]

use std::fmt::Write;

const OPERATION: &str = "grade.teacher.update";

fn push_json_escaped(out: &mut String, s: &str) {
    out.push('"');
    let mut buf = [0u16; 2];
    for ch in s.chars() {
        match ch {
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            '\x08' => out.push_str("\\b"),
            '\x0c' => out.push_str("\\f"),
            '"' | '<' | '>' | '&' | '\'' | '+' | '`' => {
                let _ = write!(out, "\\u{:04X}", ch as u32);
            }
            c if c.is_ascii() && !c.is_control() => out.push(c),
            c => {
                for unit in c.encode_utf16(&mut buf).iter() {
                    let _ = write!(out, "\\u{unit:04X}");
                }
            }
        }
    }
    out.push('"');
}

fn push_opt_str_field(out: &mut String, key: &str, val: Option<&str>) {
    out.push(',');
    push_json_escaped(out, key);
    out.push(':');
    match val {
        Some(v) => push_json_escaped(out, v),
        None => out.push_str("null"),
    }
}

/// Port of `TeacherAuditJson` (`src/Pencil2.Application/Grades/GradeTeacherCorrection.cs:214`).
pub fn teacher_audit_json(
    grade_id: i64,
    school_year: String,
    cycle_code: String,
    teacher_id: Option<i64>,
    teacher_name: Option<String>,
    teacher_resolution: Option<String>,
) -> Result<String, String> {
    // INFALLIBLE: pure JSON formatting matching System.Text.Json JavaScriptEncoder.Default.
    let mut out = String::with_capacity(128);
    out.push('{');
    out.push_str("\"operation\":");
    push_json_escaped(&mut out, OPERATION);
    out.push_str(",\"gradeId\":");
    let _ = write!(out, "{grade_id}");
    push_opt_str_field(&mut out, "schoolYear", Some(&school_year));
    push_opt_str_field(&mut out, "cycleCode", Some(&cycle_code));
    out.push_str(",\"teacherId\":");
    match teacher_id {
        Some(id) => {
            let _ = write!(out, "{id}");
        }
        None => out.push_str("null"),
    }
    push_opt_str_field(&mut out, "teacherName", teacher_name.as_deref());
    push_opt_str_field(&mut out, "teacherResolution", teacher_resolution.as_deref());
    out.push('}');
    Ok(out)
}
