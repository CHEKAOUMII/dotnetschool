//! The Rust port of `src/Pencil2.Application/StageRules/`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::{
    ERR_COEFFICIENT_OUT_OF_RANGE, ERR_EXAM_COUNT_OUT_OF_RANGE, ERR_INVALID_RULE_VERSION,
    ERR_REASON_REQUIRED, ERR_RULES_INPUT_INVALID, ERR_SUBJECT_WEIGHT_OUT_OF_RANGE, RULE_SET_ACTIVE,
    is_known_cycle,
};
use serde_json::{Value, json};
use unicode_normalization::UnicodeNormalization;

fn to_upper_invariant(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    for ch in s.chars() {
        match ch {
            'ß' => out.push('ß'),
            '\u{0130}' => out.push('\u{0130}'),
            '\u{0131}' => out.push('I'),
            '\u{212A}' => out.push('K'),
            _ => {
                if ch.to_uppercase().count() == 1 {
                    for u in ch.to_uppercase() {
                        out.push(u);
                    }
                } else {
                    out.push(ch);
                }
            }
        }
    }
    out
}

fn to_lower_invariant(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    for ch in s.chars() {
        match ch {
            '\u{0130}' => out.push('\u{0130}'),
            '\u{212A}' => out.push('k'),
            _ => {
                if ch.to_lowercase().count() == 1 {
                    for l in ch.to_lowercase() {
                        out.push(l);
                    }
                } else {
                    out.push(ch);
                }
            }
        }
    }
    out
}

fn has_ordered_alts_on_line(line_lower: &str, prefix: &str, tails: &[&str]) -> bool {
    let Some(pos) = line_lower.find(prefix) else {
        return false;
    };
    let rest = &line_lower[pos + prefix.len()..];
    tails.iter().any(|tail| rest.contains(tail))
}

fn has_any(class_name: &str, prefix: &str, tails: &[&str]) -> bool {
    class_name
        .split('\n')
        .any(|line| has_ordered_alts_on_line(&to_lower_invariant(line), prefix, tails))
}

fn has_two_step(class_name: &str, first: &str, second: &str, third_chars: &[&str]) -> bool {
    class_name.split('\n').any(|line| {
        let lower = to_lower_invariant(line);
        let Some(p1) = lower.find(first) else {
            return false;
        };
        let rest1 = &lower[p1 + first.len()..];
        let Some(p2) = rest1.find(second) else {
            return false;
        };
        let rest2 = &rest1[p2 + second.len()..];
        third_chars.iter().any(|t| rest2.contains(t))
    })
}

fn starts_with_ignore_case(s: &str, prefix: &str) -> bool {
    to_upper_invariant(s).starts_with(prefix)
}

fn compact_has_se_not_g(compact: &str, prefix: &str) -> bool {
    let Some(rest) = compact.strip_prefix(prefix) else {
        return false;
    };
    let mut idx = 0;
    while let Some(pos) = rest[idx..].find("SE") {
        let after = &rest[idx + pos + 2..];
        if after.chars().next().is_some_and(|ch| ch != 'G') {
            return true;
        }
        idx += pos + 1;
    }
    false
}

