//! The Rust port of `src/Pencil2.Application/Levels/`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::{CYCLE_COLLEGIAL, CYCLE_PRIMARY, CYCLE_QUALIFIANT};
use serde_json::json;

const QUALIFIANT_LEVELS: &[(&str, &str, i32)] = &[
    ("TCSF", "الجذع المشترك العلمي خيار فرنسية", 1),
    ("TCSA", "الجذع المشترك العلمي خيار عربية", 2),
    ("TCS", "الجذع المشترك العلمي", 1),
    ("TCLSH", "الجذع المشترك للآداب والعلوم الإنسانية", 3),
    ("TCL", "الجذع المشترك للآداب والعلوم الإنسانية", 3),
    ("TCTF", "الجذع المشترك التكنولوجي", 4),
    ("1BACSMF", "الأولى باكالوريا علوم رياضية خيار فرنسية", 5),
    ("1BACSMA", "الأولى باكالوريا علوم رياضية خيار عربية", 6),
    ("1BACSM", "الأولى باكالوريا العلوم الرياضية", 5),
    ("1BACSEF", "الأولى باكالوريا علوم تجريبية خيار فرنسية", 7),
    ("1BACSEA", "الأولى باكالوريا علوم تجريبية خيار عربية", 8),
    ("1BACSE", "الأولى باكالوريا علوم تجريبية", 7),
    ("1BACSH", "الأولى باكالوريا آداب وعلوم إنسانية", 9),
    ("1BACL", "الأولى باكالوريا آداب وعلوم إنسانية", 9),
    ("1BACSEG", "الأولى باكالوريا علوم الإقتصاد والتدبير", 10),
    ("1BACECO", "الأولى باكالوريا علوم الإقتصاد والتدبير", 10),
    ("1BACGE", "الأولى باكالوريا علوم الإقتصاد والتدبير", 10),
    ("2BACSMA", "الثانية باكالوريا علوم رياضية أ", 11),
    ("2BACSMB", "الثانية باكالوريا علوم رياضية ب", 12),
    ("2BACSM", "الثانية باكالوريا علوم رياضية", 11),
    ("2BACSVTF", "الثانية باكالوريا علوم الحياة والأرض", 13),
    ("2BACSVT", "الثانية باكالوريا علوم الحياة والأرض", 13),
    ("2BACPCF", "الثانية باكالوريا علوم فيزيائية خيار فرنسية", 14),
    ("2BACPC", "الثانية باكالوريا علوم فيزيائية", 14),
    ("2BACSPF", "الثانية باكالوريا علوم فيزيائية خيار فرنسية", 14),
    ("2BACSP", "الثانية باكالوريا علوم فيزيائية", 14),
    ("2BACSHF", "الثانية باكالوريا آداب وعلوم إنسانية", 15),
    ("2BACSH", "الثانية باكالوريا آداب وعلوم إنسانية", 15),
    ("2BACL", "الثانية باكالوريا آداب وعلوم إنسانية", 15),
    ("2BACLETF", "الثانية باكالوريا آداب", 16),
    ("2BACLET", "الثانية باكالوريا آداب", 16),
    ("2BACSECF", "الثانية باكالوريا علوم الإقتصاد والتدبير", 17),
    ("2BACSEC", "الثانية باكالوريا علوم الإقتصاد والتدبير", 17),
    ("2BACSE", "الثانية باكالوريا علوم الإقتصاد والتدبير", 17),
    ("2BACECO", "الثانية باكالوريا علوم الإقتصاد والتدبير", 17),
    ("2BACSGCF", "الثانية باكالوريا علوم التدبير المحاسباتي", 18),
    ("2BACSGC", "الثانية باكالوريا علوم التدبير المحاسباتي", 18),
    ("2BACGC", "الثانية باكالوريا علوم التدبير المحاسباتي", 18),
    ("2BACSA", "الثانية باكالوريا علوم شرعية", 19),
    ("2BACOAF", "الثانية باكالوريا تعليم أصيل", 20),
    ("2BACAO", "الثانية باكالوريا تعليم أصيل", 20),
];

fn to_upper_invariant_char(ch: char) -> char {
    if ch.is_ascii_lowercase() {
        return ch.to_ascii_uppercase();
    }
    let mut upper = ch.to_uppercase();
    match (upper.next(), upper.next()) {
        (Some(single), None) => single,
        _ => ch,
    }
}

fn to_upper_invariant(value: &str) -> String {
    value.chars().map(to_upper_invariant_char).collect()
}

