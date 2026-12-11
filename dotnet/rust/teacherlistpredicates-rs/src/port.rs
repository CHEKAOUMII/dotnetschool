//! The Rust port of `src/Pencil2.Application/Teachers/TeacherListPredicates.cs`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::to_lower_invariant;

fn is_male_flag(gender: Option<&str>) -> bool {
    let g = gender.unwrap_or("");
    g.contains('1') || g.contains("ذكر")
}

/// Port of `IsMale` (`src/Pencil2.Application/Teachers/TeacherListPredicates.cs:27`).
pub fn is_male(gender: Option<String>) -> Result<bool, String> {
    // INFALLIBLE: pure string substring check.
    Ok(is_male_flag(gender.as_deref()))
}

/// Port of `IsFemale` (`src/Pencil2.Application/Teachers/TeacherListPredicates.cs:29`).
pub fn is_female(gender: Option<String>) -> Result<bool, String> {
    // INFALLIBLE: checks !IsMale && (contains '2' or Arabic female label).
    let g = gender.as_deref().unwrap_or("");
    Ok(!is_male_flag(Some(g)) && (g.contains('2') || g.contains("أنثى")))
}

/// Port of `IsTeachingRole` (`src/Pencil2.Application/Teachers/TeacherListPredicates.cs:46`).
pub fn is_teaching_role(function_title: Option<String>) -> Result<bool, String> {
    // INFALLIBLE: invariant-lowercased keyword check.
    let fn_lower = to_lower_invariant(function_title.as_deref().unwrap_or(""));
    Ok(fn_lower.contains("مدرس")
        || fn_lower.contains("enseignant")
        || fn_lower.contains("surnombre")
        || fn_lower.contains("فائض"))
}

/// Port of `SubjectLabel` (`src/Pencil2.Application/Teachers/TeacherListPredicates.cs:55`).
pub fn subject_label(
    specialty_subject: Option<String>,
    subject: Option<String>,
) -> Result<Option<String>, String> {
    // INFALLIBLE: pure non-whitespace fallback selection.
    if specialty_subject
        .as_deref()
        .is_some_and(|s| !s.trim().is_empty())
    {
        return Ok(specialty_subject);
    }
    if subject.as_deref().is_some_and(|s| !s.trim().is_empty()) {
        return Ok(subject);
    }
    Ok(None)
}

/// Port of `SourceLabel` (`src/Pencil2.Application/Teachers/TeacherListPredicates.cs:65`).
pub fn source_label(source: Option<String>) -> Result<String, String> {
    // INFALLIBLE: constant match on source slug.
    Ok(match source.as_deref() {
        Some("agent_xml") => "الوزارة",
        Some("fet") => "FET",
        _ => "يدوي",
    }
    .to_string())
}