/// Port of `DetectBranch` (`src/Pencil2.Application/StageRules/BranchDetection.cs:11`).
pub fn detect_branch(class_name: Option<String>) -> Result<Option<String>, String> {
    // INFALLIBLE: pure string pattern matching with no failure paths.
    let Some(raw) = class_name else {
        return Ok(None);
    };
    if raw.trim().is_empty() {
        return Ok(None);
    }

    let compact: String = to_upper_invariant(raw.trim())
        .chars()
        .filter(|&ch| !ch.is_whitespace() && ch != '-' && ch != '_')
        .collect();

    if let Some(rest) = compact.strip_prefix("2BAC") {
        if has_two_step(rest, "", "sm", &["a"]) {
            return Ok(Some("2BACSMA".to_string()));
        }
        if has_two_step(rest, "", "sm", &["b"]) {
            return Ok(Some("2BACSMB".to_string()));
        }
        if rest.contains("SVT") {
            return Ok(Some("2BACSVT".to_string()));
        }
        if rest.contains("SP") {
            return Ok(Some("2BACSP".to_string()));
        }
        if rest.contains("SGC") {
            return Ok(Some("2BACSGC".to_string()));
        }
        if rest.contains("SEC")
            || compact
                .strip_prefix("2BACSE")
                .is_some_and(|after| !after.starts_with('G'))
        {
            return Ok(Some("2BACSEC".to_string()));
        }
        if rest.contains("LET") {
            return Ok(Some("2BACLET".to_string()));
        }
        if rest.contains("SH") {
            return Ok(Some("2BACSH".to_string()));
        }
        if rest.contains("OA") {
            return Ok(Some("2BACAO".to_string()));
        }
    }

    if has_two_step(&raw, "ثانية", "رياضي", &["ا", "أ"]) {
        return Ok(Some("2BACSMA".to_string()));
    }
    if has_two_step(&raw, "ثانية", "رياضي", &["ب"]) {
        return Ok(Some("2BACSMB".to_string()));
    }
    if has_any(&raw, "ثانية", &["فيزيائ"]) {
        return Ok(Some("2BACSP".to_string()));
    }
    if has_any(&raw, "ثانية", &["حياة", "svt"]) {
        return Ok(Some("2BACSVT".to_string()));
    }
    if has_any(&raw, "ثانية", &["اقتصاد"]) {
        return Ok(Some("2BACSEC".to_string()));
    }
    if has_any(&raw, "ثانية", &["تدبير", "محاسب"]) {
        return Ok(Some("2BACSGC".to_string()));
    }
    if has_any(&raw, "ثانية", &["آداب", "أداب"]) {
        return Ok(Some("2BACLET".to_string()));
    }
    if has_any(&raw, "ثانية", &["إنسان", "انسان"]) {
        return Ok(Some("2BACSH".to_string()));
    }
    if has_any(&raw, "ثانية", &["أصيل", "اصيل"]) {
        return Ok(Some("2BACAO".to_string()));
    }

    if let Some(rest) = compact.strip_prefix("1BAC") {
        if rest.contains("SM") {
            return Ok(Some("1BACSM".to_string()));
        }
        if compact_has_se_not_g(&compact, "1BAC") || compact == "1BACSE" {
            return Ok(Some("1BACSE".to_string()));
        }
        if rest.contains("SEG") {
            return Ok(Some("1BACSEG".to_string()));
        }
        if rest.contains("SH") {
            return Ok(Some("1BACSH".to_string()));
        }
    }

    if has_any(&raw, "أولى", &["رياضي"]) {
        return Ok(Some("1BACSM".to_string()));
    }
    if has_any(&raw, "أولى", &["تجريب"]) {
        return Ok(Some("1BACSE".to_string()));
    }
    if has_any(&raw, "أولى", &["اقتصاد", "تدبير"]) {
        return Ok(Some("1BACSEG".to_string()));
    }
    if has_any(&raw, "أولى", &["آداب", "إنسان", "انسان"]) {
        return Ok(Some("1BACSH".to_string()));
    }

    if compact.starts_with("TCS") {
        return Ok(Some("TCS".to_string()));
    }
    if compact.starts_with("TCL") {
        return Ok(Some("TCLSH".to_string()));
    }
    if has_any(&raw, "جذع", &["علمي"]) {
        return Ok(Some("TCS".to_string()));
    }
    if has_any(&raw, "جذع", &["آداب", "إنسان", "انسان"]) {
        return Ok(Some("TCLSH".to_string()));
    }

    Ok(None)
}

/// Port of `InferQualifiantLevel` (`src/Pencil2.Application/StageRules/BranchDetection.cs:180`).
pub fn infer_qualifiant_level(branch: Option<String>) -> Result<Value, String> {
    // INFALLIBLE: pure prefix lookup returning 2-element tuple array.
    let result = match branch.as_deref() {
        Some(b) if starts_with_ignore_case(b, "2BAC") => ("2BAC", "السنة الثانية بكالوريا"),
        Some(b) if starts_with_ignore_case(b, "1BAC") => ("1BAC", "السنة الأولى بكالوريا"),
        Some(b) if starts_with_ignore_case(b, "TC") => ("TC", "الجذع المشترك"),
        _ => return Ok(json!([null, null])),
    };
    Ok(json!([result.0, result.1]))
}