fn normalize_placement_value(value: Option<&str>) -> String {
    let Some(raw) = value else {
        return String::new();
    };
    if raw.is_empty() {
        return String::new();
    }

    let trimmed = raw.trim();
    let mut out = String::with_capacity(trimmed.len());
    for ch in trimmed.chars() {
        if ch.is_whitespace() || ch == '_' {
            continue;
        }
        let folded = if ('\u{2010}'..='\u{2015}').contains(&ch) {
            '-'
        } else {
            ch
        };
        out.push(to_upper_invariant_char(folded));
    }
    out
}

fn matches_apic_section(value: &str) -> bool {
    let bytes = value.as_bytes();
    bytes.len() >= 5
        && matches!(bytes[0], b'1' | b'2' | b'3')
        && &bytes[1..5] == b"APIC"
        && (bytes.len() == 5 || bytes[5] == b'-')
}

fn matches_primary_section(value: &str) -> bool {
    let bytes = value.as_bytes();
    bytes.len() >= 3
        && (b'1'..=b'6').contains(&bytes[0])
        && &bytes[1..3] == b"AP"
        && (bytes.len() == 3 || bytes[3] == b'-')
}

fn matches_qualifiant_prefix(value: &str) -> bool {
    let bytes = value.as_bytes();
    (bytes.len() >= 4 && matches!(bytes[0], b'1' | b'2' | b'3') && &bytes[1..4] == b"BAC")
        || value.starts_with("TCS")
        || value.starts_with("TCL")
}

fn contains_prefix_ws_suffix(haystack: &str, prefixes: &[&str], suffix: &str) -> bool {
    for &prefix in prefixes {
        let mut start = 0;
        while let Some(rel) = haystack[start..].find(prefix) {
            let after_prefix = start + rel + prefix.len();
            let rest = haystack[after_prefix..].trim_start_matches(char::is_whitespace);
            if rest.starts_with(suffix) {
                return true;
            }
            start += rel + prefix.len();
        }
    }
    false
}

/// Port of `InferCycleFromSection` (`src/Pencil2.Application/Levels/EducationCycles.cs:31`).
pub fn infer_cycle_from_section(section: Option<String>) -> Result<Option<String>, String> {
    let value = normalize_placement_value(section.as_deref());
    if value.is_empty() {
        return Ok(None);
    }

    if matches_apic_section(&value) {
        return Ok(Some(CYCLE_COLLEGIAL.to_string()));
    }
    if matches_primary_section(&value) {
        return Ok(Some(CYCLE_PRIMARY.to_string()));
    }
    if matches_qualifiant_prefix(&value) {
        return Ok(Some(CYCLE_QUALIFIANT.to_string()));
    }
    Ok(None)
}

/// Port of `InferCycleFromLevel` (`src/Pencil2.Application/Levels/EducationCycles.cs:60`).
pub fn infer_cycle_from_level(level: Option<String>) -> Result<Option<String>, String> {
    let raw = level.as_deref().map_or("", str::trim);
    let value = normalize_placement_value(level.as_deref());
    if value.is_empty() && raw.is_empty() {
        return Ok(None);
    }

    if matches_apic_section(&value)
        || contains_prefix_ws_suffix(raw, &["الأولى", "الثانية", "الثالثة"], "إعدادي")
    {
        return Ok(Some(CYCLE_COLLEGIAL.to_string()));
    }
    if matches_primary_section(&value)
        || contains_prefix_ws_suffix(
            raw,
            &[
                "الأولى",
                "الثانية",
                "الثالثة",
                "الرابعة",
                "الخامسة",
                "السادسة",
            ],
            "ابتدائي",
        )
    {
        return Ok(Some(CYCLE_PRIMARY.to_string()));
    }
    if matches_qualifiant_prefix(&value)
        || raw.contains("باكالوريا")
        || raw.contains("باك")
        || contains_prefix_ws_suffix(raw, &["الجذع"], "المشترك")
    {
        return Ok(Some(CYCLE_QUALIFIANT.to_string()));
    }
    Ok(None)
}

fn is_dotnet_decimal_digit(ch: char) -> bool {
    ch.is_ascii_digit()
        || ('\u{0660}'..='\u{0669}').contains(&ch)
        || ('\u{06F0}'..='\u{06F9}').contains(&ch)
}

fn strip_trailing_section_number(value: &str) -> &str {
    let trimmed = value.trim_end_matches(is_dotnet_decimal_digit);
    if trimmed.len() == value.len() {
        return value;
    }
    let Some(last) = trimmed.chars().next_back() else {
        return trimmed;
    };
    if last == '-' || last == '_' || last.is_whitespace() {
        &trimmed[..trimmed.len() - last.len_utf8()]
    } else {
        trimmed
    }
}

