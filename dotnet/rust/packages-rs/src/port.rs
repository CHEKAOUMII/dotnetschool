//! The Rust port of `src/Pencil2.Application/StageRules/Packages/`.

#![forbid(unsafe_code)]

use pencil2_grading_catalog::{
    DEFAULT_ABSENCE_RISK, GRADE_COMMENT_BANDS_QUALIFIANT, MENTION_BANDS_QUALIFIANT, PASS_MARK,
    SCALE_MAX,
};
use serde_json::{Value, json};

fn bands_to_json(bands: &[(&str, &str, f64, f64)]) -> Vec<Value> {
    bands
        .iter()
        .map(|&(key, label, min, max)| {
            json!({
                "Key": key,
                "Label": label,
                "Min": min,
                "Max": max,
            })
        })
        .collect()
}

/// Port of `MentionBands` (`src/Pencil2.Application/StageRules/Packages/RulePackageDefaults.cs:24`).
pub fn mention_bands() -> Result<Vec<Value>, String> {
    // INFALLIBLE: MENTION_BANDS_QUALIFIANT is a static slice with finite f64 bounds.
    Ok(bands_to_json(MENTION_BANDS_QUALIFIANT))
}

/// Port of `CommentBands` (`src/Pencil2.Application/StageRules/Packages/RulePackageDefaults.cs:30`).
pub fn comment_bands() -> Result<Vec<Value>, String> {
    // INFALLIBLE: GRADE_COMMENT_BANDS_QUALIFIANT is a static slice with finite f64 bounds.
    Ok(bands_to_json(GRADE_COMMENT_BANDS_QUALIFIANT))
}

/// Port of `Grading` (`src/Pencil2.Application/StageRules/Packages/RulePackageDefaults.cs:36`).
pub fn grading() -> Result<Value, String> {
    // INFALLIBLE: static threshold constants and finite f64 band bounds.
    Ok(json!({
        "PassMark": PASS_MARK,
        "ScaleMax": SCALE_MAX,
        "MentionBands": bands_to_json(MENTION_BANDS_QUALIFIANT),
        "CommentBands": bands_to_json(GRADE_COMMENT_BANDS_QUALIFIANT),
    }))
}

/// Port of `AbsenceRisk` (`src/Pencil2.Application/StageRules/Packages/RulePackageDefaults.cs:44`).
pub fn absence_risk() -> Result<Value, String> {
    // INFALLIBLE: DEFAULT_ABSENCE_RISK contains static finite f64 constants.
    Ok(json!({
        "RiskHours": DEFAULT_ABSENCE_RISK.risk_hours,
        "CriticalHours": DEFAULT_ABSENCE_RISK.critical_hours,
        "SaturationHours": DEFAULT_ABSENCE_RISK.saturation_hours,
        "RateGain": DEFAULT_ABSENCE_RISK.rate_gain,
        "AbsenceWeight": DEFAULT_ABSENCE_RISK.absence_weight,
        "DisciplineWeight": DEFAULT_ABSENCE_RISK.discipline_weight,
        "DisciplineGain": DEFAULT_ABSENCE_RISK.discipline_gain,
    }))
}