fn strip_section_suffix(trimmed: &str) -> &str {
    let without_digits = trimmed.trim_end_matches(|ch: char| ch.is_ascii_digit());
    if without_digits.len() == trimmed.len() {
        return trimmed;
    }
    match without_digits.chars().next_back() {
        Some(ch) if ch == '-' || ch == '_' || ch.is_whitespace() => {
            &without_digits[..without_digits.len() - ch.len_utf8()]
        }
        _ => without_digits,
    }
}

fn normalize_collegial_section(value: &str) -> String {
    let mut folded = String::with_capacity(value.len());
    for ch in value.nfd() {
        if matches!(ch, '\u{0300}'..='\u{036F}' | '\u{064B}'..='\u{065F}' | '\u{0670}') {
            continue;
        }
        let mapped = match ch {
            'أ' | 'إ' | 'آ' => 'ا',
            'ؤ' => 'و',
            'ئ' => 'ي',
            other => other,
        };
        folded.push(mapped);
    }

    let lowered = to_lower_invariant(&folded);
    let mut out = String::with_capacity(lowered.len());
    let mut in_sep = false;
    for ch in lowered.chars() {
        let keep = matches!(ch, 'a'..='z' | '0'..='9' | '\u{0600}'..='\u{06FF}');
        if keep {
            out.push(ch);
            in_sep = false;
        } else if !in_sep {
            out.push(' ');
            in_sep = true;
        }
    }
    out
}

fn matches_collegial_word(normalized: &str, ordinals: &[&str]) -> bool {
    let s = normalized.strip_prefix("ال").unwrap_or(normalized);
    for ord in ordinals {
        if let Some(after_ord) = s.strip_prefix(ord)
            && let Some(after_ws) = after_ord.strip_prefix(' ')
            && let Some(after_base) = after_ws
                .strip_prefix("اعدادية")
                .or_else(|| after_ws.strip_prefix("اعدادي"))
            && (after_base.is_empty() || after_base.starts_with(' '))
        {
            return true;
        }
    }
    false
}

/// Port of `MatchFromSection` (`src/Pencil2.Application/StageRules/BranchDetection.cs:224`).
pub fn match_from_section(section: Option<String>) -> Result<Value, String> {
    // INFALLIBLE: pure string normalization and lookup returning 2-element tuple array.
    let Some(raw) = section else {
        return Ok(json!([null, null]));
    };
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return Ok(json!([null, null]));
    }

    let code = to_upper_invariant(strip_section_suffix(trimmed).trim());
    let levels = [
        ("1APIC", "الأولى إعدادي مسار دولي"),
        ("2APIC", "الثانية إعدادي مسار دولي"),
        ("3APIC", "الثالثة إعدادي مسار دولي"),
    ];
    if let Some(&(c, name)) = levels.iter().find(|&&(c, _)| c == code) {
        return Ok(json!([c, name]));
    }

    let normalized = normalize_collegial_section(&raw);
    let normalized = normalized.trim();
    if normalized.is_empty()
        || normalized.contains("باك")
        || normalized.contains("جذع")
        || !normalized.contains("اعدادي")
    {
        return Ok(json!([null, null]));
    }

    let hit = if matches_collegial_word(normalized, &["اولى", "اول"]) {
        Some(levels[0])
    } else if matches_collegial_word(normalized, &["ثانية", "ثاني"]) {
        Some(levels[1])
    } else if matches_collegial_word(normalized, &["ثالثة", "ثالث"]) {
        Some(levels[2])
    } else {
        None
    };

    match hit {
        Some((c, name)) => Ok(json!([c, name])),
        None => Ok(json!([null, null])),
    }
}

/// Port of `IsCatalogTable` (`src/Pencil2.Application/StageRules/ReferenceDataService.cs:181`).
pub fn is_catalog_table(table_name: Option<String>) -> Result<bool, String> {
    // INFALLIBLE: constant string slice check.
    Ok(matches!(
        table_name.as_deref(),
        Some("education_levels" | "stream_master" | "education_subjects")
    ))
}