/// Port of `MatchLevelFromSection` (`src/Pencil2.Application/Levels/QualifiantLevels.cs:73`).
pub fn match_level_from_section(section: Option<String>) -> Result<serde_json::Value, String> {
    let Some(raw_section) = section else {
        return Ok(json!(["other", "أخرى", 99]));
    };
    if raw_section.is_empty() {
        return Ok(json!(["other", "أخرى", 99]));
    }

    let trimmed_upper = to_upper_invariant(raw_section.trim());
    let upper = strip_trailing_section_number(&trimmed_upper).trim();

    let mut keys: Vec<(&str, &str, i32)> = QUALIFIANT_LEVELS.to_vec();
    keys.sort_by_key(|a| std::cmp::Reverse(a.0.len()));

    for (code, name, order) in keys {
        if upper == code || upper.starts_with(code) {
            return Ok(json!([code.to_ascii_lowercase(), name, order]));
        }
    }

    if upper.starts_with("TC") {
        return Ok(json!(["tc", "الجذع المشترك", 90]));
    }
    if upper.starts_with("1BAC") {
        return Ok(json!(["1bac", "الأولى باكالوريا", 91]));
    }
    if upper.starts_with("2BAC") {
        return Ok(json!(["2bac", "الثانية باكالوريا", 92]));
    }

    Ok(json!(["other", raw_section, 99]))
}

/// Port of `IsCoarseLevelCode` (`src/Pencil2.Application/Levels/QualifiantLevels.cs:109`).
pub fn is_coarse_level_code(code: Option<String>) -> Result<bool, String> {
    let Some(raw) = code else {
        return Ok(false);
    };
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return Ok(false);
    }
    Ok(trimmed.eq_ignore_ascii_case("TC")
        || trimmed.eq_ignore_ascii_case("1BAC")
        || trimmed.eq_ignore_ascii_case("2BAC"))
}

/// Port of `IsCoarseLevelLabel` (`src/Pencil2.Application/Levels/QualifiantLevels.cs:122`).
pub fn is_coarse_level_label(label: Option<String>) -> Result<bool, String> {
    let Some(raw) = label else {
        return Ok(false);
    };
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return Ok(false);
    }
    if is_coarse_level_code(Some(trimmed.to_string()))? {
        return Ok(true);
    }
    Ok(matches!(
        trimmed,
        "الجذع المشترك"
            | "الأولى باكالوريا"
            | "الأولى بكالوريا"
            | "الثانية باكالوريا"
            | "الثانية بكالوريا"
    ))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn infers_cycles_from_sections_and_levels() {
        assert_eq!(
            infer_cycle_from_section(Some("1APIC-1".into()))
                .unwrap()
                .as_deref(),
            Some("secondary_collegial")
        );
        assert_eq!(
            infer_cycle_from_section(Some("1APIC\u{2013}1".into()))
                .unwrap()
                .as_deref(),
            Some("secondary_collegial")
        );
        assert_eq!(
            infer_cycle_from_section(Some("1AP-1".into()))
                .unwrap()
                .as_deref(),
            Some("primary")
        );
        assert_eq!(
            infer_cycle_from_section(Some("2BAC-PC".into()))
                .unwrap()
                .as_deref(),
            Some("secondary_qualifiant")
        );
        assert_eq!(infer_cycle_from_section(Some("1APX".into())).unwrap(), None);

        assert_eq!(
            infer_cycle_from_level(Some("الثانية   إعدادي".into()))
                .unwrap()
                .as_deref(),
            Some("secondary_collegial")
        );
        assert_eq!(
            infer_cycle_from_level(Some("السادسة ابتدائي".into()))
                .unwrap()
                .as_deref(),
            Some("primary")
        );
        assert_eq!(
            infer_cycle_from_level(Some("الجذع\tالمشترك".into()))
                .unwrap()
                .as_deref(),
            Some("secondary_qualifiant")
        );
    }

    #[test]
    fn matches_qualifiant_levels_and_coarse_checks() {
        assert_eq!(
            match_level_from_section(Some("TCSF-1".into())).unwrap(),
            json!(["tcsf", "الجذع المشترك العلمي خيار فرنسية", 1])
        );
        assert_eq!(
            match_level_from_section(Some("2BAC_PC_3".into())).unwrap(),
            json!(["2bac", "الثانية باكالوريا", 92])
        );
        assert_eq!(
            match_level_from_section(Some("unknown".into())).unwrap(),
            json!(["other", "unknown", 99])
        );
        assert!(is_coarse_level_code(Some(" tc ".into())).unwrap());
        assert!(!is_coarse_level_code(Some("TCSF".into())).unwrap());
        assert!(is_coarse_level_label(Some("  الأولى بكالوريا  ".into())).unwrap());
        assert!(!is_coarse_level_label(Some("الجذع المشترك العلمي".into())).unwrap());
    }
}