fn opt_json_str<'a>(obj: &'a Value, key: &str) -> Option<&'a str> {
    obj.get(key).and_then(Value::as_str)
}

fn opt_json_array<'a>(obj: &'a Value, key: &str) -> &'a [Value] {
    obj.get(key)
        .and_then(Value::as_array)
        .map(Vec::as_slice)
        .unwrap_or(&[])
}

fn is_blank(s: Option<&str>) -> bool {
    s.is_none_or(|v| v.trim().is_empty())
}

fn is_target_active(target: Option<&Value>) -> bool {
    let Some(obj) = target.filter(|v| v.is_object()) else {
        return false;
    };
    if let Some(active) = obj.get("IsActive").and_then(Value::as_bool) {
        return active;
    }
    opt_json_str(obj, "Status").is_some_and(|s| s.eq_ignore_ascii_case(RULE_SET_ACTIVE))
}

/// Port of `Validate` (`src/Pencil2.Application/StageRules/StageRuleEditing.cs:75`).
pub fn validate(request: Value, target: Option<Value>) -> Result<Option<String>, String> {
    // INFALLIBLE: pure structural validation returning error-code string or None.
    if !request.is_object() || is_blank(opt_json_str(&request, "SchoolYear")) {
        return Ok(Some(ERR_RULES_INPUT_INVALID.to_string()));
    }

    let coefficients = opt_json_array(&request, "Coefficients");
    let exam_counts = opt_json_array(&request, "ExamCounts");
    let weights = opt_json_array(&request, "Weights");

    if coefficients.is_empty() && exam_counts.is_empty() && weights.is_empty() {
        return Ok(Some(ERR_RULES_INPUT_INVALID.to_string()));
    }

    if is_blank(opt_json_str(&request, "Reason")) {
        return Ok(Some(ERR_REASON_REQUIRED.to_string()));
    }

    if !is_target_active(target.as_ref()) {
        return Ok(Some(ERR_INVALID_RULE_VERSION.to_string()));
    }

    for edit in coefficients {
        let cycle = opt_json_str(edit, "CycleCode").map(str::trim);
        if !is_known_cycle(cycle) || is_blank(opt_json_str(edit, "SubjectCode")) {
            return Ok(Some(ERR_RULES_INPUT_INVALID.to_string()));
        }
        let coef = edit.get("Coefficient").and_then(Value::as_i64).unwrap_or(0);
        if !(1..=20).contains(&coef) {
            return Ok(Some(ERR_COEFFICIENT_OUT_OF_RANGE.to_string()));
        }
    }

    for edit in exam_counts {
        let cycle = opt_json_str(edit, "CycleCode").map(str::trim);
        if !is_known_cycle(cycle) || is_blank(opt_json_str(edit, "SubjectCode")) {
            return Ok(Some(ERR_RULES_INPUT_INVALID.to_string()));
        }
        let count = edit.get("ExamCount").and_then(Value::as_i64).unwrap_or(0);
        if !(1..=12).contains(&count) {
            return Ok(Some(ERR_EXAM_COUNT_OUT_OF_RANGE.to_string()));
        }
    }

    for edit in weights {
        let cycle = opt_json_str(edit, "CycleCode").map(str::trim);
        if !is_known_cycle(cycle) || is_blank(opt_json_str(edit, "SubjectCode")) {
            return Ok(Some(ERR_RULES_INPUT_INVALID.to_string()));
        }
        let exam_bps = edit
            .get("ExamWeightBps")
            .and_then(Value::as_i64)
            .unwrap_or(0);
        let activity_bps = edit
            .get("ActivityWeightBps")
            .and_then(Value::as_i64)
            .unwrap_or(0);
        if exam_bps < 0 || activity_bps < 0 || exam_bps + activity_bps != 10_000 {
            return Ok(Some(ERR_SUBJECT_WEIGHT_OUT_OF_RANGE.to_string()));
        }
    }

    Ok(None)
}
